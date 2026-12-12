using System.Text.Json;
using Krissvia.Climate.Presence;
using Krissvia.Contracts;
using Krissvia.Core.Commands;
using Krissvia.Core.Registry;
using Krissvia.Core.States;

namespace Krissvia.Climate.Thermostats;

/// <summary>Ce que le moteur a envoyé à une tête thermostatique : il n'écrit qu'au changement (piles).</summary>
internal sealed class OrdresVanne
{
    /// <summary>Dernier mode accepté (« heat » ou « off ») ; null = inconnu, le prochain part sans condition.</summary>
    public string? Mode;

    /// <summary>Dernière consigne acceptée, déjà alignée sur le pas de la vanne ; null = inconnue.</summary>
    public double? Consigne;

    /// <summary>Dernier ordre envoyé (mode ou consigne) : le rattrapage attend que la vanne ait pu suivre.</summary>
    public DateTimeOffset? DernierOrdre;

    /// <summary>Après un ordre refusé ou perdu, on attend avant de le renvoyer : pas un ordre toutes les 10 s.</summary>
    public DateTimeOffset? ReessaiApres;

    /// <summary>Dernière température de pièce acceptée par la vanne, et quand.</summary>
    public double? Externe;
    public DateTimeOffset? ExterneQuand;
}

/// <summary>
/// Mode « Consigne de vanne » (docs/CHAUFFAGE-EAU.md § 1.3 et 1.4) : Krissvia décide de la consigne, la tête
/// thermostatique régule. Chemin séparé de celui des relais, qui n'en dépend pas.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Ni cycle TPI, ni intégrale, ni inertie : la vanne ferme seule au-dessus de sa consigne. Le statut « Inertie »
/// s'affiche encore quand la pièce dépasse la consigne du seuil haut.</item>
/// <item>Fenêtre « Couper » et mode Off : la vanne passe en « off » (elle garde son hors-gel). Pas par l'inhibiteur :
/// il attend la confirmation de chaque coupure pendant le tick, ce qu'une vanne sur piles ne fait pas en 5 s ; le
/// rattrapage à 3 min la remplace. Le délestage, qui ne gère que l'électrique, ne touche jamais une vanne.</item>
/// <item>Sonde perdue : régulation dégradée, pas de coupure. On cesse d'envoyer la température de la pièce : la vanne
/// revient d'elle-même sur sa propre sonde et garde sa consigne.</item>
/// <item>Préchauffage : la consigne à venir part en avance, avec une surconsigne de 2 °C tant que la pièce en est loin,
/// pour que le PID de la vanne ne bride pas l'ouverture pendant la montée.</item>
/// </list>
/// </remarks>
public sealed partial class ThermostatEngine
{
    /// <summary>
    /// Délai laissé à une vanne pour publier ce qu'on vient de lui ordonner, avant de la croire plutôt que l'ordre :
    /// un appareil sur piles se réveille par intermittence, il ne répond pas en 30 s comme un relais.
    /// </summary>
    public static readonly TimeSpan DelaiDeRattrapageVanne = TimeSpan.FromMinutes(3);

    /// <summary>La température de la pièce est renvoyée au moins aussi souvent, pour que la vanne ne la croie pas perdue.</summary>
    public static readonly TimeSpan RafraichissementSondeVanne = TimeSpan.FromMinutes(10);

    /// <summary>Pendant un préchauffage, consigne envoyée au-dessus de la consigne visée tant que la pièce en est loin.</summary>
    public const double Surconsigne = 2;

    /// <summary>Écart sous la consigne visée au-delà duquel la surconsigne s'applique.</summary>
    public const double SeuilSurconsigne = 0.3;

    /// <summary>Attente avant de renvoyer un ordre que la vanne n'a pas accepté.</summary>
    private static readonly TimeSpan ReessaiVanne = TimeSpan.FromSeconds(30);

    private void LeverCoupures(string thermostatId)
    {
        inhibitor.Lift(thermostatId, InhibitionReasons.FenetreOuverte);
        inhibitor.Lift(thermostatId, InhibitionReasons.SondePerdue);
    }

