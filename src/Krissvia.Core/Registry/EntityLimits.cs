using System.Text.Json;

namespace Krissvia.Core.Registry;

/// <summary>
/// Bornes et pas d'une valeur réglable (consigne d'une tête thermostatique, contrat 0.4), tels que le plugin les a
/// déclarés. Le registre les range dans l'extra de l'entité ; on les relit ici.
/// </summary>
public sealed record EntityLimits(double? Min, double? Max, double? Step)
{
    public const string MinKey = "min";
    public const string MaxKey = "max";
    public const string StepKey = "step";

    public static EntityLimits None { get; } = new(null, null, null);

    public static EntityLimits Of(RegisteredEntity entity)
    {
        if (entity.ExtraJson is not { Length: > 0 } json) return None;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var racine = doc.RootElement;
            if (racine.ValueKind != JsonValueKind.Object) return None;

            double? Lire(string cle) =>
                racine.TryGetProperty(cle, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;

            return new EntityLimits(Lire(MinKey), Lire(MaxKey), Lire(StepKey));
        }
        catch (JsonException)
        {
            return None;
        }
    }

    /// <summary>
    /// La valeur ramenée dans les bornes puis alignée sur le pas (compté depuis le minimum), au plus près. C'est ce
    /// qu'on envoie : le plugin refuse une valeur hors du pas, et la vérification compare la valeur publiée à celle-ci.
    /// </summary>
    public double Align(double value)
    {
        var v = value;
        if (Min is { } min && v < min) v = min;
        if (Max is { } max && v > max) v = max;
        if (Step is { } pas && pas > 0)
        {
            var origine = Min ?? 0;
            v = origine + Math.Round((v - origine) / pas, MidpointRounding.AwayFromZero) * pas;
            if (Max is { } haut && v > haut + 1e-9) v -= pas;
            v = Math.Round(v, 6);
        }

        return v;
    }
}
