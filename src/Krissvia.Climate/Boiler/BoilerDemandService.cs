using System.Text.Json;
using Krissvia.Climate.Thermostats;
using Krissvia.Contracts;
using Krissvia.Core.Commands;
using Krissvia.Core.Configuration;
using Krissvia.Core.Registry;
using Krissvia.Core.States;

namespace Krissvia.Climate.Boiler;

/// <summary>Réglages de la demande de chauffe refusés, avec la raison à montrer telle quelle.</summary>
public sealed class BoilerDemandValidationException(string message) : Exception(message);

/// <summary>
/// La demande de chauffe : réglages enregistrés (un document <c>chaudiere/config</c>), et un passage après chaque tick
/// des thermostats, qui lit leurs instantanés et décide (<see cref="BoilerDemand"/>), puis commande le relais de la
/// chaudière si elle en a un (<see cref="ApplyAsync"/>). Désactivée, elle ne fait rien.
/// </summary>
public sealed class BoilerDemandService(
    IConfigurationStore store,
    ThermostatService thermostats,
    ThermostatEngine engine,
    IEntityRegistry registry,
    IEntityStateReader states,
    ICommandBus commands,
    TimeProvider clock) : IHotWaterSource
{
    public const string Collection = "chaudiere";
    public const string DocumentId = "config";

    /// <summary>Origine des ordres au relais, dans le journal des ordres.</summary>
    public const string Origin = "chaudiere";

    /// <summary>
    /// Délai laissé au relais pour publier l'état ordonné, avant de le rattraper s'il ne l'a pas pris ; c'est aussi
    /// l'attente avant de renvoyer un ordre refusé. Le même qu'un radiateur.
    /// </summary>
    public static readonly TimeSpan DelaiDeRattrapage = ThermostatEngine.DelaiDeRattrapage;

    private readonly SemaphoreSlim _ordres = new(1, 1);
    private BoilerOrder? _dernierOrdre;
    private bool? _relaisConnu;   // l'état du relais que le dernier ordre accepté a donné ; null : inconnu ou refusé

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

    /// <summary>Le dernier ordre envoyé au relais ; null tant qu'aucun n'est parti depuis le démarrage.</summary>
    public BoilerOrder? LastOrder
    {
        get { lock (_verrou) return _dernierOrdre; }
    }

    /// <inheritdoc />
    /// <remarks>
    /// La demande décidée au dernier passage, celle que reçoit le relais. Null sans relais, ou tant que rien n'est
    /// calculé : la chaudière suit alors sa propre régulation, et l'apprentissage ne l'attend pas.
    /// </remarks>
    public bool? IsHeatingWater
    {
        get
        {
            if (_reglages.DrivenRelay is null) return null;
            lock (_verrou) return _dernierPassage is null ? null : _etat.Demand;
        }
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

    /// <summary>
    /// Vérifie, enregistre, puis applique. Chaque pièce doit être un thermostat existant, et le relais un switch connu
    /// qu'aucun thermostat ne pilote. Un relais qui n'est plus commandé (sortie retirée, demande désactivée, autre
    /// relais) est d'abord laissé en demande : la chaudière reprend sa propre régulation au lieu de rester arrêtée.
    /// </summary>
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

        if (reglages.Output == BoilerOutput.Relay && reglages.RelayEntityId is { } relais)
        {
            if (await registry.GetAsync(relais, ct) is not { Missing: false } entite)
                throw new BoilerDemandValidationException($"relais : l'entité « {relais} » n'existe pas.");
            if (entite.Kind != EntityKind.Switch)
                throw new BoilerDemandValidationException($"relais : « {relais} » n'est pas un interrupteur.");
            if (thermostats.List().FirstOrDefault(t => t.SwitchEntityIds.Contains(relais, StringComparer.Ordinal)) is { } pilote)
                throw new BoilerDemandValidationException($"relais : « {relais} » est déjà un radiateur du thermostat « {pilote.Name} ».");
        }

        // Sous le verrou des ordres jusqu'au bout : un passage ne doit pas renvoyer, entre la libération et les nouveaux
        // réglages, l'ancien ordre au relais qu'on vient de libérer.
        await _ordres.WaitAsync(ct);
        try
        {
            var ancien = _reglages;
            if (ancien.DrivenRelay is { } libere && libere != reglages.DrivenRelay)
            {
                await EnvoyerAsync(libere, true, ancien.RelayOnFor(true), Origin + ":liberation", ct);
                lock (_verrou) _relaisConnu = null;   // ce relais n'est plus suivi
            }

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
        }
        finally
        {
            _ordres.Release();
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
            // Au premier passage, une chaudière à relais est tenue pour en demande : c'est la position de secours du relais,
            // et un redémarrage de Krissvia ne doit pas l'arrêter le temps de la confirmation si une pièce a froid. Sans
            // date de changement, la marche minimale ne retient pas un arrêt justifié.
            var precedent = _dernierPassage is null && reglages.DrivenRelay is not null ? _etat with { Demand = true } : _etat;
            _etat = BoilerDemand.Decide(precedent, _pieces, reglages, maintenant);
            _dernierPassage = maintenant;
        }
    }

    /// <summary>
    /// Donne la demande au relais, après <see cref="Tick"/>. N'envoie que sur changement ; un ordre refusé est renvoyé
    /// <see cref="DelaiDeRattrapage"/> plus tard, et un relais qui publie un état contraire à l'ordre accepté (coupé à
    /// la main, redémarré, ordre perdu) est rattrapé après ce même délai. Un relais muet ou indisponible n'est pas
    /// rattrapé : on ne sait rien de son contact.
    /// </summary>
    public async Task ApplyAsync(CancellationToken ct = default)
    {
        if (_reglages.DrivenRelay is null) return;

        await _ordres.WaitAsync(ct);
        try
        {
            var reglages = _reglages;   // relus sous le verrou : un enregistrement a pu les changer pendant l'attente
            if (reglages.DrivenRelay is not { } relais) return;

            bool demande;
            BoilerOrder? dernier;
            bool? connu;
            lock (_verrou)
            {
                if (_dernierPassage is null) return;   // rien de calculé : le relais garde sa position
                demande = _etat.Demand;
                dernier = _dernierOrdre;
                connu = _relaisConnu;
            }

            var allume = reglages.RelayOnFor(demande);
            var maintenant = clock.GetUtcNow();
            var origine = Origin;
            var memeRelais = dernier?.EntityId == relais;
            if (memeRelais && connu == allume)
            {
                if (maintenant - dernier!.At < DelaiDeRattrapage) return;
                if (!(states.Get(relais) is { Available: true } s && s.TryGetBool(out var vu) && vu != allume)) return;
                origine += ":rattrapage";   // le journal des ordres dit que le relais n'avait pas suivi
            }
            else if (memeRelais && connu is null && dernier!.RelayOn == allume && maintenant - dernier.At < DelaiDeRattrapage)
            {
                return;   // refusé il y a peu : on laisse au plugin le temps de revenir
            }

            await EnvoyerAsync(relais, demande, allume, origine, ct);
        }
        finally
        {
            _ordres.Release();
        }
    }

    private async Task EnvoyerAsync(string relais, bool demande, bool allume, string origine, CancellationToken ct)
    {
        CommandOutcome issue;
        try
        {
            issue = await commands.SendAsync(
                new EntityCommand(relais, allume ? StandardCommands.TurnOn : StandardCommands.TurnOff) { Origin = origine }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            issue = CommandOutcome.Failed;
        }

        var accepte = issue == CommandOutcome.Accepted;
        lock (_verrou)
        {
            _dernierOrdre = new BoilerOrder(relais, demande, allume, clock.GetUtcNow(), accepte, origine);
            _relaisConnu = accepte ? allume : null;
        }
    }
}