    private async Task<ThermostatSnapshot> TraiterVannesAsync(ThermostatSettings t, Runtime rt, ThermostatMode mode, double cible,
        EntityStateSnapshot? sonde, double? interieur, double? exterieur, double? prevue, HomeAbsenceState? foyer,
        DateTimeOffset maintenant, DateTime heureLocale, CancellationToken ct)
    {
        // Passé des relais aux vannes : ses anciens radiateurs ne restent pas coupés par sa fenêtre ou sa sonde, et un
        // retour aux relais renverra leur état sans condition.
        LeverCoupures(t.Id);
        rt.RelaisConnu = null;
        rt.Puissance = 0;
        rt.Integrale = 0;
        rt.EnInertie = false;

        var absent = foyer is { Away: true };
        var entites = await registry.ListAsync(ct);
        var parId = entites.ToDictionary(e => e.EntityId, StringComparer.Ordinal);
        var vannes = t.ValveEntityIds.Select(id => (Id: id, Entite: parId.GetValueOrDefault(id))).ToList();
        var inconnues = vannes.Where(v => v.Entite is not { Missing: false }).Select(v => v.Id).ToList();
        foreach (var oubliee in rt.Vannes.Keys.Except(t.ValveEntityIds, StringComparer.Ordinal).ToList()) rt.Vannes.Remove(oubliee);

        var pente = _pentes.GetValueOrDefault(t.Id) ?? new HeatingSlope(Preheat.DefaultMinutesPerDegree, null);
        double PenteFenetre(double future, TimeSpan avant) =>
            Preheat.CorrectedMinutesPerDegree(pente, t.Tpi.Ki, future, MoyennePrevue(t, maintenant, avant));

        var remontee = absent && foyer!.Return is { } retour && interieur is { } ambiante
            ? Preheat.ReturnTarget(t, ambiante, heureLocale, TimeZoneInfo.ConvertTime(retour, clock.LocalTimeZone).DateTime, PenteFenetre)
            : null;

        // ── 1. Fenêtre ouverte : mêmes délais que pour les relais ────────────
        var fenetreCoupe = false;
        var fenetreRepli = false;
        if (t.Openings is { Count: > 0 } ouvertures)
        {
            var ouvert = ouvertures.Any(id => states.Get(id) is { } so && so.TryGetBool(out var o) && o);
            SuivreOuverture(t, rt, ouvert, maintenant);
            if (rt.FenetreSuspendue && t.OpeningAction == WindowAction.Cut)
            {
                fenetreCoupe = true;
            }
            else if (rt.FenetreSuspendue)
            {
                fenetreRepli = true;
                var repli = t.OpeningAction == WindowAction.Eco ? ThermostatMode.Eco : ThermostatMode.FrostProtection;
                mode = (ThermostatMode)Math.Min((int)mode, (int)repli);
                cible = t.TargetFor(mode);
                remontee = null;
            }
        }

        // ── 2. Sonde perdue : régulation dégradée, la vanne garde la main ────
        var sondePerdue = t.FailsafeMinutes > 0 &&
                          (interieur is null || maintenant - sonde!.MeasuredAt > TimeSpan.FromMinutes(t.FailsafeMinutes));
        double? piece = sondePerdue ? null : interieur;

        // ── 3. Arrêt : fenêtre « Couper », ou mode Off sans remontée avant un retour ─
        var arret = fenetreCoupe || (mode == ThermostatMode.Off && remontee is null);

        // ── 4. Préchauffage et surconsigne ───────────────────────────────────
        double? prechauffe = null;
        var envoyee = cible;
        if (!arret && piece is { } tint)
        {
            prechauffe = remontee ?? (absent || fenetreRepli ? null : Prechauffage(t, rt, tint, heureLocale, cible, PenteFenetre));
            if (remontee is not null || absent || fenetreRepli) rt.PrechauffeJusqua = null;
            if (prechauffe is { } future)
            {
                cible = future;
                envoyee = tint < future - SeuilSurconsigne ? future + Surconsigne : future;
            }
        }
        else
        {
            rt.PrechauffeJusqua = null;
        }

        // ── 5. Les ordres, vanne par vanne ───────────────────────────────────
        var sondeDeLaPiece = parId.GetValueOrDefault(t.TemperatureEntityId);
        foreach (var (id, entite) in vannes)
        {
            if (entite is not { Missing: false } e) continue;
            if (!rt.Vannes.TryGetValue(id, out var ordres))
            {
                ordres = new OrdresVanne();
                rt.Vannes[id] = ordres;
            }

            // La vanne qui sert elle-même de sonde (pièce sans sonde Krissvia) ne reçoit pas sa propre température.
            var externe = arret || sondeDeLaPiece?.DeviceId == e.DeviceId ? null : piece;
            await PiloterVanneAsync(t, ordres, e, arret, envoyee, externe, maintenant, ct);
        }

        // ── 6. Ce que disent les vannes ──────────────────────────────────────
        var lues = vannes.Where(v => v.Entite is { Missing: false }).Select(v => LireVanne(states.Get(v.Id))).ToList();
        var chauffe = lues.Any(l => l.Chauffe);
        var parts = vannes.Where(v => v.Entite is { Missing: false })
            .SelectMany(v => entites.Where(x => x.DeviceId == v.Entite!.DeviceId && x.DeviceClass == DeviceClasses.HeatingDuty))
            .Select(x => states.Get(x.EntityId) is { } s && s.TryGetNumber(out var p) ? p : (double?)null)
            .OfType<double>().ToList();
        // Part de chauffe sur l'heure publiée par les vannes ; à défaut, la part des vannes qui chauffent.
        var puissance = parts.Count > 0 ? Math.Clamp(parts.Average() / 100, 0, 1)
            : lues.Count > 0 ? (double)lues.Count(l => l.Chauffe) / lues.Count : 0;

        // Pente : une vanne qui chauffe, consigne envoyée nettement au-dessus de la pièce (vanne grande ouverte), et une
        // chaudière en demande si Krissvia la commande : vanne ouverte sur de l'eau froide, la pièce ne monte pas à son rythme.
        var eauChaude = HotWater?.IsHeatingWater ?? true;
        if (!arret && piece is { } amb) Apprendre(t, rt, chauffe && envoyee >= amb + 1 && eauChaude, amb, exterieur ?? prevue, maintenant);
        else rt.PenteDebut = null;

        var statut = sondePerdue ? ThermostatStatus.SensorLost
            : inconnues.Count > 0 ? ThermostatStatus.UnknownSwitch
            : fenetreCoupe || fenetreRepli ? ThermostatStatus.WindowOpen
            : arret ? ThermostatStatus.Off
            : piece is { } p2 && t.Tpi.CoastingHigh > 0 && p2 - cible > t.Tpi.CoastingHigh ? ThermostatStatus.Coasting
            : prechauffe is not null ? ThermostatStatus.Preheating
            : chauffe ? ThermostatStatus.Heating
            : ThermostatStatus.Idle;

        return new ThermostatSnapshot(t.Id, statut, mode, cible, interieur, exterieur, puissance, chauffe, 0,
            [], inconnues, prevue, _pentes.GetValueOrDefault(t.Id), absent);
    }

