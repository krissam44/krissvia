using Krissvia.Climate.Thermostats;

namespace Krissvia.Climate.Boiler;

/// <summary>Ce que la demande de chauffe commande (docs/CHAUFFAGE-EAU.md § 4.3).</summary>
public enum BoilerOutput
{
    /// <summary>Rien à piloter : la demande est calculée et publiée, pour voir combien de fois la chaudière aurait été arrêtée.</summary>
    None = 0,

    /// <summary>Un relais à la place du thermostat d'ambiance (Vitotrol 100) : contact fermé = la chaudière chauffe.</summary>
    Relay = 1,
}

/// <summary>Une pièce sur la chaudière : son thermostat, et son poids dans la décision.</summary>
public sealed record BoilerRoom(string ThermostatId, double Weight = 1);

/// <summary>Réglages de la demande de chauffe (docs/CHAUFFAGE-EAU.md § 4.2). Désactivée par défaut : sur le Pi, aucun effet.</summary>
public sealed record BoilerDemandSettings
{
    public bool Enabled { get; init; }

    public IReadOnlyList<BoilerRoom> Rooms { get; init; } = [];

    /// <summary>Somme des poids des pièces demandeuses qui déclenche la demande : 1 = une pièce entière.</summary>
    public double Threshold { get; init; } = 1;

    /// <summary>La demande doit durer autant avant d'allumer : une vanne qui s'entrouvre un instant ne compte pas.</summary>
    public int ConfirmationSeconds { get; init; } = 120;

    public int MinOnMinutes { get; init; } = 10;

    public int MinOffMinutes { get; init; } = 10;

    /// <summary>Une pièce sous cette température demande toujours, et passe outre l'arrêt minimal.</summary>
    public double FrostTemperature { get; init; } = 7;

    public BoilerOutput Output { get; init; } = BoilerOutput.None;

    /// <summary>Le switch qui remplace le contact du thermostat d'ambiance, pour la sortie <see cref="BoilerOutput.Relay"/>.</summary>
    public string? RelayEntityId { get; init; }

    /// <summary>
    /// Câblé sur le contact repos : relais éteint = contact fermé = demande. C'est le câblage sûr (§ 3.4) : relais ou
    /// Krissvia en panne, la chaudière revient en demande. Faux : relais allumé = demande.
    /// </summary>
    public bool RelayInverted { get; init; }

    /// <summary>Le relais que ces réglages commandent ; null s'ils n'en commandent aucun.</summary>
    public string? DrivenRelay => Enabled && Output == BoilerOutput.Relay ? RelayEntityId : null;

    /// <summary>L'état du relais qui donne cette demande à la chaudière.</summary>
    public bool RelayOnFor(bool demand) => demand != RelayInverted;

    public void Validate()
    {
        if (Rooms.Any(r => string.IsNullOrWhiteSpace(r.ThermostatId)))
            throw new ArgumentException("pièce : un thermostat est requis.");
        if (Rooms.Select(r => r.ThermostatId).Distinct(StringComparer.Ordinal).Count() != Rooms.Count)
            throw new ArgumentException("pièce : un thermostat ne compte qu'une fois.");
        if (Rooms.Any(r => double.IsNaN(r.Weight) || r.Weight <= 0 || r.Weight > 10))
            throw new ArgumentException("poids : entre 0 (exclu) et 10.");
        if (double.IsNaN(Threshold) || Threshold <= 0 || Threshold > 100)
            throw new ArgumentException("seuil : supérieur à 0.");
        if (ConfirmationSeconds is < 0 or > 3600)
            throw new ArgumentException("confirmation : entre 0 et 3 600 s.");
        if (MinOnMinutes is < 0 or > 240 || MinOffMinutes is < 0 or > 240)
            throw new ArgumentException("marche et arrêt minimaux : entre 0 et 240 min.");
        if (double.IsNaN(FrostTemperature) || FrostTemperature is < 0 or > 15)
            throw new ArgumentException("hors-gel : entre 0 et 15 °C.");
        if (Enabled && Rooms.Count == 0)
            throw new ArgumentException("aucune pièce sur la chaudière.");
        if (!Enum.IsDefined(Output))
            throw new ArgumentException("sortie inconnue.");
        if (Output == BoilerOutput.Relay && string.IsNullOrWhiteSpace(RelayEntityId))
            throw new ArgumentException("relais : choisissez l'interrupteur qui remplace le thermostat d'ambiance.");
    }
}

