using System.Text.Json;
using System.Text.Json.Nodes;
using Krissvia.Contracts;

namespace Krissvia.Plugin.Zigbee2Mqtt.Z2m;

/// <summary>Ordre à publier sur <c>{appareil}/set</c>, ou la raison pour laquelle il n'existe pas.</summary>
internal sealed record OrdreZ2m(JsonObject? Charge, string? Erreur)
{
    public static OrdreZ2m Ok(JsonObject charge) => new(charge, null);
    public static OrdreZ2m Refus(string erreur) => new(null, erreur);
}

/// <summary>
/// Lien entre une entité du contrat et les propriétés Zigbee2MQTT qui la portent : comment lire sa valeur dans
/// un message d'état, comment traduire un ordre en charge <c>/set</c>.
/// </summary>
internal abstract class EntityBinding(string uniqueId, string? nom)
{
    public string UniqueId => uniqueId;
    protected string? Nom => nom;

    public abstract EntityDescriptor Descriptor { get; }

    /// <summary>Valeur de l'entité dans ce message, ou null s'il ne la contient pas.</summary>
    /// <param name="precedente">Dernière valeur connue : une lumière ou un volet se reconstitue par morceaux.</param>
    public abstract JsonElement? Lire(JsonElement etat, JsonElement? precedente);

    /// <summary>
    /// Un événement (appui de bouton) n'est jamais rejoué : ni gardé en cache, ni renvoyé à la resynchronisation,
    /// sinon chaque reconnexion au cœur « rappuierait » sur le bouton.
    /// </summary>
    public virtual bool EstEvenement => false;

    /// <summary>
    /// Propriétés à demander par <c>/get</c> quand la valeur est inconnue. Un relais ne publie qu'au changement
    /// d'état, et Zigbee2MQTT ne retient rien sur le broker : sans demande, le cœur ignorerait pendant des heures
    /// si un radiateur est allumé.
    /// </summary>
    public virtual IReadOnlyList<string> ProprietesADemander => [];

    public virtual OrdreZ2m Commander(string commande, JsonElement? args) =>
        OrdreZ2m.Refus($"commande « {commande} » non prise en charge par cette entité");

    protected static JsonElement Element<T>(T valeur) => JsonSerializer.SerializeToElement(valeur);

    protected static bool Egal(JsonElement a, JsonElement? b) => b is { } v && JsonElement.DeepEquals(a, v);

    protected static JsonNode? Noeud(JsonElement? e) => e is { } v ? JsonNode.Parse(v.GetRawText()) : null;
}

/// <summary>Mesure numérique (température, puissance…), convertie dans l'unité du contrat.</summary>
internal sealed class MesureBinding(
    string uniqueId, string? nom, string propriete, string? classe, string? unite, StateClass classeEtat, double facteur)
    : EntityBinding(uniqueId, nom)
{
    public override EntityDescriptor Descriptor => new()
    {
        UniqueId = UniqueId,
        Kind = EntityKind.Sensor,
        Name = Nom,
        DeviceClass = classe,
        Unit = unite,
        StateClass = classeEtat,
    };

    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente)
    {
        if (!etat.TryGetProperty(propriete, out var v) || !v.TryGetDouble(out var nombre)) return null;
        return Element(facteur == 1 ? nombre : Math.Round(nombre * facteur, 6));
    }
}

/// <summary>
/// Capteur tout-ou-rien, true = état actif (ouvert, présence, fuite…). Zigbee2MQTT le dit lui-même par
/// <c>value_on</c> — pour un contact, <c>value_on: false</c>, car « contact » vaut true quand c'est FERMÉ. Ce n'est
/// qu'en l'absence de <c>value_on</c> que la convention connue s'applique, <paramref name="inverse"/> compris :
/// inverser les deux fois retournerait toutes les portes.
/// </summary>
internal sealed class EtatBinaireBinding(
    string uniqueId, string? nom, string propriete, string? classe, JsonElement? valeurVrai, bool inverse)
    : EntityBinding(uniqueId, nom)
{
    public override EntityDescriptor Descriptor => new()
    {
        UniqueId = UniqueId,
        Kind = EntityKind.BinarySensor,
        Name = Nom,
        DeviceClass = classe,
    };

    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente)
    {
        if (!etat.TryGetProperty(propriete, out var v) || v.ValueKind == JsonValueKind.Null) return null;

        var actif = valeurVrai is { } on
            ? JsonElement.DeepEquals(v, on)
            : (v.ValueKind == JsonValueKind.True) != inverse;
        return Element(actif);
    }
}

