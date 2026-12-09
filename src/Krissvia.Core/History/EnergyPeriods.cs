namespace Krissvia.Core.History;

/// <summary>La période d'un histogramme de consommation : un jour (par heure), un mois (par jour), une année (par mois).</summary>
public enum EnergyPeriod
{
    Day,
    Month,
    Year,
}

/// <summary>Une barre de l'histogramme : son début (heure locale) et ce que le compteur a consommé ; null faute de mesure.</summary>
public sealed record EnergyBucket(DateTimeOffset Start, double? Kwh);

/// <summary>
/// La consommation d'un compteur sur une période, barre par barre (widget « Consommation électrique ») : les heures d'un
/// jour, les jours d'un mois ou les mois d'une année. Tirée des heures consolidées de l'index, comme les jours de
/// l'écran Électricité (<see cref="EnergyDays"/>) : même calcul des hausses, mêmes remises à zéro.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Les barres sont <b>locales</b> : le jour commence à minuit à Paris, le mois le 1ᵉʳ à minuit. Un jour de
/// changement d'heure a donc 23 ou 25 barres, chacune d'une heure réelle.</item>
/// <item>Une barre sans aucune heure mesurée vaut null, et une barre à venir aussi : un trou n'est pas « 0 kWh ».</item>
/// <item>Il faut lire l'index depuis la veille du début (<see cref="ReadFrom"/>) : la première heure de la période se
/// compare à la dernière d'avant.</item>
/// </list>
/// </remarks>
public static class EnergyPeriods
{
    /// <summary>Le premier jour de la période qui contient <paramref name="date"/> : le jour, le 1ᵉʳ du mois, le 1ᵉʳ janvier.</summary>
    public static DateOnly FirstDay(EnergyPeriod period, DateOnly date) => period switch
    {
        EnergyPeriod.Day => date,
        EnergyPeriod.Month => new DateOnly(date.Year, date.Month, 1),
        _ => new DateOnly(date.Year, 1, 1),
    };

    /// <summary>Le premier jour de la période suivante.</summary>
    public static DateOnly NextFirstDay(EnergyPeriod period, DateOnly date)
    {
        var premier = FirstDay(period, date);
        return period switch
        {
            EnergyPeriod.Day => premier.AddDays(1),
            EnergyPeriod.Month => premier.AddMonths(1),
            _ => premier.AddYears(1),
        };
    }

    /// <summary>Début et fin (exclue) de la période, en instants.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Bounds(EnergyPeriod period, DateOnly date, TimeZoneInfo zone) =>
        (EnergyDays.Midnight(FirstDay(period, date), zone), EnergyDays.Midnight(NextFirstDay(period, date), zone));

    /// <summary>D'où lire les heures de l'index : la veille du début, pour connaître sa valeur de départ.</summary>
    public static DateTimeOffset ReadFrom(EnergyPeriod period, DateOnly date, TimeZoneInfo zone) =>
        EnergyDays.Midnight(FirstDay(period, date).AddDays(-1), zone);

    /// <param name="index">Les heures de l'index, depuis <see cref="ReadFrom"/> jusqu'à la fin de la période.</param>
    /// <param name="now">Les barres qui commencent après ne sont pas encore mesurées : null.</param>
    public static IReadOnlyList<EnergyBucket> Aggregate(IReadOnlyList<HistoryBucket> index, EnergyPeriod period, DateOnly date,
        TimeZoneInfo zone, DateTimeOffset now)
    {
        var debuts = Starts(period, date, zone);
        var (debut, fin) = Bounds(period, date, zone);
        var sommes = new double?[debuts.Count];
        foreach (var (heure, hausse) in EnergyDays.Increases(index))
        {
            if (heure < debut || heure >= fin) continue;
            var i = Position(period, heure, debut, zone);
            if (i < 0 || i >= sommes.Length) continue;
            sommes[i] = (sommes[i] ?? 0) + hausse;
        }

        return [.. debuts.Select((d, i) => new EnergyBucket(d, d >= now ? null : sommes[i]))];
    }

    /// <summary>Le début de chaque barre, en heure locale (avec son décalage).</summary>
    private static List<DateTimeOffset> Starts(EnergyPeriod period, DateOnly date, TimeZoneInfo zone)
    {
        var premier = FirstDay(period, date);
        var (debut, fin) = Bounds(period, date, zone);
        return period switch
        {
            // Des heures réelles : 23 ou 25 un jour de changement d'heure.
            EnergyPeriod.Day => [.. Enumerable.Range(0, (int)Math.Round((fin - debut).TotalHours))
                .Select(h => TimeZoneInfo.ConvertTime(debut.AddHours(h), zone))],
            EnergyPeriod.Month => [.. Enumerable.Range(0, DateTime.DaysInMonth(premier.Year, premier.Month))
                .Select(j => EnergyDays.Midnight(premier.AddDays(j), zone))],
            _ => [.. Enumerable.Range(0, 12).Select(m => EnergyDays.Midnight(premier.AddMonths(m), zone))],
        };
    }

    private static int Position(EnergyPeriod period, DateTimeOffset heure, DateTimeOffset debut, TimeZoneInfo zone) => period switch
    {
        EnergyPeriod.Day => (int)Math.Floor((heure - debut).TotalHours),
        EnergyPeriod.Month => EnergyDays.Jour(heure, zone).Day - 1,
        _ => EnergyDays.Jour(heure, zone).Month - 1,
    };
}
