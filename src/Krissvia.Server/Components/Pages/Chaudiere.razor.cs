using System.Globalization;
using Krissvia.Climate.Boiler;
using Krissvia.Contracts;
using Krissvia.Core.Registry;

namespace Krissvia.Server.Components.Pages;

/// <summary>
/// Chaudière : la demande de chauffe du moment (relue toutes les 5 s) et ses réglages, enregistrés d'un bloc par
/// <see cref="BoilerDemandService.SaveAsync"/>. La relecture ne touche que l'état, pas la saisie en cours.
/// </summary>
public partial class Chaudiere : IDisposable
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    [Inject] private BoilerDemandService Service { get; set; } = default!;
    [Inject] private ThermostatService Thermostats { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private TimeProvider Horloge { get; set; } = default!;
    [Inject] private IEntityRegistry Registre { get; set; } = default!;

    private Modele _m = new();
    private BoilerDemandState _etat = BoilerDemandState.Initial;
    private IReadOnlyList<RoomDemand> _pieces = [];
    private List<ThermostatSettings> _thermostats = [];
    private List<RegisteredEntity> _interrupteurs = [];
    private BoilerOrder? _ordre;
    private string? _erreur;
    private Timer? _minuterie;

    protected override async Task OnInitializedAsync()
    {
        // Les interrupteurs qu'aucun thermostat ne pilote : un radiateur ne peut pas être le relais de la chaudière.
        var radiateurs = Thermostats.List().SelectMany(t => t.SwitchEntityIds).ToHashSet(StringComparer.Ordinal);
        _interrupteurs = [.. (await Registre.ListAsync())
            .Where(e => e.Kind == EntityKind.Switch && e.Enabled && !e.Missing && !radiateurs.Contains(e.EntityId))
            .OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)];

        // Les thermostats à vannes d'abord : ce sont eux qui demandent de l'eau chaude.
        _thermostats = [.. Thermostats.List()
            .OrderByDescending(t => t.Actuator != HeatingActuator.Relay)
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
        Recharger();
        Lire();
        _minuterie = new Timer(_ => InvokeAsync(() =>
        {
            Lire();
            StateHasChanged();
        }), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private void Lire()
    {
        _etat = Service.State;
        _pieces = Service.Rooms;
        _ordre = Service.LastOrder;
    }

    private void Recharger()
    {
        _erreur = null;
        _m = Modele.Depuis(Service.Settings);
    }

    private async Task EnregistrerAsync()
    {
        try
        {
            await Service.SaveAsync(_m.Vers());
            _erreur = null;
            Lire();
            Snackbar.Add("Réglages enregistrés.", Severity.Success);
        }
        catch (BoilerDemandValidationException ex)
        {
            _erreur = ex.Message;
        }
    }

    private string NomEntite(string id) => _interrupteurs.FirstOrDefault(e => e.EntityId == id)?.DisplayName ?? id;

    private string NomThermostat(string id) => Thermostats.Get(id)?.Name is { Length: > 0 } n ? n : id;

    private string Heure(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Horloge.LocalTimeZone).ToString("HH:mm", Fr);

    private static string Nombre(double v) => v.ToString("0.##", Fr);

    private static string Majuscule(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Fr) + s[1..];

    public void Dispose() => _minuterie?.Dispose();

    /// <summary>Le formulaire, converti en <see cref="BoilerDemandSettings"/> à l'enregistrement.</summary>
    private sealed class Modele
    {
        private static readonly BoilerDemandSettings Defaut = new();

        public bool Actif { get; set; }
        public IReadOnlyCollection<string> Thermostats { get; set; } = [];
        public Dictionary<string, double> PoidsParPiece { get; } = new(StringComparer.Ordinal);
        public double Seuil { get; set; } = Defaut.Threshold;
        public int Confirmation { get; set; } = Defaut.ConfirmationSeconds;
        public int MarcheMin { get; set; } = Defaut.MinOnMinutes;
        public int ArretMin { get; set; } = Defaut.MinOffMinutes;
        public double HorsGel { get; set; } = Defaut.FrostTemperature;
        public BoilerOutput Sortie { get; set; }
        public string? Relais { get; set; }
        public bool Inverse { get; set; }

        public double Poids(string id) => PoidsParPiece.GetValueOrDefault(id, 1);

        public static Modele Depuis(BoilerDemandSettings r)
        {
            var m = new Modele
            {
                Actif = r.Enabled,
                Thermostats = r.Rooms.Select(p => p.ThermostatId).ToHashSet(StringComparer.Ordinal),
                Seuil = r.Threshold,
                Confirmation = r.ConfirmationSeconds,
                MarcheMin = r.MinOnMinutes,
                ArretMin = r.MinOffMinutes,
                HorsGel = r.FrostTemperature,
                Sortie = r.Output,
                Relais = r.RelayEntityId,
                Inverse = r.RelayInverted,
            };
            foreach (var p in r.Rooms) m.PoidsParPiece[p.ThermostatId] = p.Weight;
            return m;
        }

        public BoilerDemandSettings Vers() => new()
        {
            Enabled = Actif,
            Rooms = [.. Thermostats.Select(id => new BoilerRoom(id, Poids(id)))],
            Threshold = Seuil,
            ConfirmationSeconds = Confirmation,
            MinOnMinutes = MarcheMin,
            MinOffMinutes = ArretMin,
            FrostTemperature = HorsGel,
            Output = Sortie,
            // Sans sortie relais, le relais choisi n'est pas gardé : il ne pilote plus rien.
            RelayEntityId = Sortie == BoilerOutput.Relay ? Relais : null,
            RelayInverted = Sortie == BoilerOutput.Relay && Inverse,
        };
    }
}
