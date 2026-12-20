using System.Text.Json.Serialization;
using Krissvia.Core.Scheduling;

namespace Krissvia.Climate.Thermostats;

/// <summary>Modes de chauffe (décret français de 2012), du plus froid au plus chaud.</summary>
public enum ThermostatMode
{
    Off = 0,
    FrostProtection = 1,
    Eco = 2,
    Comfort2 = 3,
    Comfort1 = 4,
    Comfort = 5,
}

/// <summary>
/// Créneau d'un planning de thermostat : un mode de <see cref="Start"/> à <see cref="End"/>. Les règles (fin à minuit,
/// nuit qui finit le lendemain, chevauchements) sont celles de tous les plannings : <see cref="WeeklySlots"/>.
/// </summary>
/// <remarks>
/// DomoMud comprenait un créneau de nuit comme le soir ET le matin du même jour (C11). Changé le 15/10/2026 à la
/// demande de l'utilisateur ; l'import des plannings DomoMud devra convertir.
/// </remarks>
public sealed record ScheduleSlot(TimeSpan Start, TimeSpan End, ThermostatMode Mode) : ITimeSlot
{
    /// <summary>Finit le lendemain matin. Déduit, donc jamais écrit en base ni dans l'API.</summary>
    [JsonIgnore]
    public bool CrossesMidnight => this.CrossesMidnight();
}

/// <summary>Planning hebdomadaire d'un thermostat : créneaux par jour, mode par défaut hors créneau.</summary>
public sealed record WeeklySchedule
{
    public IReadOnlyDictionary<DayOfWeek, IReadOnlyList<ScheduleSlot>> Days { get; init; } =
        new Dictionary<DayOfWeek, IReadOnlyList<ScheduleSlot>>();

    public ThermostatMode DefaultMode { get; init; } = ThermostatMode.Eco;

    /// <summary>Mode à l'heure LOCALE donnée (C12 : en chevauchement, le premier commencé gagne).</summary>
    public ThermostatMode ModeAt(DateTime heureLocale) => WeeklySlots.Active(Days, heureLocale)?.Mode ?? DefaultMode;

    /// <summary>Les chevauchements que perd un créneau de ce jour, nuit de la veille comprise.</summary>
    public IReadOnlyList<SlotOverlap<ScheduleSlot>> Overlaps(DayOfWeek jour) => WeeklySlots.Overlaps(Days, jour);

    /// <summary>Lève une exception lisible pour un créneau hors de la journée ou de durée nulle.</summary>
    public void Validate() => WeeklySlots.Validate(Days);
}

/// <summary>Ce que fait un thermostat quand sa fenêtre est ouverte.</summary>
public enum WindowAction
{
    /// <summary>Radiateurs coupés (inhibition : coupure immédiate, vérifiée, retentée).</summary>
    Cut = 0,

    /// <summary>Régule en Éco : la pièce ne descend pas plus bas, sans chauffer la rue.</summary>
    Eco = 1,

    /// <summary>Régule en hors-gel : protège une pièce dont on aurait oublié la fenêtre ouverte tout un hiver.</summary>
    FrostProtection = 2,
}

/// <summary>
/// Ce que pilote un thermostat (docs/CHAUFFAGE-EAU.md, § 1.2). Un thermostat enregistré avant ce réglage n'en a pas :
/// il vaut <see cref="Relay"/>, et suit exactement la même régulation qu'avant.
/// </summary>
public enum HeatingActuator
{
    /// <summary>Des relais tout-ou-rien (<see cref="ThermostatSettings.SwitchEntityIds"/>), par cycles TPI.</summary>
    Relay = 0,

    /// <summary>
    /// Des têtes thermostatiques (<see cref="ThermostatSettings.ValveEntityIds"/>) : Krissvia décide de la consigne et
    /// envoie la température de la pièce, la vanne régule (ThermostatEngine.Vannes.cs).
    /// </summary>
    ValveSetpoint = 1,

    /// <summary>
    /// Rien à piloter : une pièce dont le radiateur n'a pas encore de vanne (docs/CHAUFFAGE-EAU.md § 4.5). Le thermostat
    /// calcule sa consigne (planning, absence, fenêtre, préchauffage) et son statut à partir de sa sonde, n'envoie aucun
    /// ordre, et sa pièce compte dans la demande de chauffe comme les autres (« sous la consigne »).
    /// </summary>
    None = 2,
}

/// <summary>Paramètres de la régulation TPI (valeurs par défaut de DomoMud).</summary>
public sealed record TpiSettings
{
    /// <summary>Proportionnel : puissance par °C d'écart à la consigne.</summary>
    public double Kp { get; init; } = 0.6;

    /// <summary>Feed-forward extérieur : puissance par °C entre la consigne et l'extérieur. 0 = sans.</summary>
    public double Ki { get; init; } = 0.01;

