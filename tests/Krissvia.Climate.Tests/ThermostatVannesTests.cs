using System.Text.Json;
using System.Text.Json.Nodes;
using Krissvia.Climate.Boiler;
using Krissvia.Climate.Thermostats;
using Krissvia.Contracts;
using Krissvia.Core.Commands;
using Krissvia.Core.Registry;
using Krissvia.Core.Tests;
using Microsoft.Extensions.Time.Testing;

namespace Krissvia.Climate.Tests;

/// <summary>
/// Mode « Consigne de vanne » (docs/CHAUFFAGE-EAU.md § 1.3 et 1.4). Comme pour les relais, on vérifie les ORDRES
/// envoyés aux vannes, pas la croyance du moteur. Le faux bus joue la vanne : un ordre accepté change sa valeur publiée,
/// sauf quand le test la rend désobéissante.
/// </summary>
public class ThermostatVannesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);   // un mercredi, 12:00

    /// <summary>Bus de test qui garde les arguments, et fait obéir la vanne.</summary>
    private sealed class BusVannes(FakeStateReader etats, FakeTimeProvider horloge) : ICommandBus
    {
        public List<EntityCommand> Envoyes { get; } = [];
        public Func<EntityCommand, CommandOutcome> Respond { get; set; } = _ => CommandOutcome.Accepted;
        public bool VanneObeit { get; set; } = true;

        public Task<CommandOutcome> SendAsync(string entityId, string command, CommandPriority priority = CommandPriority.Normal,
            int? ttlSeconds = null, CancellationToken ct = default) =>
            SendAsync(new EntityCommand(entityId, command) { Priority = priority }, ct);

        public Task<CommandOutcome> SendAsync(EntityCommand command, CancellationToken ct = default)
        {
            Envoyes.Add(command);
            var issue = Respond(command);
            if (issue == CommandOutcome.Accepted && VanneObeit && command.EntityId.StartsWith("valve.", StringComparison.Ordinal))
                Obeir(command);
            return Task.FromResult(issue);
        }

        public Task<VerifiedCommandResult> SendVerifiedAsync(EntityCommand command, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            Envoyes.Add(command);
            return Task.FromResult(new VerifiedCommandResult(Respond(command), CommandVerification.Confirmed));
        }

        public IReadOnlyList<CommandRecord> RecentCommands => [];

        private void Obeir(EntityCommand c)
        {
            var valeur = etats.Get(c.EntityId) is { Value.ValueKind: JsonValueKind.Object } s
                ? JsonNode.Parse(s.Value.GetRawText())!.AsObject()
                : new JsonObject();
            switch (c.Command)
            {
                case StandardCommands.TurnOn: valeur["mode"] = "heat"; break;
                case StandardCommands.TurnOff: valeur["mode"] = "off"; break;
                case StandardCommands.SetTemperature: valeur["target"] = c.Args!.Value.GetProperty("temperature").GetDouble(); break;
                case StandardCommands.SetExternalTemperature: valeur["sensor"] = "remote"; break;
            }

            etats.Set(c.EntityId, JsonSerializer.SerializeToElement(valeur), horloge.GetUtcNow());
        }
    }

    private sealed class Banc
    {
        public FakeTimeProvider Horloge { get; } = new(T0);
        public FakeStateReader Etats { get; } = new();
        public BusVannes Bus { get; }
        public EntityRegistry Registre { get; } = new(new InMemoryEntityRepository());
        public ThermostatInhibitor Inhibiteur { get; }
        public ThermostatEngine Moteur { get; }
        public MemoryHeatingSlopeStore Pentes { get; } = new();

        public string Vanne { get; }
        public string Vanne2 { get; }
        public string PartDeChauffe { get; }
        public string SondeDeLaVanne { get; }
        public string Sonde { get; }
        public string Fenetre { get; }
        public string Radiateur { get; }

        public Banc()
        {
            Bus = new BusVannes(Etats, Horloge);
            Inhibiteur = new ThermostatInhibitor(Bus);
            Moteur = new ThermostatEngine(Etats, Registre, Bus, Inhibiteur, Horloge, Pentes);

            static DeviceDescriptor Tete(string id, string nom) => new()
            {
                UniqueId = id, Name = nom,
                Entities =
                [
                    new EntityDescriptor
                    {
                        UniqueId = $"{id}:valve", Kind = EntityKind.HeatingValve, Min = 5, Max = 30, Step = 0.5,
                        Commands = [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.SetTemperature, StandardCommands.SetExternalTemperature],
                    },
                    new EntityDescriptor { UniqueId = $"{id}:local_temperature", Kind = EntityKind.Sensor, DeviceClass = DeviceClasses.Temperature },
                    new EntityDescriptor { UniqueId = $"{id}:heat_percentage_hour", Kind = EntityKind.Sensor, DeviceClass = DeviceClasses.HeatingDuty, Unit = Units.Percent },
                ],
            };

            Registre.RegisterAsync("z2m",
            [
                Tete("v1", "Vanne salon"),
                Tete("v2", "Vanne salon fenetre"),
                new DeviceDescriptor
                {
                    UniqueId = "sonde", Name = "Sonde salon",
                    Entities = [new EntityDescriptor { UniqueId = "sonde:t", Kind = EntityKind.Sensor, DeviceClass = DeviceClasses.Temperature }],
                },
                new DeviceDescriptor
                {
                    UniqueId = "fen", Name = "Fenetre salon",
                    Entities = [new EntityDescriptor { UniqueId = "fen:c", Kind = EntityKind.BinarySensor, DeviceClass = DeviceClasses.Opening }],
                },
                new DeviceDescriptor
                {
                    UniqueId = "rad", Name = "Radiateur chambre",
                    Entities = [new EntityDescriptor { UniqueId = "rad:s", Kind = EntityKind.Switch, Commands = [StandardCommands.TurnOn, StandardCommands.TurnOff] }],
                },
            ]).GetAwaiter().GetResult();

            string Id(string unique) => Registre.FindByUniqueIdAsync("z2m", unique).GetAwaiter().GetResult()!.EntityId;
            Vanne = Id("v1:valve");
            Vanne2 = Id("v2:valve");
            PartDeChauffe = Id("v1:heat_percentage_hour");
            SondeDeLaVanne = Id("v1:local_temperature");
            Sonde = Id("sonde:t");
            Fenetre = Id("fen:c");
            Radiateur = Id("rad:s");
        }

        /// <summary>Confort à 20 °C, mode manuel, une vanne.</summary>
        public ThermostatSettings Salon(Func<ThermostatSettings, ThermostatSettings>? ajuster = null)
        {
            var t = new ThermostatSettings
            {
                Id = "salon", Name = "Salon", TemperatureEntityId = Sonde, SwitchEntityIds = [],
                Actuator = HeatingActuator.ValveSetpoint, ValveEntityIds = [Vanne], ManualMode = ThermostatMode.Comfort,
            };
            return ajuster?.Invoke(t) ?? t;
        }

        public async Task<ThermostatSnapshot> DemarrerAsync(params ThermostatSettings[] t)
        {
            await Moteur.ConfigureAsync(t);
            return await TickAsync();
        }

        public async Task<ThermostatSnapshot> TickAsync()
        {
            await Moteur.TickAsync();
            return Moteur.GetSnapshot("salon")!;
        }

        /// <summary>Avance l'horloge en ticks de 10 s, comme la boucle de production ; la sonde publie toutes les minutes.</summary>
        public async Task<ThermostatSnapshot> AvancerAsync(TimeSpan duree, double? piece = null)
        {
            for (var t = TimeSpan.Zero; t < duree; t += TimeSpan.FromSeconds(10))
            {
                Horloge.Advance(TimeSpan.FromSeconds(10));
                if (piece is { } p && (Horloge.GetUtcNow() - T0).TotalSeconds % 60 == 0) Mesurer(p);
                await Moteur.TickAsync();
            }

            return Moteur.GetSnapshot("salon")!;
        }

        public void Mesurer(double temperature) => Etats.Set(Sonde, temperature, Horloge.GetUtcNow());

        /// <summary>Ce que la vanne publie d'elle-même (réglée à la main, planning interne, chauffe).</summary>
        public void Publier(string vanne, object valeur) => Etats.Set(vanne, JsonSerializer.SerializeToElement(valeur), Horloge.GetUtcNow());

        public List<EntityCommand> Ordres(string? commande = null, string? entite = null) =>
            Bus.Envoyes.Where(c => (commande is null || c.Command == commande) && (entite is null || c.EntityId == entite)).ToList();

        public static double Temperature(EntityCommand c) => c.Args!.Value.GetProperty("temperature").GetDouble();

        public void Oublier() => Bus.Envoyes.Clear();
    }

    // ── Ordres de base ───────────────────────────────────────────────────────

    [Fact]
    public async Task Au_demarrage_la_vanne_recoit_le_mode_la_consigne_et_la_temperature_de_la_piece_une_seule_fois()
    {
        var b = new Banc();
        b.Mesurer(18.34);

        var s = await b.DemarrerAsync(b.Salon());

        Assert.Equal([StandardCommands.TurnOn, StandardCommands.SetTemperature, StandardCommands.SetExternalTemperature],
            b.Ordres().Select(c => c.Command));
        Assert.All(b.Ordres(), c => Assert.Equal(b.Vanne, c.EntityId));
        Assert.Equal(20, Banc.Temperature(b.Ordres(StandardCommands.SetTemperature).Single()));
        Assert.Equal(18.3, Banc.Temperature(b.Ordres(StandardCommands.SetExternalTemperature).Single()));
        Assert.Equal(ThermostatStatus.Idle, s.Status);   // la vanne n'a pas encore dit qu'elle chauffe

        b.Oublier();
        await b.AvancerAsync(TimeSpan.FromMinutes(5), piece: 18.34);

        Assert.Empty(b.Ordres());   // rien ne change : rien n'est réécrit (piles)
    }

    [Fact]
    public async Task La_consigne_est_alignee_sur_le_pas_et_les_bornes_de_la_vanne()
    {
        var b = new Banc();
        b.Mesurer(18);

        await b.DemarrerAsync(b.Salon(t => t with { TargetOverride = 20.3 }));
        Assert.Equal(20.5, Banc.Temperature(b.Ordres(StandardCommands.SetTemperature).Single()));

        b.Oublier();
        await b.Moteur.ConfigureAsync([b.Salon(t => t with { ManualMode = ThermostatMode.FrostProtection, FrostProtectionTemperature = 4 })]);
        await b.TickAsync();
        Assert.Equal(5, Banc.Temperature(b.Ordres(StandardCommands.SetTemperature).Single()));   // minimum de la vanne
    }

    [Fact]
    public async Task Un_changement_de_mode_n_envoie_que_la_nouvelle_consigne()
    {
        var b = new Banc();
        b.Mesurer(18);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        await b.Moteur.ConfigureAsync([b.Salon(t => t with { ManualMode = ThermostatMode.Eco })]);
        await b.TickAsync();

        var ordre = Assert.Single(b.Ordres());
        Assert.Equal(StandardCommands.SetTemperature, ordre.Command);
        Assert.Equal(16.5, Banc.Temperature(ordre));
    }

    [Fact]
    public async Task Toutes_les_vannes_du_thermostat_recoivent_les_memes_ordres()
    {
        var b = new Banc();
        b.Mesurer(18);

        await b.DemarrerAsync(b.Salon(t => t with { ValveEntityIds = [b.Vanne, b.Vanne2] }));

        Assert.Equal(3, b.Ordres(entite: b.Vanne).Count);
        Assert.Equal(3, b.Ordres(entite: b.Vanne2).Count);
    }

    // ── Température de la pièce ──────────────────────────────────────────────

    [Fact]
    public async Task La_temperature_de_la_piece_part_au_changement_de_0_1_et_toutes_les_10_minutes()
    {
        var b = new Banc();
        b.Mesurer(18.0);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        b.Mesurer(18.04);
        await b.AvancerAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(b.Ordres());   // arrondie, elle n'a pas changé

        b.Mesurer(18.1);
        await b.AvancerAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(18.1, Banc.Temperature(b.Ordres(StandardCommands.SetExternalTemperature).Single()));

        b.Oublier();
        await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 18.1);
        Assert.Equal(18.1, Banc.Temperature(b.Ordres(StandardCommands.SetExternalTemperature).Single()));   // rafraîchie, pour qu'elle ne la croie pas perdue
    }

    [Fact]
    public async Task Une_vanne_qui_sert_de_sonde_ne_recoit_pas_sa_propre_temperature()
    {
        var b = new Banc();
        b.Etats.Set(b.SondeDeLaVanne, 18.0, T0);

        await b.DemarrerAsync(b.Salon(t => t with { TemperatureEntityId = b.SondeDeLaVanne }));

        Assert.Empty(b.Ordres(StandardCommands.SetExternalTemperature));
        Assert.Single(b.Ordres(StandardCommands.SetTemperature));
    }

    [Fact]
    public async Task Sonde_perdue_la_vanne_continue_de_reguler_sur_sa_propre_sonde()
    {
        var b = new Banc();
        b.Mesurer(18);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        var s = await b.AvancerAsync(TimeSpan.FromMinutes(61));   // la sonde se tait

        Assert.Equal(ThermostatStatus.SensorLost, s.Status);
        Assert.Empty(b.Ordres(StandardCommands.TurnOff));          // pas de coupure en plein hiver
        Assert.Empty(b.Inhibiteur.GetReasons("salon"));
        // Plus aucune température envoyée : la vanne revient d'elle-même sur sa sonde.
        b.Oublier();
        await b.AvancerAsync(TimeSpan.FromMinutes(20));
        Assert.Empty(b.Ordres());

        b.Mesurer(18.5);   // la sonde revient
        await b.AvancerAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(18.5, Banc.Temperature(b.Ordres(StandardCommands.SetExternalTemperature).Single()));
    }

    // ── Arrêt et fenêtre ─────────────────────────────────────────────────────

    [Fact]
    public async Task En_mode_off_la_vanne_est_arretee_et_ne_recoit_plus_rien()
    {
        var b = new Banc();
        b.Mesurer(18);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        await b.Moteur.ConfigureAsync([b.Salon(t => t with { ManualMode = ThermostatMode.Off })]);
        var s = await b.AvancerAsync(TimeSpan.FromMinutes(30), piece: 18);

        Assert.Equal(ThermostatStatus.Off, s.Status);
        var ordre = Assert.Single(b.Ordres());
        Assert.Equal(StandardCommands.TurnOff, ordre.Command);

        b.Oublier();
        await b.Moteur.ConfigureAsync([b.Salon()]);
        await b.TickAsync();
        // Remise en marche : le mode, puis la température de la pièce. La consigne, inchangée, n'est pas réécrite.
        Assert.Equal([StandardCommands.TurnOn, StandardCommands.SetExternalTemperature], b.Ordres().Select(c => c.Command));
    }

    [Fact]
    public async Task Fenetre_ouverte_en_mode_couper_la_vanne_est_arretee_puis_relancee()
    {
        var b = new Banc();
        b.Mesurer(18);
        b.Etats.Set(b.Fenetre, false, T0);
        await b.DemarrerAsync(b.Salon(t => t with { OpeningEntityIds = [b.Fenetre] }));
        b.Oublier();

        b.Etats.Set(b.Fenetre, true, b.Horloge.GetUtcNow());
        var s = await b.AvancerAsync(TimeSpan.FromMinutes(3), piece: 18);

        Assert.Equal(ThermostatStatus.WindowOpen, s.Status);
        Assert.Equal(StandardCommands.TurnOff, Assert.Single(b.Ordres()).Command);
        Assert.Empty(b.Inhibiteur.GetReasons("salon"));   // pas par l'inhibiteur : la vanne est sur piles

        b.Oublier();
        b.Etats.Set(b.Fenetre, false, b.Horloge.GetUtcNow());
        s = await b.AvancerAsync(TimeSpan.FromMinutes(3), piece: 18);

        Assert.NotEqual(ThermostatStatus.WindowOpen, s.Status);
        Assert.Contains(b.Ordres(), c => c.Command == StandardCommands.TurnOn);
    }

    [Fact]
    public async Task Fenetre_ouverte_en_mode_eco_la_vanne_recoit_la_consigne_eco()
    {
        var b = new Banc();
        b.Mesurer(18);
        b.Etats.Set(b.Fenetre, false, T0);
        await b.DemarrerAsync(b.Salon(t => t with { OpeningEntityIds = [b.Fenetre], OpeningAction = WindowAction.Eco }));
        b.Oublier();

        b.Etats.Set(b.Fenetre, true, b.Horloge.GetUtcNow());
        var s = await b.AvancerAsync(TimeSpan.FromMinutes(3), piece: 18);

        Assert.Equal(ThermostatStatus.WindowOpen, s.Status);
        Assert.Empty(b.Ordres(StandardCommands.TurnOff));
        Assert.Equal(16.5, Banc.Temperature(b.Ordres(StandardCommands.SetTemperature).Single()));
    }

    [Fact]
    public async Task Le_delestage_ne_touche_pas_une_vanne()
    {
        var b = new Banc();
        b.Mesurer(18);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        await b.Inhibiteur.InhibitAsync("salon", [], InhibitionReasons.Delestage);
        await b.AvancerAsync(TimeSpan.FromMinutes(1), piece: 18);

        Assert.Empty(b.Ordres(StandardCommands.TurnOff));
    }

    // ── Rattrapage ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Une_vanne_reglee_a_la_main_est_rattrapee_trois_minutes_apres_le_dernier_ordre()
    {
        var b = new Banc();
        b.Mesurer(18);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        // Quelqu'un tourne la tête : consigne 25 °C, et son planning interne.
        b.Publier(b.Vanne, new { target = 25.0, mode = "auto", heating = true, temperature = 19.0, sensor = "remote" });
        await b.AvancerAsync(TimeSpan.FromMinutes(2), piece: 18);
        Assert.Empty(b.Ordres(StandardCommands.SetTemperature));   // la vanne peut encore être en train de suivre

        await b.AvancerAsync(TimeSpan.FromMinutes(2), piece: 18);

        var rattrapes = b.Ordres().Where(c => c.Command != StandardCommands.SetExternalTemperature).ToList();
        Assert.Equal([StandardCommands.TurnOn, StandardCommands.SetTemperature], rattrapes.Select(c => c.Command));
        Assert.All(rattrapes, c => Assert.EndsWith(":rattrapage", c.Origin));
        Assert.Equal(20, Banc.Temperature(rattrapes[1]));

        b.Oublier();
        await b.AvancerAsync(TimeSpan.FromMinutes(5), piece: 18);
        Assert.Empty(b.Ordres(StandardCommands.SetTemperature));   // elle a suivi : plus rien
    }

    [Fact]
    public async Task Une_vanne_qui_n_obeit_pas_est_relancee_au_plus_toutes_les_trois_minutes()
    {
        var b = new Banc();
        b.Mesurer(18);
        b.Bus.VanneObeit = false;
        b.Publier(b.Vanne, new { target = 17.0, mode = "heat", heating = false, temperature = 18.0, sensor = "local" });

        await b.DemarrerAsync(b.Salon());
        await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 18);

        // Au démarrage, puis à 3, 6 et 9 min.
        Assert.Equal(4, b.Ordres(StandardCommands.SetTemperature).Count);
    }

    [Fact]
    public async Task Un_ordre_refuse_est_renvoye_apres_30_secondes_pas_a_chaque_passage()
    {
        var b = new Banc();
        b.Mesurer(18);
        b.Bus.Respond = _ => CommandOutcome.Failed;

        await b.DemarrerAsync(b.Salon());
        await b.AvancerAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(3, b.Ordres(StandardCommands.TurnOn).Count);   // 0, 30 et 60 s
        Assert.Empty(b.Ordres(StandardCommands.SetTemperature));      // le mode d'abord
    }

    // ── Ce que montre le thermostat ──────────────────────────────────────────

    [Fact]
    public async Task La_chauffe_et_la_puissance_viennent_des_vannes()
    {
        var b = new Banc();
        b.Mesurer(18);
        await b.DemarrerAsync(b.Salon());

        b.Publier(b.Vanne, new { target = 20.0, mode = "heat", heating = true, temperature = 19.0, sensor = "remote" });
        b.Etats.Set(b.PartDeChauffe, 40.0, b.Horloge.GetUtcNow());
        var s = await b.TickAsync();

        Assert.Equal(ThermostatStatus.Heating, s.Status);
        Assert.True(s.Heating);
        Assert.Equal(0.4, s.Power, 3);
        Assert.Equal(0, s.Integral);
    }

    [Fact]
    public async Task Au_dessus_de_la_consigne_le_statut_dit_inertie_sans_ordre()
    {
        var b = new Banc();
        b.Mesurer(21.5);
        await b.DemarrerAsync(b.Salon());
        b.Oublier();

        var s = await b.AvancerAsync(TimeSpan.FromMinutes(1), piece: 21.5);

        Assert.Equal(ThermostatStatus.Coasting, s.Status);
        Assert.Empty(b.Ordres(StandardCommands.TurnOff));
    }

    [Fact]
    public async Task Une_vanne_absente_du_registre_est_signalee()
    {
        var b = new Banc();
        b.Mesurer(18);

        var s = await b.DemarrerAsync(b.Salon(t => t with { ValveEntityIds = [b.Vanne, "valve.vanne_cuisine"] }));

        Assert.Equal(ThermostatStatus.UnknownSwitch, s.Status);
        Assert.Equal(["valve.vanne_cuisine"], s.UnknownSwitches);
        Assert.DoesNotContain(b.Ordres(), c => c.EntityId == "valve.vanne_cuisine");
        Assert.Equal(3, b.Ordres(entite: b.Vanne).Count);
    }

    // ── Sans actionneur (suivi seulement) ────────────────────────────────────

    private static ThermostatSettings SansActionneur(ThermostatSettings t) =>
        t with { Actuator = HeatingActuator.None, ValveEntityIds = [] };

    [Fact]
    public async Task Sans_actionneur_le_thermostat_calcule_consigne_et_statut_sans_rien_envoyer()
    {
        var b = new Banc();
        b.Mesurer(18);

        var s = await b.DemarrerAsync(b.Salon(SansActionneur));
        await b.AvancerAsync(TimeSpan.FromMinutes(5), piece: 18);

        Assert.Empty(b.Ordres());
        Assert.Equal(ThermostatStatus.Idle, s.Status);
        Assert.Equal(20, s.Target);
        Assert.Equal(18, s.Temperature);
        Assert.False(s.Heating);
        Assert.Equal(0, s.Power);
        Assert.Empty(s.UnknownSwitches);

        // Et la pièce compte dans la demande de chauffe, sur l'écart à sa consigne.
        var piece = BoilerDemand.Room(new BoilerRoom("salon"), b.Salon(SansActionneur), s, false, 7);
        Assert.True(piece.Demanding);
        Assert.Equal(RoomReasons.BelowTarget, piece.Reason);
        Assert.True(piece.Urgent);   // 2 °C sous la consigne
    }

    [Fact]
    public async Task Sans_actionneur_la_fenetre_et_le_prechauffage_changent_le_statut()
    {
        var b = new Banc();
        b.Mesurer(16);
        var planning = new WeeklySchedule
        {
            Days = new Dictionary<DayOfWeek, IReadOnlyList<ScheduleSlot>>
            {
                [DayOfWeek.Wednesday] = [new ScheduleSlot(TimeSpan.FromHours(13), TimeSpan.FromHours(15), ThermostatMode.Comfort)],
            },
            DefaultMode = ThermostatMode.Eco,
        };

        var s = await b.DemarrerAsync(b.Salon(t => SansActionneur(t) with { ScheduleActive = true, Schedule = planning }));
        Assert.Equal(ThermostatStatus.Preheating, s.Status);
        Assert.Equal(20, s.Target);

        await b.Moteur.ConfigureAsync([b.Salon(t => SansActionneur(t) with { OpeningEntityIds = [b.Fenetre] })]);
        b.Etats.Set(b.Fenetre, false, b.Horloge.GetUtcNow());
        await b.TickAsync();
        b.Etats.Set(b.Fenetre, true, b.Horloge.GetUtcNow());
        s = await b.AvancerAsync(TimeSpan.FromMinutes(3), piece: 16);

        Assert.Equal(ThermostatStatus.WindowOpen, s.Status);
        Assert.Empty(b.Ordres());
        Assert.False(BoilerDemand.Room(new BoilerRoom("salon"), b.Salon(SansActionneur), s, true, 7).Demanding);
    }

    [Fact]
    public void Sans_actionneur_le_thermostat_ne_pilote_ni_relais_ni_vanne()
    {
        var t = new ThermostatSettings
        {
            Id = "bureau", TemperatureEntityId = "sensor.t", SwitchEntityIds = [], Actuator = HeatingActuator.None,
        };
        t.Validate();

        Assert.Throws<ArgumentException>(() => (t with { ValveEntityIds = ["valve.v"] }).Validate());
        Assert.Throws<ArgumentException>(() => (t with { SwitchEntityIds = ["switch.r"] }).Validate());
    }

    // ── Préchauffage et pente ────────────────────────────────────────────────

    [Fact]
    public async Task Le_prechauffage_envoie_une_surconsigne_puis_la_consigne_exacte()
    {
        var b = new Banc();
        b.Mesurer(16);
        var planning = new WeeklySchedule
        {
            Days = new Dictionary<DayOfWeek, IReadOnlyList<ScheduleSlot>>
            {
                [DayOfWeek.Wednesday] = [new ScheduleSlot(TimeSpan.FromHours(13), TimeSpan.FromHours(15), ThermostatMode.Comfort)],
            },
            DefaultMode = ThermostatMode.Eco,
        };

        // 12:00, confort à 13:00 : 4 °C à gagner à 30 min par degré, le préchauffage commence tout de suite.
        var s = await b.DemarrerAsync(b.Salon(t => t with { ScheduleActive = true, Schedule = planning }));

        Assert.Equal(ThermostatStatus.Preheating, s.Status);
        Assert.Equal(20, s.Target);
        Assert.Equal(22, Banc.Temperature(b.Ordres(StandardCommands.SetTemperature).Single()));

        b.Oublier();
        b.Mesurer(19.8);   // presque arrivée
        await b.AvancerAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(20, Banc.Temperature(b.Ordres(StandardCommands.SetTemperature).Single()));
    }

    [Fact]
    public async Task La_pente_s_apprend_quand_la_vanne_chauffe_grande_ouverte()
    {
        var b = new Banc();
        b.Mesurer(17);
        await b.DemarrerAsync(b.Salon());
        b.Publier(b.Vanne, new { target = 20.0, mode = "heat", heating = true, temperature = 19.0, sensor = "remote" });

        await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 17);
        Assert.Null(b.Moteur.GetSnapshot("salon")!.Slope);
        var s = await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 17.6);

        Assert.NotNull(s.Slope);
    }

    private sealed class Chaudiere : IHotWaterSource
    {
        public bool? IsHeatingWater { get; set; }
    }

    [Fact]
    public async Task Chaudiere_commandee_et_arretee_la_pente_ne_s_apprend_pas()
    {
        var b = new Banc();
        var chaudiere = new Chaudiere { IsHeatingWater = false };
        b.Moteur.HotWater = chaudiere;
        b.Mesurer(17);
        await b.DemarrerAsync(b.Salon());
        b.Publier(b.Vanne, new { target = 20.0, mode = "heat", heating = true, temperature = 19.0, sensor = "remote" });

        await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 17);
        var s = await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 17.6);
        Assert.Null(s.Slope);   // la vanne s'ouvrait sur de l'eau froide : cette montée ne dit rien de la pièce

        // Chaudière en demande, puis non commandée (null) : la pente s'apprend comme avant.
        chaudiere.IsHeatingWater = true;
        await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 17.6);
        s = await b.AvancerAsync(TimeSpan.FromMinutes(10), piece: 18.2);
        Assert.NotNull(s.Slope);
    }

    // ── Les relais ne changent pas ───────────────────────────────────────────

    [Fact]
    public async Task Un_thermostat_a_relais_recoit_les_memes_ordres_avec_ou_sans_thermostat_a_vannes_a_cote()
    {
        static ThermostatSettings Chambre(Banc b) => new()
        {
            Id = "chambre", Name = "Chambre", TemperatureEntityId = b.Sonde, SwitchEntityIds = [b.Radiateur],
            ManualMode = ThermostatMode.Comfort,
        };

        async Task<List<(string, string, TimeSpan)>> OrdresDuRadiateur(bool avecVannes)
        {
            var b = new Banc();
            b.Mesurer(18.6);
            await b.Moteur.ConfigureAsync(avecVannes ? [Chambre(b), b.Salon()] : [Chambre(b)]);
            var ordres = new List<(string, string, TimeSpan)>();
            for (var i = 0; i < 6 * 60; i++)   // une heure
            {
                await b.Moteur.TickAsync();
                ordres.AddRange(b.Bus.Envoyes.Where(c => c.EntityId == b.Radiateur).Select(c => (c.Command, c.Origin, b.Horloge.GetUtcNow() - T0)));
                b.Bus.Envoyes.Clear();
                b.Horloge.Advance(TimeSpan.FromSeconds(10));
                if (i % 6 == 0) b.Mesurer(18.6 + i * 0.002);
            }

            return ordres;
        }

        var seul = await OrdresDuRadiateur(avecVannes: false);
        var accompagne = await OrdresDuRadiateur(avecVannes: true);

        Assert.NotEmpty(seul);
        Assert.Equal(seul, accompagne);
    }
}
