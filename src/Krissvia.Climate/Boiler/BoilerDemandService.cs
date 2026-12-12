using System.Text.Json;
using Krissvia.Climate.Thermostats;
using Krissvia.Core.Configuration;

namespace Krissvia.Climate.Boiler;

/// <summary>Réglages de la demande de chauffe refusés, avec la raison à montrer telle quelle.</summary>
public sealed class BoilerDemandValidationException(string message) : Exception(message);

/// <summary>
/// La demande de chauffe : réglages enregistrés (un document <c>chaudiere/config</c>), et un passage après chaque tick
/// des thermostats, qui lit leurs instantanés et décide (<see cref="BoilerDemand"/>). Désactivée, elle ne fait rien.
/// </summary>
public sealed class BoilerDemandService(IConfigurationStore store, ThermostatService thermostats, ThermostatEngine engine, TimeProvider clock)
{
    public const string Collection = "chaudiere";
    public const string DocumentId = "config";

    private readonly object _verrou = new();
    private BoilerDemandSettings _reglages = new();
    private BoilerDemandState _etat = BoilerDemandState.Initial;
    private IReadOnlyList<RoomDemand> _pieces = [];
    private DateTimeOffset? _dernierPassage;

    public BoilerDemandSettings Settings => _reglages;

    public BoilerDemandState State
    {
        get { lock (_verrou) return _etat; }
    }

    public IReadOnlyList<RoomDemand> Rooms
    {
        get { lock (_verrou) return _pieces; }
    }

    /// <summary>Instant du dernier passage ; null tant qu'elle n'a rien calculé (désactivée, ou pas encore démarrée).</summary>
    public DateTimeOffset? LastTickAt
    {
        get { lock (_verrou) return _dernierPassage; }
    }

    /// <summary>Raison pour laquelle les réglages enregistrés n'ont pas pu être lus au démarrage.</summary>
    public string? LoadError { get; private set; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var document = (await store.ListAsync(Collection, ct)).FirstOrDefault(d => d.Id == DocumentId);
        if (document is null) return;

        try
        {
            var reglages = JsonSerializer.Deserialize<BoilerDemandSettings>(document.Json, ThermostatService.Json)
                           ?? throw new JsonException("document vide");
            reglages.Validate();
            _reglages = reglages;
            LoadError = null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            LoadError = ex.Message;
        }
    }

    /// <summary>Vérifie, enregistre, puis applique. Chaque pièce doit être un thermostat existant.</summary>
    public async Task<BoilerDemandSettings> SaveAsync(BoilerDemandSettings reglages, CancellationToken ct = default)
    {
        try
        {
            reglages.Validate();
        }
        catch (ArgumentException ex)
        {
            throw new BoilerDemandValidationException(ex.Message);
        }

        foreach (var piece in reglages.Rooms)
            if (thermostats.Get(piece.ThermostatId) is null)
                throw new BoilerDemandValidationException($"pièce : le thermostat « {piece.ThermostatId} » n'existe pas.");

        await store.SaveAsync(Collection, new ConfigurationDocument(DocumentId, JsonSerializer.Serialize(reglages, ThermostatService.Json)), ct);
        lock (_verrou)
        {
            _reglages = reglages;
            LoadError = null;
            if (!reglages.Enabled)
            {
                _etat = BoilerDemandState.Initial;
                _pieces = [];
                _dernierPassage = null;
            }
        }

        return reglages;
    }

    /// <summary>Un passage : appelé après chaque tick des thermostats. Désactivée, ne fait rien.</summary>
    public void Tick()
    {
        var reglages = _reglages;
        if (!reglages.Enabled) return;

        var maintenant = clock.GetUtcNow();
        lock (_verrou)
        {
            var avant = _pieces.ToDictionary(p => p.Id, p => p.Demanding, StringComparer.Ordinal);
            _pieces = reglages.Rooms
                .Select(r => BoilerDemand.Room(r, thermostats.Get(r.ThermostatId), engine.GetSnapshot(r.ThermostatId),
                    avant.GetValueOrDefault(r.ThermostatId), reglages.FrostTemperature))
                .ToList();
            _etat = BoilerDemand.Decide(_etat, _pieces, reglages, maintenant);
            _dernierPassage = maintenant;
        }
    }
}
