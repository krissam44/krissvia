using System.Text.Json;
using Krissvia.Contracts;
using Krissvia.Plugin.Zigbee2Mqtt.Z2m;

namespace Krissvia.Plugin.Zigbee2Mqtt.Tests;

/// <summary>
/// La tête thermostatique SONOFF TRV Gen2 (TRV-ZBT), d'après ses exposes documentés par Zigbee2MQTT
/// (zigbee2mqtt.io/devices/TRV-ZBT, 12/12/2026) — PAS encore relevés sur une vraie vanne, montée en janvier 2027 : à
/// refaire avec son <c>bridge/devices</c> dès qu'elle est appairée (docs/CHAUFFAGE-EAU.md, § 5, PR 2). Le pas de consigne
/// (0,5) vient de la constante du convertisseur Zigbee2MQTT ; la page ne le montre pas.
/// </summary>
public class VanneSonoffTests
{
    private const string Ieee = "0x5c0272fffe000011";
    private const string Nom = "Vanne séjour";
    private const string Vanne = $"{Ieee}:valve";

    private static readonly string Appareils = $$"""
        [
          {
            "ieee_address": "{{Ieee}}", "friendly_name": "{{Nom}}", "type": "EndDevice", "disabled": false,
            "definition": { "vendor": "SONOFF", "model": "TRV-ZBT", "description": "Zigbee thermostatic radiator valve",
              "exposes": [
                { "type": "climate", "features": [
                  { "type": "numeric", "name": "occupied_heating_setpoint", "property": "occupied_heating_setpoint", "unit": "°C", "access": 7, "value_min": 5, "value_max": 30, "value_step": 0.5 },
                  { "type": "numeric", "name": "local_temperature", "property": "local_temperature", "unit": "°C", "access": 5 },
                  { "type": "numeric", "name": "local_temperature_calibration", "property": "local_temperature_calibration", "unit": "°C", "access": 7, "value_min": -10, "value_max": 10, "value_step": 0.2 },
                  { "type": "enum", "name": "system_mode", "property": "system_mode", "access": 7, "values": ["off", "auto", "heat"] },
                  { "type": "enum", "name": "running_state", "property": "running_state", "access": 5, "values": ["idle", "heat"] } ] },
                { "type": "numeric", "name": "battery", "property": "battery", "unit": "%", "access": 5, "value_min": 0, "value_max": 100 },
                { "type": "binary", "name": "child_lock", "property": "child_lock", "access": 7, "value_on": "LOCK", "value_off": "UNLOCK" },
                { "type": "binary", "name": "open_window", "property": "open_window", "access": 7, "value_on": "ON", "value_off": "OFF" },
                { "type": "binary", "name": "open_window_detected", "property": "open_window_detected", "access": 1, "value_on": true, "value_off": false },
                { "type": "numeric", "name": "frost_protection_temperature", "property": "frost_protection_temperature", "unit": "°C", "access": 7, "value_min": 5, "value_max": 15 },
                { "type": "enum", "name": "temperature_sensor_select", "property": "temperature_sensor_select", "access": 7, "values": ["local_temperature", "remote_temperature", "remote_source_offline"] },
                { "type": "numeric", "name": "external_temperature_input", "property": "external_temperature_input", "unit": "°C", "access": 7, "value_min": 0, "value_max": 99.9 },
                { "type": "numeric", "name": "heating_valve_position", "property": "heating_valve_position", "unit": "%", "access": 7, "value_min": 0, "value_max": 100 },
                { "type": "numeric", "name": "idle_valve_position", "property": "idle_valve_position", "unit": "%", "access": 7, "value_min": 0, "value_max": 100 },
                { "type": "numeric", "name": "heat_percentage_hour", "property": "heat_percentage_hour", "unit": "%", "access": 5, "value_min": 0, "value_max": 100 },
                { "type": "binary", "name": "smart_temperature_control", "property": "smart_temperature_control", "access": 7, "value_on": "ON", "value_off": "OFF" },
                { "type": "numeric", "name": "temperature_accuracy", "property": "temperature_accuracy", "unit": "°C", "access": 7, "value_min": -1, "value_max": -0.2, "value_step": 0.2 },
                { "type": "numeric", "name": "linkquality", "property": "linkquality", "unit": "lqi", "access": 1 }
              ] }
          }
        ]
        """;