/// <summary>Pourquoi une pièce demande, ou non. Identifiants publiés tels quels ; libellés dans <see cref="BoilerDemand.Label"/>.</summary>
public static class RoomReasons
{
    public const string Unknown = "inconnue";
    public const string NoInformation = "sans_information";
    public const string Frost = "hors_gel";
    public const string Off = "arret";
    public const string Window = "fenetre";
    public const string Preheating = "prechauffage";
    public const string Heating = "chauffe";
    public const string BelowTarget = "sous_la_consigne";
    public const string Satisfied = "satisfaite";
}

/// <summary>Pourquoi la demande est dans son état. Identifiants publiés tels quels.</summary>
public static class DemandReasons
{
    public const string NoRoom = "aucune_piece";
    public const string NoInformation = "aucune_information";
    public const string Frost = "hors_gel";
    public const string ColdRoom = "piece_froide";
    public const string Threshold = "seuil";
    public const string Confirming = "confirmation";
    public const string MinOff = "arret_minimal";
    public const string MinOn = "marche_minimale";
    public const string None = "aucune";
}

/// <summary>La demande d'une pièce, telle qu'évaluée à un passage.</summary>
/// <param name="Urgent">La pièce est à plus de 1 °C sous sa consigne : elle déclenche seule, quel que soit son poids.</param>
/// <param name="Informed">Sa sonde ou ses vannes disent quelque chose.</param>
public sealed record RoomDemand(string Id, string Name, double Weight, bool Demanding, string Reason, bool Urgent, bool Frost, bool Informed);

/// <summary>État de la demande : ce qui est décidé, depuis quand, et la confirmation en cours.</summary>
/// <summary>Le dernier ordre envoyé au relais de la chaudière, et ce qu'il en est advenu.</summary>
/// <param name="Demand">La demande que l'ordre transmettait.</param>
/// <param name="RelayOn">L'état demandé au relais (inverse de la demande s'il est câblé sur le contact repos).</param>
/// <param name="Origin">« chaudiere », « chaudiere:rattrapage » (le relais n'avait pas suivi) ou « chaudiere:liberation »
/// (sortie retirée : le relais est laissé en demande).</param>
public sealed record BoilerOrder(string EntityId, bool Demand, bool RelayOn, DateTimeOffset At, bool Accepted, string Origin);

public sealed record BoilerDemandState(bool Demand, DateTimeOffset? ChangedAt, DateTimeOffset? PendingSince, string Reason)
{
    public static BoilerDemandState Initial { get; } = new(false, null, null, DemandReasons.None);
}

/// <summary>
/// La demande de chauffe, en fonctions pures (docs/CHAUFFAGE-EAU.md § 4) : la demande de chaque pièce, puis la décision
/// pour la maison, avec ses délais contre les cycles courts. Ne pilote rien : elle lit les thermostats.
/// </summary>
public static class BoilerDemand
{
    /// <summary>Écart sous la consigne qui fait demander une pièce, et celui sous lequel elle cesse (hystérésis).</summary>
    public const double StartGap = 0.3;
    public const double StopGap = 0.1;

    /// <summary>Écart sous la consigne qui déclenche la demande à lui seul.</summary>
    public const double UrgentGap = 1;

    /// <summary>
    /// La demande d'une pièce. Elle demande si une vanne chauffe, si elle préchauffe, ou si elle est à plus de 0,3 °C
    /// sous sa consigne (une vanne qui tarde à publier) ; elle cesse quand plus rien ne chauffe et qu'elle est à 0,1 °C
    /// ou moins de sa consigne. Sous le hors-gel, elle demande toujours.
    /// </summary>
    public static RoomDemand Room(BoilerRoom room, ThermostatSettings? t, ThermostatSnapshot? s, bool wasDemanding, double frost)
    {
        var nom = t?.Name is { Length: > 0 } n ? n : room.ThermostatId;
        RoomDemand Pas(string raison, bool informee = true) => new(room.ThermostatId, nom, room.Weight, false, raison, false, false, informee);
        RoomDemand Oui(string raison, bool urgente = false, bool horsGel = false) => new(room.ThermostatId, nom, room.Weight, true, raison, urgente, horsGel, true);

        if (t is null || s is null) return Pas(RoomReasons.Unknown, informee: false);

        // Sonde perdue : sa dernière valeur n'est plus la pièce. Restent les vannes, qui disent si elles chauffent.
        var piece = s.Status == ThermostatStatus.SensorLost ? null : s.Temperature;
        if (piece is null && !s.Heating) return Pas(RoomReasons.NoInformation, informee: false);

        if (piece is { } froid && froid < frost) return Oui(RoomReasons.Frost, horsGel: true);
        if (s.Status == ThermostatStatus.Off) return Pas(RoomReasons.Off);
        if (s.Status == ThermostatStatus.WindowOpen && t.OpeningAction == WindowAction.Cut) return Pas(RoomReasons.Window);

        var ecart = piece is { } p ? s.Target - p : (double?)null;
        var urgente = ecart > UrgentGap;
        if (s.Status == ThermostatStatus.Preheating) return Oui(RoomReasons.Preheating, urgente);
        if (s.Heating) return Oui(RoomReasons.Heating, urgente);
        if (ecart > StartGap || (wasDemanding && ecart > StopGap)) return Oui(RoomReasons.BelowTarget, urgente);
        return Pas(RoomReasons.Satisfied);
    }