/// <summary>Relais : valeur booléenne, ordres marche / arrêt / bascule.</summary>
internal sealed class InterrupteurBinding(
    string uniqueId, string? nom, string propriete, JsonElement? valeurOn, JsonElement? valeurOff, JsonElement? valeurBascule,
    bool lisible = false)
    : EntityBinding(uniqueId, nom)
{
    public override IReadOnlyList<string> ProprietesADemander => lisible ? [propriete] : [];

    public override EntityDescriptor Descriptor => new()
    {
        UniqueId = UniqueId,
        Kind = EntityKind.Switch,
        Name = Nom,
        Commands = [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.Toggle],
    };

    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente) =>
        etat.TryGetProperty(propriete, out var v) && v.ValueKind != JsonValueKind.Null
            ? Element(Egal(v, valeurOn ?? Element("ON")))
            : null;

    public override OrdreZ2m Commander(string commande, JsonElement? args) => commande switch
    {
        StandardCommands.TurnOn => OrdreZ2m.Ok(new JsonObject { [propriete] = Noeud(valeurOn) ?? "ON" }),
        StandardCommands.TurnOff => OrdreZ2m.Ok(new JsonObject { [propriete] = Noeud(valeurOff) ?? "OFF" }),
        StandardCommands.Toggle => OrdreZ2m.Ok(new JsonObject { [propriete] = Noeud(valeurBascule) ?? "TOGGLE" }),
        _ => base.Commander(commande, args),
    };
}

/// <summary>Lumière : valeur <c>{"on": bool, "brightness": 0..100}</c>. Zigbee2MQTT compte la luminosité de 0 à 254.</summary>
internal sealed class LumiereBinding(
    string uniqueId, string? nom, string proprieteEtat, JsonElement? valeurOn, string? proprieteLuminosite, double luminositeMax,
    bool lisible = false)
    : EntityBinding(uniqueId, nom)
{
    public override IReadOnlyList<string> ProprietesADemander => lisible ? [proprieteEtat] : [];

    public override EntityDescriptor Descriptor => new()
    {
        UniqueId = UniqueId,
        Kind = EntityKind.Light,
        Name = Nom,
        Commands = proprieteLuminosite is null
            ? [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.Toggle]
            : [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.Toggle, StandardCommands.SetBrightness],
    };

    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente)
    {
        var aEtat = etat.TryGetProperty(proprieteEtat, out var e) && e.ValueKind != JsonValueKind.Null;
        var aLuminosite = proprieteLuminosite is not null &&
                          etat.TryGetProperty(proprieteLuminosite, out var l) && l.TryGetDouble(out _);
        if (!aEtat && !aLuminosite) return null;

        var valeur = new JsonObject();
        if (precedente is { ValueKind: JsonValueKind.Object } p)
            foreach (var champ in p.EnumerateObject()) valeur[champ.Name] = JsonNode.Parse(champ.Value.GetRawText());

        if (aEtat) valeur["on"] = Egal(e, valeurOn ?? Element("ON"));
        if (aLuminosite)
            valeur["brightness"] = (int)Math.Round(etat.GetProperty(proprieteLuminosite!).GetDouble() * 100 / luminositeMax);

        return Element(valeur);
    }

    public override OrdreZ2m Commander(string commande, JsonElement? args)
    {
        switch (commande)
        {
            case StandardCommands.TurnOn: return OrdreZ2m.Ok(new JsonObject { [proprieteEtat] = "ON" });
            case StandardCommands.TurnOff: return OrdreZ2m.Ok(new JsonObject { [proprieteEtat] = "OFF" });
            case StandardCommands.Toggle: return OrdreZ2m.Ok(new JsonObject { [proprieteEtat] = "TOGGLE" });
            case StandardCommands.SetBrightness when proprieteLuminosite is not null:
                if (args is not { ValueKind: JsonValueKind.Object } a ||
                    !a.TryGetProperty("brightness", out var b) || !b.TryGetDouble(out var pourcent) ||
                    pourcent is < 0 or > 100)
                    return OrdreZ2m.Refus("set_brightness attend {\"brightness\": 0..100}");

                // 0 % éteint : envoyer une luminosité nulle laisse certaines ampoules allumées au minimum.
                return pourcent == 0
                    ? OrdreZ2m.Ok(new JsonObject { [proprieteEtat] = "OFF" })
                    : OrdreZ2m.Ok(new JsonObject
                    {
                        [proprieteEtat] = "ON",
                        [proprieteLuminosite] = (int)Math.Max(1, Math.Round(pourcent * luminositeMax / 100)),
                    });
            default:
                return base.Commander(commande, args);
        }
    }
}

