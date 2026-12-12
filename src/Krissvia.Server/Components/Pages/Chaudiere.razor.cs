using System.Globalization;
using Krissvia.Climate.Boiler;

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

    private Modele _m = new();
    private BoilerDemandState _etat = BoilerDemandState.Initial;
    private IReadOnlyList<RoomDemand> _pieces = [];
    private List<ThermostatSettings> _thermostats = [];
    private string? _erreur;
    private Timer? _minuterie;

    protected override void OnInitialized()
    {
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
            Snackbar.Add("Réglages enregistrés.", Severity.Success);
        }
        catch (BoilerDemandValidationException ex)
        {
            _erreur = ex.Message;
        }
    }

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
        };
    }
}