    /// <summary>
    /// La décision pour la maison. Demande si la somme des poids des pièces demandeuses atteint le seuil, si une pièce
    /// est à plus de 1 °C sous sa consigne, si une pièce est sous le hors-gel, ou si aucune pièce ne dit rien (mieux
    /// vaut chauffer un peu trop qu'une maison froide). Allumer attend la confirmation et l'arrêt minimal (le hors-gel
    /// passe outre l'arrêt minimal) ; éteindre attend la marche minimale.
    /// </summary>
    public static BoilerDemandState Decide(BoilerDemandState previous, IReadOnlyList<RoomDemand> rooms, BoilerDemandSettings settings, DateTimeOffset now)
    {
        var (voulue, raison) = Wanted(rooms, settings);
        var depuis = previous.ChangedAt is { } c ? now - c : TimeSpan.MaxValue;

        if (previous.Demand)
        {
            if (voulue) return previous with { Reason = raison, PendingSince = null };
            return depuis >= TimeSpan.FromMinutes(settings.MinOnMinutes)
                ? new BoilerDemandState(false, now, null, DemandReasons.None)
                : previous with { Reason = DemandReasons.MinOn, PendingSince = null };
        }

        if (!voulue) return previous with { Reason = DemandReasons.None, PendingSince = null };

        var attente = previous.PendingSince ?? now;
        if (now - attente < TimeSpan.FromSeconds(settings.ConfirmationSeconds))
            return previous with { Reason = DemandReasons.Confirming, PendingSince = attente };
        if (raison != DemandReasons.Frost && depuis < TimeSpan.FromMinutes(settings.MinOffMinutes))
            return previous with { Reason = DemandReasons.MinOff, PendingSince = attente };

        return new BoilerDemandState(true, now, null, raison);
    }

    private static (bool Voulue, string Raison) Wanted(IReadOnlyList<RoomDemand> rooms, BoilerDemandSettings settings)
    {
        if (rooms.Count == 0) return (false, DemandReasons.NoRoom);
        if (rooms.Any(r => r.Frost)) return (true, DemandReasons.Frost);
        if (!rooms.Any(r => r.Informed)) return (true, DemandReasons.NoInformation);
        if (rooms.Any(r => r.Demanding && r.Urgent)) return (true, DemandReasons.ColdRoom);
        if (rooms.Where(r => r.Demanding).Sum(r => r.Weight) >= settings.Threshold - 1e-9) return (true, DemandReasons.Threshold);
        return (false, DemandReasons.None);
    }

    /// <summary>Libellés des raisons, pour l'écran.</summary>
    public static string Label(string reason) => reason switch
    {
        RoomReasons.Unknown => "thermostat inconnu",
        RoomReasons.NoInformation => "sans information",
        RoomReasons.Frost => "sous le hors-gel",
        RoomReasons.Off => "arrêtée",
        RoomReasons.Window => "fenêtre ouverte",
        RoomReasons.Preheating => "préchauffage",
        RoomReasons.Heating => "une vanne chauffe",
        RoomReasons.BelowTarget => "sous la consigne",
        RoomReasons.Satisfied => "à température",
        DemandReasons.NoRoom => "aucune pièce",
        DemandReasons.NoInformation => "aucune pièce ne répond : demande par sécurité",
        DemandReasons.ColdRoom => "une pièce est à plus de 1 °C sous sa consigne",
        DemandReasons.Threshold => "assez de pièces demandent",
        DemandReasons.Confirming => "demande en cours de confirmation",
        DemandReasons.MinOff => "arrêt minimal en cours",
        DemandReasons.MinOn => "marche minimale en cours",
        _ => "aucune demande",
    };
}