/// <summary>Volet : valeur <c>{"state": "open"|"closed"|…, "position": 0..100}</c>.</summary>
internal sealed class VoletBinding(string uniqueId, string? nom, string? proprieteEtat, string? proprietePosition)
    : EntityBinding(uniqueId, nom)
{
    public override EntityDescriptor Descriptor => new()
    {
        UniqueId = UniqueId,
        Kind = EntityKind.Cover,
        Name = Nom,
        Commands = proprietePosition is null
            ? [StandardCommands.Open, StandardCommands.Close, StandardCommands.Stop]
            : [StandardCommands.Open, StandardCommands.Close, StandardCommands.Stop, StandardCommands.SetPosition],
    };

    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente)
    {
        var aEtat = proprieteEtat is not null && etat.TryGetProperty(proprieteEtat, out var e) && e.ValueKind == JsonValueKind.String;
        var aPosition = proprietePosition is not null && etat.TryGetProperty(proprietePosition, out var p) && p.TryGetDouble(out _);
        if (!aEtat && !aPosition) return null;

        var valeur = new JsonObject();
        if (precedente is { ValueKind: JsonValueKind.Object } avant)
            foreach (var champ in avant.EnumerateObject()) valeur[champ.Name] = JsonNode.Parse(champ.Value.GetRawText());

        if (aEtat) valeur["state"] = etat.GetProperty(proprieteEtat!).GetString()!.ToLowerInvariant();
        if (aPosition) valeur["position"] = etat.GetProperty(proprietePosition!).GetDouble();

        return Element(valeur);
    }

    public override OrdreZ2m Commander(string commande, JsonElement? args)
    {
        if (commande == StandardCommands.SetPosition && proprietePosition is not null)
        {
            return args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("position", out var p) &&
                   p.TryGetDouble(out var position) && position is >= 0 and <= 100
                ? OrdreZ2m.Ok(new JsonObject { [proprietePosition] = position })
                : OrdreZ2m.Refus("set_position attend {\"position\": 0..100}");
        }

        var ordre = commande switch
        {
            StandardCommands.Open => "OPEN",
            StandardCommands.Close => "CLOSE",
            StandardCommands.Stop => "STOP",
            _ => null,
        };

        return ordre is not null && proprieteEtat is not null
            ? OrdreZ2m.Ok(new JsonObject { [proprieteEtat] = ordre })
            : base.Commander(commande, args);
    }
}

/// <summary>Action d'une télécommande ou d'un bouton (« single », « double », « hold »…).</summary>
internal sealed class EvenementBinding(string uniqueId, string? nom, string propriete) : EntityBinding(uniqueId, nom)
{
    public override EntityDescriptor Descriptor => new() { UniqueId = UniqueId, Kind = EntityKind.Event, Name = Nom };

    public override bool EstEvenement => true;

    // Zigbee2MQTT publie parfois une action vide pour « remettre à zéro » : ce n'est pas un appui.
    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente) =>
        etat.TryGetProperty(propriete, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } action
            ? Element(action)
            : null;
}