    /// <summary>
    /// Intégral, sur l'erreur cumulée en °C·h. 0 = régulateur proportionnel pur. 0,02 chez DomoMud, trop faible pour corriger
    /// quoi que ce soit ; 0,05 maintenant que l'intégration conditionnelle (<see cref="Tpi"/>) évite l'emballement.
    /// </summary>
    public double Kint { get; init; } = 0.05;

    /// <summary>
    /// Borne de l'intégrale, en °C·h. 2 chez DomoMud : avec Kint = 0,02, l'intégrale n'apportait jamais plus de 4 %
    /// de puissance (24 s par cycle, sous le minimum de marche), donc rien. L'emballement étant maintenant évité par
    /// l'intégration conditionnelle (<see cref="Tpi"/>), la borne peut laisser l'intégrale corriger une anticipation
    /// mal calée : 10, soit 50 % de puissance avec Kint = 0,05.
    /// </summary>
    public double IntegralMax { get; init; } = 10.0;

    public int CycleSeconds { get; init; } = 600;

    /// <summary>En dessous, pas de chauffe (micro-cycle), sauf sous la consigne où on chauffe ce minimum.</summary>
    public int MinOnSeconds { get; init; } = 30;

    /// <summary>Un arrêt plus court que ça devient un cycle plein.</summary>
    public int MinOffSeconds { get; init; } = 30;

    /// <summary>Au-dessus de consigne + ce seuil : on coupe et on laisse l'inertie faire. 0 = désactivé.</summary>
    public double CoastingHigh { get; init; } = 1.0;

    /// <summary>On reprend la régulation une fois redescendu à consigne + ce seuil.</summary>
    public double CoastingLow { get; init; } = 0.3;
}