    /// <summary>
    /// Envoie à une vanne le mode, la consigne et la température de la pièce, seulement s'ils diffèrent de ce qu'elle a
    /// déjà accepté. Rattrapage : <see cref="DelaiDeRattrapageVanne"/> après le dernier ordre, une vanne disponible qui
    /// publie un autre mode ou une autre consigne (réglée à la main, planning interne, ordre perdu) les reçoit à nouveau.
    /// </summary>
    private async Task PiloterVanneAsync(ThermostatSettings t, OrdresVanne ordres, RegisteredEntity vanne, bool arret,
        double consigne, double? externe, DateTimeOffset maintenant, CancellationToken ct)
    {
        if (ordres.ReessaiApres is { } apres && maintenant < apres) return;

        var lue = LireVanne(states.Get(vanne.EntityId));
        var rattrapage = lue.Disponible && !(maintenant - ordres.DernierOrdre < DelaiDeRattrapageVanne);
        var origine = $"thermostat:{t.Id}";
        var modeVoulu = arret ? HeatingValveFields.ModeOff : HeatingValveFields.ModeHeat;
        var cibleVoulue = EntityLimits.Of(vanne).Align(consigne);
        var echec = false;

        async Task<bool> EnvoyerAsync(string commande, object? args, bool deRattrapage)
        {
            ordres.DernierOrdre = maintenant;
            try
            {
                var ordre = new EntityCommand(vanne.EntityId, commande)
                {
                    Args = args is null ? null : JsonSerializer.SerializeToElement(args),
                    Origin = deRattrapage ? origine + ":rattrapage" : origine,
                };
                if (await commands.SendAsync(ordre, ct) == CommandOutcome.Accepted) return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }

            echec = true;
            return false;
        }

        // Le mode d'abord : une vanne arrêtée n'a pas besoin de consigne, une vanne remise en marche la reçoit ensuite.
        var modeRattrape = rattrapage && lue.Mode is { } m && m != modeVoulu;
        if (ordres.Mode != modeVoulu || modeRattrape)
        {
            var commande = arret ? StandardCommands.TurnOff : StandardCommands.TurnOn;
            ordres.Mode = await EnvoyerAsync(commande, null, ordres.Mode == modeVoulu) ? modeVoulu : null;
        }

        if (!arret && !echec)
        {
            var consigneRattrapee = rattrapage && lue.Consigne is { } c && Math.Abs(c - cibleVoulue) > 0.05;
            if (ordres.Consigne is not { } connue || Math.Abs(connue - cibleVoulue) > 0.001 || consigneRattrapee)
            {
                var deRattrapage = ordres.Consigne is { } k && Math.Abs(k - cibleVoulue) <= 0.001;
                ordres.Consigne = await EnvoyerAsync(StandardCommands.SetTemperature, new { temperature = cibleVoulue }, deRattrapage)
                    ? cibleVoulue : null;
            }
        }

        // Température de la pièce : au changement de 0,1 °C, toutes les 10 min, ou si la vanne a quitté la sonde externe.
        if (!echec && vanne.Commands.Contains(StandardCommands.SetExternalTemperature))
        {
            if (externe is { } x)
            {
                var arrondie = Math.Round(x, 1);
                var abandonnee = lue.Sonde is { } s && s != HeatingValveFields.SensorRemote &&
                                 !(maintenant - ordres.ExterneQuand < DelaiDeRattrapageVanne);
                if (ordres.Externe is not { } e || Math.Abs(e - arrondie) >= 0.1 - 1e-9 ||
                    !(maintenant - ordres.ExterneQuand < RafraichissementSondeVanne) || abandonnee)
                {
                    ordres.ExterneQuand = maintenant;
                    ordres.Externe = await EnvoyerAsync(StandardCommands.SetExternalTemperature, new { temperature = arrondie }, false)
                        ? arrondie : null;
                }
            }
            else
            {
                // Rien n'est envoyé : la vanne passera d'elle-même sur sa sonde. Au retour, le premier envoi part aussitôt.
                ordres.Externe = null;
                ordres.ExterneQuand = null;
            }
        }

        ordres.ReessaiApres = echec ? maintenant + ReessaiVanne : null;
    }

    /// <summary>La valeur publiée d'une vanne (contrat 0.4), champ par champ ; tout est facultatif.</summary>
    private readonly record struct ValeurVanne(bool Disponible, string? Mode, double? Consigne, bool Chauffe, string? Sonde);

    private static ValeurVanne LireVanne(EntityStateSnapshot? etat)
    {
        if (etat is not { Available: true, Value.ValueKind: JsonValueKind.Object } s) return default;

        var v = s.Value;
        string? Texte(string champ) => v.TryGetProperty(champ, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
        double? Nombre(string champ) => v.TryGetProperty(champ, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var d) ? d : null;
        var chauffe = v.TryGetProperty(HeatingValveFields.Heating, out var h) && h.ValueKind == JsonValueKind.True;

        return new ValeurVanne(true, Texte(HeatingValveFields.Mode), Nombre(HeatingValveFields.Target), chauffe, Texte(HeatingValveFields.Sensor));
    }
}