/// <summary>
/// Tête thermostatique pilotée par consigne (contrat 0.4, <see cref="EntityKind.HeatingValve"/>) : valeur
/// <c>{"target", "mode", "heating", "temperature", "sensor"}</c>, reconstituée par morceaux comme une lumière.
/// </summary>
/// <remarks>
/// Écrit d'après la page Zigbee2MQTT de la SONOFF TRV-ZBT (12/12/2026), PAS encore relevé sur une vraie vanne : à
/// vérifier avec son <c>bridge/devices</c> à l'installation (docs/CHAUFFAGE-EAU.md, § 5, PR 2). Pas de <c>/get</c> :
/// une tête sur piles dort, elle publie d'elle-même ; une demande partirait dans le vide.
/// </remarks>
internal sealed class VanneBinding(
    string uniqueId, string? nom, VanneBinding.Consigne consigne, string proprieteMode, string? proprieteChauffe,
    string? proprieteTemperature, VanneBinding.Externe? externe)
    : EntityBinding(uniqueId, nom)
{
    /// <summary>La consigne et ses bornes, telles que Zigbee2MQTT les déclare.</summary>
    public sealed record Consigne(string Propriete, double? Min, double? Max, double? Pas);

    /// <summary>La température externe (valeur à écrire, bornes) et le choix de sonde qui la fait prendre en compte.</summary>
    public sealed record Externe(string Propriete, double? Min, double? Max, string ProprieteSonde);

    // Valeurs Zigbee2MQTT.
    public const string ModeHeat = "heat";
    public const string ModeOff = "off";
    public const string SondeLocale = "local_temperature";
    public const string SondeExterne = "remote_temperature";
    public const string SondeExternePerdue = "remote_source_offline";

    public override EntityDescriptor Descriptor => new()
    {
        UniqueId = UniqueId,
        Kind = EntityKind.HeatingValve,
        Name = Nom,
        Min = consigne.Min,
        Max = consigne.Max,
        Step = consigne.Pas,
        Commands = externe is null
            ? [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.SetTemperature]
            : [StandardCommands.TurnOn, StandardCommands.TurnOff, StandardCommands.SetTemperature, StandardCommands.SetExternalTemperature],
    };

    public override JsonElement? Lire(JsonElement etat, JsonElement? precedente)
    {
        var valeur = new JsonObject();
        if (precedente is { ValueKind: JsonValueKind.Object } p)
            foreach (var champ in p.EnumerateObject()) valeur[champ.Name] = JsonNode.Parse(champ.Value.GetRawText());

        var lu = false;
        void Poser(string champ, JsonNode? v)
        {
            valeur[champ] = v;
            lu = true;
        }

        if (etat.TryGetProperty(consigne.Propriete, out var c) && c.TryGetDouble(out var cible))
            Poser(HeatingValveFields.Target, cible);
        if (etat.TryGetProperty(proprieteMode, out var m) && m.ValueKind == JsonValueKind.String)
            Poser(HeatingValveFields.Mode, m.GetString());
        if (proprieteChauffe is not null && etat.TryGetProperty(proprieteChauffe, out var r) && r.ValueKind == JsonValueKind.String)
            Poser(HeatingValveFields.Heating, r.GetString() == "heat");
        if (proprieteTemperature is not null && etat.TryGetProperty(proprieteTemperature, out var t) && t.TryGetDouble(out var mesure))
            Poser(HeatingValveFields.Temperature, mesure);
        if (externe is not null && etat.TryGetProperty(externe.ProprieteSonde, out var s) && s.ValueKind == JsonValueKind.String &&
            Sonde(s.GetString()) is { } sonde)
            Poser(HeatingValveFields.Sensor, sonde);

        return lu ? Element(valeur) : null;
    }

    private static string? Sonde(string? z2m) => z2m switch
    {
        SondeLocale => HeatingValveFields.SensorLocal,
        SondeExterne => HeatingValveFields.SensorRemote,
        SondeExternePerdue => HeatingValveFields.SensorRemoteOffline,
        _ => null,
    };

    public override OrdreZ2m Commander(string commande, JsonElement? args)
    {
        switch (commande)
        {
            case StandardCommands.TurnOn:
                return OrdreZ2m.Ok(new JsonObject { [proprieteMode] = ModeHeat });

            case StandardCommands.TurnOff:
                return OrdreZ2m.Ok(new JsonObject { [proprieteMode] = ModeOff });

            case StandardCommands.SetTemperature:
                if (Temperature(args) is not { } t)
                    return OrdreZ2m.Refus("set_temperature attend {\"temperature\": nombre}");
                if (HorsBornes(t, consigne.Min, consigne.Max) is { } bornes)
                    return OrdreZ2m.Refus($"consigne {t} hors des bornes de la vanne ({bornes})");
                // Le cœur envoie une consigne déjà alignée : l'arrondir ici ferait échouer la vérification de l'ordre.
                if (consigne.Pas is > 0 and var pas && Math.Abs(t / pas - Math.Round(t / pas)) > 1e-6)
                    return OrdreZ2m.Refus($"consigne {t} hors du pas de la vanne ({pas})");
                return OrdreZ2m.Ok(new JsonObject { [consigne.Propriete] = t });

            case StandardCommands.SetExternalTemperature when externe is not null:
                if (args is not { ValueKind: JsonValueKind.Object } a || !a.TryGetProperty("temperature", out var v))
                    return OrdreZ2m.Refus("set_external_temperature attend {\"temperature\": nombre ou null}");

                // null : revenir à la sonde de la vanne.
                if (v.ValueKind == JsonValueKind.Null)
                    return OrdreZ2m.Ok(new JsonObject { [externe.ProprieteSonde] = SondeLocale });
                if (!v.TryGetDouble(out var ext))
                    return OrdreZ2m.Refus("set_external_temperature attend {\"temperature\": nombre ou null}");
                if (HorsBornes(ext, externe.Min, externe.Max) is { } limites)
                    return OrdreZ2m.Refus($"température externe {ext} hors des bornes de la vanne ({limites})");

                // Les deux en une fois : la valeur, et le choix de sonde qui la fait prendre en compte.
                return OrdreZ2m.Ok(new JsonObject
                {
                    [externe.Propriete] = Math.Round(ext, 1),
                    [externe.ProprieteSonde] = SondeExterne,
                });

            default:
                return base.Commander(commande, args);
        }
    }

    private static double? Temperature(JsonElement? args) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("temperature", out var t) && t.TryGetDouble(out var v) ? v : null;

    /// <summary>Les bornes, en texte, si la valeur en sort ; null si elle est dedans (ou s'il n'y a pas de borne).</summary>
    private static string? HorsBornes(double v, double? min, double? max) =>
        (min is { } mi && v < mi) || (max is { } ma && v > ma) ? $"{min?.ToString() ?? "…"} à {max?.ToString() ?? "…"}" : null;
}