/// <summary>Configuration d'un thermostat. Toutes les références visent des entités du registre.</summary>
public sealed record ThermostatSettings
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Sonde intérieure (sensor, °C).</summary>
    public required string TemperatureEntityId { get; init; }

    /// <summary>Ce que pilote le thermostat : des relais (par défaut), des têtes thermostatiques, ou rien (suivi seulement).</summary>
    public HeatingActuator Actuator { get; init; } = HeatingActuator.Relay;

    /// <summary>Radiateurs : switches pilotés ensemble. Vide pour un thermostat à vannes.</summary>
    public required IReadOnlyList<string> SwitchEntityIds { get; init; }

    /// <summary>
    /// Têtes thermostatiques (entités <c>heating_valve</c>, contrat 0.4) pilotées ensemble, pour un thermostat à vannes
    /// (<see cref="HeatingActuator.ValveSetpoint"/>) : deux radiateurs dans le séjour. Vide pour un thermostat à relais.
    /// </summary>
    public IReadOnlyList<string> ValveEntityIds { get; init; } = [];

    /// <summary>Sonde extérieure, pour le feed-forward. Facultative.</summary>
    public string? OutdoorTemperatureEntityId { get; init; }

    /// <summary>
    /// Entité météo d'un lieu (sensor <c>weather</c> du plugin Météo), dont la prévision horaire sert à anticiper :
    /// le feed-forward prend la moyenne prévue sur 2 h au lieu de la mesure. Facultative.
    /// </summary>
    public string? ForecastEntityId { get; init; }

    /// <summary>
    /// Anticipation météo active. Vrai par défaut ; l'éteindre garde l'entité choisie, pour comparer avec et sans
    /// (l'interrupteur de DomoMud).
    /// </summary>
    public bool ForecastAnticipation { get; init; } = true;

    /// <summary>
    /// Préchauffage anticipé : avec le planning actif, chauffer avant un créneau plus chaud pour que sa consigne
    /// soit atteinte à l'heure du créneau (pente de chauffe apprise, corrigée par la prévision météo). Vrai par
    /// défaut, comme dans DomoMud.
    /// </summary>
    public bool PreheatEnabled { get; init; } = true;

    /// <summary>
    /// Suit l'absence de la maison (détection de présence, absence programmée, forçage) : passe alors dans
    /// <see cref="AwayMode"/>, et remonte avant un retour programmé. Au choix de chaque thermostat, comme dans
    /// DomoMud : une salle de bain y gagne, un séjour à forte inertie peut préférer garder son planning. Faux par défaut.
    /// </summary>
    public bool FollowAbsence { get; init; }

    /// <summary>Mode pendant l'absence. Hors-gel par défaut ; Off n'empêche pas la remontée avant le retour.</summary>
    public ThermostatMode AwayMode { get; init; } = ThermostatMode.FrostProtection;

    /// <summary>
    /// Ancien capteur d'ouverture unique, encore lu pour les thermostats enregistrés avant
    /// <see cref="OpeningEntityIds"/> ; l'écran de configuration le reporte dans la liste à l'enregistrement.
    /// </summary>
    public string? OpeningEntityId { get; init; }

    /// <summary>
    /// Capteurs d'ouverture (binary_sensor, true = ouvert), facultatifs : une baie à deux vantaux coulissants en a
    /// deux, une pièce à trois baies six. La fenêtre est ouverte dès qu'UN capteur l'est, refermée quand TOUS le sont.
    /// </summary>
    public IReadOnlyList<string> OpeningEntityIds { get; init; } = [];

    /// <summary>Tous les capteurs d'ouverture : la liste, plus l'ancien capteur unique s'il y en a un.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Openings =>
        [.. OpeningEntityIds.Append(OpeningEntityId).OfType<string>().Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)];

    public double ComfortTemperature { get; init; } = 20.0;
    public double EcoTemperature { get; init; } = 16.5;
    public double FrostProtectionTemperature { get; init; } = 7.0;

    public ThermostatMode ManualMode { get; init; } = ThermostatMode.Eco;
    public bool ScheduleActive { get; init; }
    public WeeklySchedule Schedule { get; init; } = new();

    /// <summary>Consigne ajustée à la main (+/-), prioritaire sur le mode tant qu'aucun mode n'est rechoisi.</summary>
    public double? TargetOverride { get; init; }

    public TpiSettings Tpi { get; init; } = new();

    /// <summary>
    /// Auto-TPI (opt-in) : la pièce est identifiée sur son historique et un réglage est PROPOSÉ ; il ne s'applique que
    /// sur demande (AutoTpiService).
    /// </summary>
    public bool AutoTpi { get; init; }

    /// <summary>Type de chauffage : fixe la vitesse de réponse demandée par l'auto-TPI.</summary>
    public HeatingType HeatingType { get; init; } = HeatingType.Electric;

    /// <summary>Sonde muette depuis plus longtemps : chauffage coupé jusqu'à son retour. 0 = désactivé.</summary>
    public int FailsafeMinutes { get; init; } = 60;

    /// <summary>Fenêtre ouverte depuis ce délai : chauffage suspendu.</summary>
    public int OpeningDelayMinutes { get; init; } = 2;

    /// <summary>Fenêtre refermée depuis ce délai : chauffage repris.</summary>
    public int ClosingDelayMinutes { get; init; } = 1;

    /// <summary>Ce que fait le thermostat fenêtre ouverte (après <see cref="OpeningDelayMinutes"/>). Couper par défaut.</summary>
    public WindowAction OpeningAction { get; init; } = WindowAction.Cut;

    public ThermostatMode ModeAt(DateTime heureLocale) => ScheduleActive ? Schedule.ModeAt(heureLocale) : ManualMode;

    public double TargetFor(ThermostatMode mode) => mode switch
    {
        ThermostatMode.Comfort => ComfortTemperature,
        ThermostatMode.Comfort1 => ComfortTemperature - 1,
        ThermostatMode.Comfort2 => ComfortTemperature - 2,
        ThermostatMode.Eco => EcoTemperature,
        _ => FrostProtectionTemperature,
    };

    /// <summary>Lève une exception lisible pour une configuration qui ne peut pas réguler.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new ArgumentException("Thermostat sans identifiant.");
        if (string.IsNullOrWhiteSpace(TemperatureEntityId)) throw new ArgumentException($"{Id} : sonde intérieure manquante.");
        if (Actuator == HeatingActuator.Relay)
        {
            if (SwitchEntityIds.Count == 0) throw new ArgumentException($"{Id} : aucun radiateur à piloter.");
            if (ValveEntityIds.Count > 0) throw new ArgumentException($"{Id} : un thermostat à relais ne pilote pas de vanne.");
        }
        else if (Actuator == HeatingActuator.None)
        {
            if (SwitchEntityIds.Count > 0 || ValveEntityIds.Count > 0)
                throw new ArgumentException($"{Id} : un thermostat sans actionneur ne pilote ni relais ni vanne.");
        }
        else
        {
            if (ValveEntityIds.Count == 0) throw new ArgumentException($"{Id} : aucune vanne à piloter.");
            if (SwitchEntityIds.Count > 0) throw new ArgumentException($"{Id} : un thermostat à vannes ne pilote pas de relais.");
        }

        if (Tpi.CycleSeconds <= 0) throw new ArgumentException($"{Id} : durée de cycle invalide.");
        if (Tpi.CoastingHigh > 0 && Tpi.CoastingLow >= Tpi.CoastingHigh)
            throw new ArgumentException($"{Id} : le seuil bas d'inertie doit être inférieur au seuil haut.");
        if (FailsafeMinutes < 0 || OpeningDelayMinutes < 0 || ClosingDelayMinutes < 0)
            throw new ArgumentException($"{Id} : délai négatif.");
        try
        {
            Schedule.Validate();
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException($"{Id} : {ex.Message}");
        }
    }
}
