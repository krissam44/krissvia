using System.Text.Json;
using Krissvia.Climate.Boiler;
using Krissvia.Climate.Thermostats;
using Krissvia.Contracts;
using Krissvia.Core.Configuration;
using Krissvia.Core.History;
using Krissvia.Core.Registry;
using Krissvia.Core.States;
using Krissvia.Core.Tests;
using Microsoft.Extensions.Time.Testing;

namespace Krissvia.Climate.Tests;

/// <summary>La demande de chauffe (docs/CHAUFFAGE-EAU.md § 4) : la pièce, la décision, et le service qui ne fait rien désactivé.</summary>
public class BoilerDemandTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly BoilerDemandSettings Reglages = new() { Enabled = true, Rooms = [new BoilerRoom("salon")] };

    private static ThermostatSettings Thermostat(string id = "salon", WindowAction fenetre = WindowAction.Cut) => new()
    {
        Id = id, Name = id == "salon" ? "Salon" : id, TemperatureEntityId = "sensor.t", SwitchEntityIds = [],
        Actuator = HeatingActuator.ValveSetpoint, ValveEntityIds = ["valve.v"], OpeningAction = fenetre,
    };

    private static ThermostatSnapshot Instantane(double? piece, double consigne = 20, bool chauffe = false,
        ThermostatStatus statut = ThermostatStatus.Idle, string id = "salon") =>
        new(id, statut, ThermostatMode.Comfort, consigne, piece, null, 0, chauffe, 0, [], []);

    private static RoomDemand Piece(ThermostatSnapshot? s, bool avant = false, double poids = 1, ThermostatSettings? t = null) =>
        BoilerDemand.Room(new BoilerRoom("salon", poids), t ?? Thermostat(), s, avant, 7);

    // ── La pièce ─────────────────────────────────────────────────────────────

    [Fact]
    public void Une_vanne_qui_chauffe_fait_demander_la_piece()
    {
        var p = Piece(Instantane(20, chauffe: true));

        Assert.True(p.Demanding);
        Assert.Equal(RoomReasons.Heating, p.Reason);
        Assert.Equal("Salon", p.Name);
    }

    [Theory]
    [InlineData(19.6, false, true)]    // 0,4 °C sous la consigne : elle demande, même si la vanne n'a rien dit
    [InlineData(19.8, false, false)]   // 0,2 °C : pas encore
    [InlineData(19.8, true, true)]     // mais une pièce qui demandait continue jusqu'à 0,1 °C
    [InlineData(19.95, true, false)]
    public void L_ecart_sous_la_consigne_a_son_hysteresis(double piece, bool avant, bool attendue)
    {
        Assert.Equal(attendue, Piece(Instantane(piece), avant).Demanding);
    }

    [Fact]
    public void Arretee_ou_fenetre_coupee_la_piece_ne_demande_pas_sauf_sous_le_hors_gel()
    {
        Assert.Equal(RoomReasons.Off, Piece(Instantane(15, statut: ThermostatStatus.Off)).Reason);
        Assert.False(Piece(Instantane(15, statut: ThermostatStatus.WindowOpen)).Demanding);

        // Fenêtre en repli Éco : la pièce régule encore, à la consigne Éco.
        var eco = Piece(Instantane(15, consigne: 16.5, statut: ThermostatStatus.WindowOpen), t: Thermostat(fenetre: WindowAction.Eco));
        Assert.True(eco.Demanding);

        var gel = Piece(Instantane(6, statut: ThermostatStatus.Off));
        Assert.True(gel.Demanding);
        Assert.True(gel.Frost);
    }

    [Fact]
    public void Une_piece_qui_prechauffe_demande()
    {
        var p = Piece(Instantane(19.9, statut: ThermostatStatus.Preheating));

        Assert.True(p.Demanding);
        Assert.Equal(RoomReasons.Preheating, p.Reason);
    }

    [Fact]
    public void Plus_de_1_degre_sous_la_consigne_la_piece_est_urgente()
    {
        Assert.True(Piece(Instantane(18.9)).Urgent);
        Assert.False(Piece(Instantane(19.5)).Urgent);
    }

    [Fact]
    public void Sans_sonde_ni_vanne_qui_parle_la_piece_n_a_pas_d_information()
    {
        Assert.False(Piece(Instantane(null)).Informed);
        Assert.False(Piece(Instantane(15, statut: ThermostatStatus.SensorLost)).Informed);   // sa dernière valeur ne compte plus
        Assert.True(Piece(Instantane(15, chauffe: true, statut: ThermostatStatus.SensorLost)).Demanding);   // la vanne, si
        Assert.Equal(RoomReasons.Unknown, Piece(null).Reason);
    }

    // ── La décision ──────────────────────────────────────────────────────────

    private static RoomDemand Demande(double poids = 1, bool urgente = false, bool horsGel = false) =>
        new("p", "P", poids, true, RoomReasons.Heating, urgente, horsGel, true);

    private static RoomDemand Satisfaite(double poids = 1) => new("q", "Q", poids, false, RoomReasons.Satisfied, false, false, true);

    /// <summary>Fait tourner la décision sur une durée, par pas de 10 s, avec les mêmes pièces.</summary>
    private static BoilerDemandState Pendant(BoilerDemandState etat, TimeSpan duree, ref DateTimeOffset t, BoilerDemandSettings r, params RoomDemand[] pieces)
    {
        for (var e = TimeSpan.Zero; e < duree; e += TimeSpan.FromSeconds(10))
        {
            t += TimeSpan.FromSeconds(10);
            etat = BoilerDemand.Decide(etat, pieces, r, t);
        }

        return etat;
    }

    [Fact]
    public void La_demande_attend_deux_minutes_de_confirmation()
    {
        var t = T0;
        var e = BoilerDemand.Decide(BoilerDemandState.Initial, [Demande()], Reglages, t);
        Assert.False(e.Demand);
        Assert.Equal(DemandReasons.Confirming, e.Reason);

        e = Pendant(e, TimeSpan.FromSeconds(110), ref t, Reglages, Demande());
        Assert.False(e.Demand);
        e = Pendant(e, TimeSpan.FromSeconds(10), ref t, Reglages, Demande());
        Assert.True(e.Demand);
        Assert.Equal(t, e.ChangedAt);
    }

    [Fact]
    public void Une_vanne_qui_s_entrouvre_un_instant_ne_declenche_rien()
    {
        var t = T0;
        var e = Pendant(BoilerDemandState.Initial, TimeSpan.FromSeconds(60), ref t, Reglages, Demande());
        e = Pendant(e, TimeSpan.FromSeconds(10), ref t, Reglages, Satisfaite());
        e = Pendant(e, TimeSpan.FromSeconds(90), ref t, Reglages, Demande());

        Assert.False(e.Demand);   // la confirmation est repartie de zéro
    }

    [Fact]
    public void Les_poids_s_additionnent_jusqu_au_seuil()
    {
        var r = Reglages with { ConfirmationSeconds = 0 };

        Assert.False(BoilerDemand.Decide(BoilerDemandState.Initial, [Demande(0.5), Satisfaite()], r, T0).Demand);
        Assert.True(BoilerDemand.Decide(BoilerDemandState.Initial, [Demande(0.5), Demande(0.5)], r, T0).Demand);
        // Une salle de bain à 0,5 mais à plus de 1 °C sous sa consigne déclenche seule.
        var froide = BoilerDemand.Decide(BoilerDemandState.Initial, [Demande(0.5, urgente: true)], r, T0);
        Assert.True(froide.Demand);
        Assert.Equal(DemandReasons.ColdRoom, froide.Reason);
    }

    [Fact]
    public void Marche_et_arret_minimaux_evitent_les_cycles_courts()
    {
        var r = Reglages with { ConfirmationSeconds = 0 };
        var t = T0;
        var e = BoilerDemand.Decide(BoilerDemandState.Initial, [Demande()], r, t);
        Assert.True(e.Demand);

        e = Pendant(e, TimeSpan.FromMinutes(5), ref t, r, Satisfaite());
        Assert.True(e.Demand);   // marche minimale
        Assert.Equal(DemandReasons.MinOn, e.Reason);
        e = Pendant(e, TimeSpan.FromMinutes(5), ref t, r, Satisfaite());
        Assert.False(e.Demand);

        e = Pendant(e, TimeSpan.FromMinutes(5), ref t, r, Demande());
        Assert.False(e.Demand);   // arrêt minimal
        Assert.Equal(DemandReasons.MinOff, e.Reason);
        e = Pendant(e, TimeSpan.FromMinutes(5), ref t, r, Demande());
        Assert.True(e.Demand);
    }

    [Fact]
    public void Le_hors_gel_passe_outre_l_arret_minimal()
    {
        var r = Reglages with { ConfirmationSeconds = 0 };
        var arretee = new BoilerDemandState(false, T0, null, DemandReasons.None);

        var e = BoilerDemand.Decide(arretee, [Demande(horsGel: true)], r, T0.AddMinutes(1));

        Assert.True(e.Demand);
        Assert.Equal(DemandReasons.Frost, e.Reason);
    }

    [Fact]
    public void Si_aucune_piece_ne_repond_la_demande_est_forcee()
    {
        var r = Reglages with { ConfirmationSeconds = 0 };
        var muette = new RoomDemand("p", "P", 1, false, RoomReasons.NoInformation, false, false, false);

        var e = BoilerDemand.Decide(BoilerDemandState.Initial, [muette], r, T0);

        Assert.True(e.Demand);
        Assert.Equal(DemandReasons.NoInformation, e.Reason);
        Assert.False(BoilerDemand.Decide(BoilerDemandState.Initial, [muette, Satisfaite()], r, T0).Demand);
        Assert.False(BoilerDemand.Decide(BoilerDemandState.Initial, [], r, T0).Demand);
    }

    [Theory]
    [InlineData(0.0, "poids")]
    [InlineData(11.0, "poids")]
    public void Un_poids_hors_bornes_est_refuse(double poids, string message)
    {
        var ex = Assert.Throws<ArgumentException>(() => (Reglages with { Rooms = [new BoilerRoom("salon", poids)] }).Validate());
        Assert.Contains(message, ex.Message);
    }

    // ── Le service et l'entité ───────────────────────────────────────────────

    private sealed class MagasinEnMemoire : IConfigurationStore
    {
        public Dictionary<(string, string), string> Documents { get; } = [];

        public Task<IReadOnlyList<ConfigurationDocument>> ListAsync(string collection, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ConfigurationDocument>>(Documents.Where(kv => kv.Key.Item1 == collection)
                .Select(kv => new ConfigurationDocument(kv.Key.Item2, kv.Value)).ToList());

        public Task SaveAsync(string collection, ConfigurationDocument document, CancellationToken ct = default)
        {
            Documents[(collection, document.Id)] = document.Json;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string collection, string id, CancellationToken ct = default) =>
            Task.FromResult(Documents.Remove((collection, id)));
    }

    private sealed class Ecrivain : IEntityStateWriter
    {
        public List<(string EntityId, JsonElement Value)> Ecrits { get; } = [];

        public void Update(string entityId, JsonElement value, DateTimeOffset? measuredAt = null) => Ecrits.Add((entityId, value));

        public void SetAvailability(string entityId, bool available) { }
    }

    private sealed class Banc
    {
        public FakeTimeProvider Horloge { get; } = new(T0);
        public MagasinEnMemoire Magasin { get; } = new();
        public EntityRegistry Registre { get; } = new(new InMemoryEntityRepository());
        public FakeStateReader Etats { get; } = new();
        public ThermostatEngine Moteur { get; }
        public ThermostatService Thermostats { get; }
        public BoilerDemandService Service { get; }
        public BoilerDemandEntities Entites { get; }
        public Ecrivain Ecrivain { get; } = new();

        public Banc()
        {
            var bus = new ScriptedCommander();
            Moteur = new ThermostatEngine(Etats, Registre, bus, new ThermostatInhibitor(bus), Horloge);
            Thermostats = new ThermostatService(Magasin, Registre, Moteur);
            Service = new BoilerDemandService(Magasin, Thermostats, Moteur, Horloge);
            Entites = new BoilerDemandEntities(Service, Registre, Ecrivain);
        }
    }

    [Fact]
    public async Task Desactivee_elle_ne_calcule_ni_ne_publie_rien()
    {
        var b = new Banc();

        b.Service.Tick();
        await b.Entites.PublishAsync();

        Assert.Null(b.Service.LastTickAt);
        Assert.Empty(b.Ecrivain.Ecrits);
        Assert.Empty(await b.Registre.ListAsync());   // aucune entité déclarée : rien n'apparaît sur le Pi
    }

    [Fact]
    public async Task Une_piece_doit_etre_un_thermostat_existant()
    {
        var b = new Banc();

        var ex = await Assert.ThrowsAsync<BoilerDemandValidationException>(() => b.Service.SaveAsync(Reglages));

        Assert.Contains("salon", ex.Message);
        Assert.Empty(b.Magasin.Documents);
    }

    [Fact]
    public async Task Les_reglages_survivent_a_un_redemarrage()
    {
        var b = new Banc();
        b.Magasin.Documents[(BoilerDemandService.Collection, BoilerDemandService.DocumentId)] =
            JsonSerializer.Serialize(Reglages with { Rooms = [new BoilerRoom("salon", 0.5)], MinOnMinutes = 15 }, ThermostatService.Json);

        await b.Service.LoadAsync();

        Assert.Null(b.Service.LoadError);
        Assert.True(b.Service.Settings.Enabled);
        Assert.Equal(0.5, b.Service.Settings.Rooms.Single().Weight);
        Assert.Equal(15, b.Service.Settings.MinOnMinutes);
    }

    [Fact]
    public async Task Activee_elle_publie_la_demande_et_ses_pieces()
    {
        var b = new Banc();
        b.Magasin.Documents[(BoilerDemandService.Collection, BoilerDemandService.DocumentId)] =
            JsonSerializer.Serialize(Reglages, ThermostatService.Json);
        await b.Service.LoadAsync();

        b.Service.Tick();   // le thermostat n'existe pas : la pièce est inconnue, et sans information
        await b.Entites.PublishAsync();
        await b.Entites.PublishAsync();   // inchangée : pas republiée

        var (id, valeur) = Assert.Single(b.Ecrivain.Ecrits);
        Assert.Equal("sensor.chaudiere_demande_de_chauffe", id);
        Assert.Equal(DeviceClasses.BoilerDemand, (await b.Registre.GetAsync(id))!.DeviceClass);
        Assert.False(valeur.GetProperty("demand").GetBoolean());   // forcée, mais pas encore confirmée
        Assert.Equal(DemandReasons.Confirming, valeur.GetProperty("reason").GetString());
        Assert.Equal("none", valeur.GetProperty("output").GetString());
        var piece = Assert.Single(valeur.GetProperty("rooms").EnumerateArray());
        Assert.Equal(RoomReasons.Unknown, piece.GetProperty("reason").GetString());
    }

    [Fact]
    public void La_demande_est_historisee()
    {
        var etat = BoilerDemandEntities.Etat(Reglages, new BoilerDemandState(true, T0, null, DemandReasons.Threshold), []);

        Assert.Contains(("sensor.d:demand", (double?)1), HistoryValues.Extraire("sensor.d", etat));
    }
}
