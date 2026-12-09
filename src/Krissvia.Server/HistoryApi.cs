using System.Globalization;
using Krissvia.Contracts;
using Krissvia.Core.History;
using Krissvia.Core.Registry;

namespace Krissvia.Server;

/// <summary>
/// <c>GET /api/entities/{id}/history?from=…&amp;to=…&amp;field=…</c> : la courbe d'une entité (WIDGETS.md §5, <c>kv.history</c>) ;
/// <c>GET /api/entities/{id}/energy?period=…&amp;date=…</c> : la consommation d'un index d'énergie, barre par barre (<c>kv.energy</c>).
/// </summary>
/// <remarks>
/// Jusqu'à <see cref="MaxBrut"/>, les points bruts (au plus un par minute) ; au-delà, les heures consolidées (moyenne
/// pondérée par le temps, min, max) — une semaine en points bruts, c'est 10 000 points pour un écran de 400 pixels.
/// Le premier point brut peut précéder <c>from</c> : c'est la valeur en vigueur au début de la fenêtre.
/// </remarks>
internal static class HistoryApi
{
    public static readonly TimeSpan MaxBrut = TimeSpan.FromDays(3);
    public static readonly TimeSpan MaxFenetre = TimeSpan.FromDays(400);

    public static void MapHistoryApi(this RouteGroupBuilder api)
    {
        api.MapGet("/entities/{id}/history", async (string id, DateTimeOffset? from, DateTimeOffset? to, string? field, string? resolution,
            IEntityRegistry registre, IHistoryRepository historique, TimeProvider horloge, CancellationToken ct) =>
        {
            if (await registre.GetAsync(id, ct) is null)
                return Results.Json(new { error = $"entité « {id} » inconnue" }, statusCode: StatusCodes.Status404NotFound);

            var fin = to ?? horloge.GetUtcNow();
            var debut = from ?? fin.AddDays(-1);
            if (debut >= fin) return Erreur("from doit précéder to");
            if (fin - debut > MaxFenetre) return Erreur($"fenêtre de {MaxFenetre.TotalDays:0} jours au plus");

            var series = await historique.SeriesAsync(id, ct);
            var serie = HistoryValues.Serie(id, field is { Length: > 0 } f ? f : null);
            if (!series.Contains(serie))
            {
                // Un thermostat n'a pas de série « nue » : dire lesquelles il a plutôt que rendre une courbe vide.
                var champs = series.Where(s => s != id).Select(s => s[(id.Length + 1)..]).ToList();
                if (field is null && champs.Count > 0) return Erreur($"préciser field : {string.Join(", ", champs)}");
                if (field is not null) return Erreur(champs.Count > 0 ? $"champ inconnu ; disponibles : {string.Join(", ", champs)}" : "pas de champ pour cette entité");
            }

            var horaire = resolution switch
            {
                "hour" => true,
                "raw" => false,
                _ => fin - debut > MaxBrut,
            };
            if (!horaire && fin - debut > MaxBrut) return Erreur($"résolution brute : {MaxBrut.TotalDays:0} jours au plus");

            object points = horaire
                ? (await historique.ReadHourlyAsync(serie, debut, fin, ct))
                    .Select(b => new { t = b.Hour, v = b.Average, min = b.Min, max = b.Max, last = b.Last, coverage = b.Coverage })
                : (await historique.ReadAsync(serie, debut, fin, ct)).Select(p => new { t = p.At, v = p.Value });
            return Results.Json(new
            {
                entity_id = id,
                field,
                resolution = horaire ? "hour" : "raw",
                from = debut,
                to = fin,
                points,
            });
        });
    }

    /// <summary>
    /// La consommation d'un index d'énergie (capteur <c>energy</c>, kWh) sur un jour (par heure), un mois (par jour) ou
    /// une année (par mois), et son coût au prix du kWh de l'écran Électricité (<see cref="EnergyPeriods"/>).
    /// </summary>
    public static void MapEnergyPeriodApi(this RouteGroupBuilder api)
    {
        api.MapGet("/entities/{id}/energy", async (string id, string? period, string? date, IEntityRegistry registre,
            IHistoryRepository historique, ElectricityPrice prix, TimeProvider horloge, CancellationToken ct) =>
        {
            var entite = await registre.GetAsync(id, ct);
            if (entite is null)
                return Results.Json(new { error = $"entité « {id} » inconnue" }, statusCode: StatusCodes.Status404NotFound);
            if (entite.Kind != EntityKind.Sensor || entite.DeviceClass != DeviceClasses.Energy)
                return Erreur("pas un index d'énergie (capteur de classe energy)");

            EnergyPeriod? periode = (period ?? "day") switch
            {
                "day" => EnergyPeriod.Day,
                "month" => EnergyPeriod.Month,
                "year" => EnergyPeriod.Year,
                _ => null,
            };
            if (periode is not { } p) return Erreur("period : day, month ou year");

            var zone = horloge.LocalTimeZone;
            var maintenant = horloge.GetUtcNow();
            DateOnly jour;
            if (date is null) jour = EnergyDays.Jour(maintenant, zone);
            else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out jour))
                return Erreur("date au format AAAA-MM-JJ");

            var (debut, fin) = EnergyPeriods.Bounds(p, jour, zone);
            var heures = await historique.ReadHourlyAsync(id, EnergyPeriods.ReadFrom(p, jour, zone), fin < maintenant ? fin : maintenant, ct);
            var barres = EnergyPeriods.Aggregate(heures, p, jour, zone, maintenant);
            var kwh = await prix.GetAsync(ct);
            var mesurees = barres.Where(b => b.Kwh is not null).ToList();
            double? total = mesurees.Count > 0 ? mesurees.Sum(b => b.Kwh!.Value) : null;
            return Results.Json(new
            {
                entity_id = id,
                period = period ?? "day",
                date = EnergyPeriods.FirstDay(p, jour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                from = debut,
                to = fin,
                current = debut <= maintenant && maintenant < fin,
                price_per_kwh = kwh,
                total_kwh = Arrondi(total),
                total_cost = Arrondi(total * kwh),
                buckets = barres.Select(b => new { start = b.Start, kwh = Arrondi(b.Kwh), cost = Arrondi(b.Kwh * kwh) }),
            });
        });
    }

    private static double? Arrondi(double? v) => v is { } x ? Math.Round(x, 4) : null;

    private static IResult Erreur(string message) => Results.Json(new { error = message }, statusCode: StatusCodes.Status400BadRequest);
}