    private readonly Zigbee2MqttTranslator _t = new("zigbee2mqtt");

    private DeviceDescriptor Declarer(string? appareils = null) =>
        Assert.Single(Assert.Single(_t.TraiterMessage("zigbee2mqtt/bridge/devices", appareils ?? Appareils).OfType<Declare>()).Devices);

    private Dictionary<string, JsonElement> Etat(string json) =>
        _t.TraiterMessage($"zigbee2mqtt/{Nom}", json).OfType<StateBatch>().SelectMany(b => b.States)
            .ToDictionary(s => s.EntityUniqueId, s => s.Value);

    private (PublicationMqtt? Publication, string? Erreur) Ordre(string commande, object? args = null) =>
        _t.Traduire(new CommandRequest
        {
            Id = "1",
            EntityUniqueId = Vanne,
            Command = commande,
            Args = args is null ? null : JsonSerializer.SerializeToElement(args),
        });

    // ── Déclaration ──────────────────────────────────────────────────────────

    [Fact]
    public void La_vanne_donne_sa_sonde_la_vanne_et_trois_mesures_mais_aucun_reglage()
    {
        var vanne = Declarer();

        Assert.Equal(
            [$"{Ieee}:local_temperature", Vanne, $"{Ieee}:battery", $"{Ieee}:open_window_detected", $"{Ieee}:heat_percentage_hour"],
            vanne.Entities.Select(e => e.UniqueId));
    }

    [Fact]
    public void La_vanne_est_une_tete_thermostatique_avec_les_bornes_de_sa_consigne()
    {
        var vanne = Declarer().Entities.Single(e => e.UniqueId == Vanne);

        Assert.Equal(EntityKind.HeatingValve, vanne.Kind);
        Assert.Equal((5.0, 30.0, 0.5), (vanne.Min, vanne.Max, vanne.Step));
        Assert.Equal(
            [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.SetTemperature, StandardCommands.SetExternalTemperature],
            vanne.Commands);
    }

    [Fact]
    public void La_part_de_chauffe_et_la_fenetre_detectee_ont_leurs_classes()
    {
        var entites = Declarer().Entities.ToDictionary(e => e.UniqueId);

        Assert.Equal((DeviceClasses.HeatingDuty, Units.Percent), (entites[$"{Ieee}:heat_percentage_hour"].DeviceClass, entites[$"{Ieee}:heat_percentage_hour"].Unit));
        // Une fenêtre déduite n'est pas un contact : l'alarme ne doit pas la prendre pour une ouverture.
        Assert.Equal(DeviceClasses.WindowDetected, entites[$"{Ieee}:open_window_detected"].DeviceClass);
    }

    [Fact]
    public void Une_tete_sans_temperature_externe_n_en_propose_pas_la_commande()
    {
        var sansExterne = Appareils
            .Replace("external_temperature_input", "autre_reglage")
            .Replace("temperature_sensor_select", "autre_choix");

        var vanne = Declarer(sansExterne).Entities.Single(e => e.UniqueId == Vanne);

        Assert.DoesNotContain(StandardCommands.SetExternalTemperature, vanne.Commands);
    }

    [Fact]
    public void Une_tete_sans_mode_arret_n_est_pas_une_vanne()
    {
        // Sans « off », l'inhibiteur du cœur ne pourrait pas la couper : la sonde seule reste publiée.
        var sansArret = Appareils.Replace("""["off", "auto", "heat"]""", """["auto", "heat"]""");

        var tete = Declarer(sansArret);

        Assert.DoesNotContain(tete.Entities, e => e.Kind == EntityKind.HeatingValve);
        Assert.Contains(tete.Entities, e => e.UniqueId == $"{Ieee}:local_temperature");
    }

    // ── État ─────────────────────────────────────────────────────────────────

    [Fact]
    public void L_etat_de_la_vanne_rassemble_consigne_mode_chauffe_sonde_et_choix_de_sonde()
    {
        Declarer();

        var etat = Etat("""
            { "occupied_heating_setpoint": 19.5, "system_mode": "heat", "running_state": "heat", "local_temperature": 23.4,
              "temperature_sensor_select": "remote_temperature", "heat_percentage_hour": 40, "open_window_detected": false,
              "battery": 90 }
            """);

        var vanne = etat[Vanne];
        Assert.Equal(19.5, vanne.GetProperty("target").GetDouble());
        Assert.Equal("heat", vanne.GetProperty("mode").GetString());
        Assert.True(vanne.GetProperty("heating").GetBoolean());
        Assert.Equal(23.4, vanne.GetProperty("temperature").GetDouble());
        Assert.Equal("remote", vanne.GetProperty("sensor").GetString());
        Assert.Equal(40, etat[$"{Ieee}:heat_percentage_hour"].GetDouble());
        Assert.False(etat[$"{Ieee}:open_window_detected"].GetBoolean());
    }

    [Fact]
    public void Un_message_partiel_complete_l_etat_connu()
    {
        Declarer();
        Etat("""{ "occupied_heating_setpoint": 19.5, "system_mode": "heat", "running_state": "heat" }""");

        var vanne = Etat("""{ "running_state": "idle", "temperature_sensor_select": "remote_source_offline" }""")[Vanne];

        Assert.Equal(19.5, vanne.GetProperty("target").GetDouble());
        Assert.False(vanne.GetProperty("heating").GetBoolean());
        Assert.Equal("remote_offline", vanne.GetProperty("sensor").GetString());
    }

    // ── Ordres ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(StandardCommands.TurnOn, """{"system_mode":"heat"}""")]
    [InlineData(StandardCommands.TurnOff, """{"system_mode":"off"}""")]
    public void Marche_et_arret_passent_par_le_mode(string commande, string charge)
    {
        Declarer();

        var publication = Ordre(commande).Publication;

        Assert.Equal($"zigbee2mqtt/{Nom}/set", publication!.Topic);
        Assert.Equal(charge, publication.Charge);
    }

    [Fact]
    public void Une_consigne_devient_occupied_heating_setpoint()
    {
        Declarer();

        Assert.Equal("""{"occupied_heating_setpoint":20.5}""", Ordre(StandardCommands.SetTemperature, new { temperature = 20.5 }).Publication!.Charge);
    }

    [Theory]
    [InlineData(4.5)]
    [InlineData(30.5)]
    [InlineData(20.3)]
    public void Une_consigne_hors_bornes_ou_hors_du_pas_est_refusee(double consigne)
    {
        Declarer();

        var (publication, erreur) = Ordre(StandardCommands.SetTemperature, new { temperature = consigne });

        Assert.Null(publication);
        Assert.NotNull(erreur);
    }

    [Fact]
    public void La_temperature_externe_s_ecrit_avec_le_choix_de_la_sonde_externe()
    {
        Declarer();

        var charge = Ordre(StandardCommands.SetExternalTemperature, new { temperature = 21.34 }).Publication!.Charge;

        Assert.Equal("""{"external_temperature_input":21.3,"temperature_sensor_select":"remote_temperature"}""", charge);
    }

    [Fact]
    public void Une_temperature_externe_nulle_ramene_la_vanne_sur_sa_sonde()
    {
        Declarer();

        var charge = Ordre(StandardCommands.SetExternalTemperature, new { temperature = (double?)null }).Publication!.Charge;

        Assert.Equal("""{"temperature_sensor_select":"local_temperature"}""", charge);
    }
}
