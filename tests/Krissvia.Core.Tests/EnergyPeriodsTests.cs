using Krissvia.Core.History;

namespace Krissvia.Core.Tests;

/// <summary>La consommation d'un compteur barre par barre : heures d'un jour, jours d'un mois, mois d'une année.</summary>
public class EnergyPeriodsTests
{
    /// <summary>Paris en été (UTC+2), fixé : le test ne dépend pas du fuseau de la machine.</summary>
    private static readonly TimeZoneInfo Ete = TimeZoneInfo.CreateCustomTimeZone("essai", TimeSpan.FromHours(2), "essai", "essai");

    /// <summary>Le vrai fuseau de Paris, pour les changements d'heure (« Europe/Paris » partout depuis .NET 6).</summary>
    private static readonly TimeZoneInfo Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    private static readonly DateTimeOffset Plus_tard = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Une heure de l'index, à l'heure LOCALE donnée d'un jour.</summary>
    private static HistoryBucket H(DateOnly jour, int heureLocale, double dernier, TimeZoneInfo? zone = null) =>
        new(EnergyDays.Midnight(jour, zone ?? Ete).AddHours(heureLocale), dernier, dernier, dernier, dernier, 1);

    [Fact]
    public void Un_jour_a_24_barres_horaires_et_la_premiere_se_compare_a_la_veille()
    {
        var jour = new DateOnly(2026, 10, 15);
        var index = new[] { H(jour.AddDays(-1), 23, 100), H(jour, 0, 100.4), H(jour, 1, 101), H(jour, 6, 103.5) };

        var barres = EnergyPeriods.Aggregate(index, EnergyPeriod.Day, jour, Ete, Plus_tard);

        Assert.Equal(24, barres.Count);
        Assert.Equal(EnergyDays.Midnight(jour, Ete), barres[0].Start);
        Assert.Equal(TimeSpan.FromHours(2), barres[0].Start.Offset);   // heure locale, pour les libellés du widget
        Assert.Equal(0.4, barres[0].Kwh!.Value, 6);
        Assert.Equal(0.6, barres[1].Kwh!.Value, 6);
        Assert.Null(barres[2].Kwh);                                   // aucune heure consolidée : pas « 0 »
        Assert.Equal(2.5, barres[6].Kwh!.Value, 6);
    }

    [Fact]
    public void Un_mois_a_une_barre_par_jour_et_une_annee_une_par_mois()
    {
        var index = new[]
        {
            H(new DateOnly(2026, 9, 30), 23, 1000),
            H(new DateOnly(2026, 10, 1), 10, 1006),
            H(new DateOnly(2026, 10, 1), 20, 1010),
            H(new DateOnly(2026, 10, 31), 12, 1022),
            H(new DateOnly(2026, 11, 2), 12, 1030),
        };

        var mois = EnergyPeriods.Aggregate(index, EnergyPeriod.Month, new DateOnly(2026, 10, 17), Ete, Plus_tard);
        Assert.Equal(31, mois.Count);
        Assert.Equal(EnergyDays.Midnight(new DateOnly(2026, 10, 1), Ete), mois[0].Start);
        Assert.Equal(10, mois[0].Kwh!.Value, 6);
        Assert.Equal(12, mois[30].Kwh!.Value, 6);
        Assert.Null(mois[15].Kwh);

        var annee = EnergyPeriods.Aggregate(index, EnergyPeriod.Year, new DateOnly(2026, 5, 3), Ete, Plus_tard);
        Assert.Equal(12, annee.Count);
        Assert.Equal(EnergyDays.Midnight(new DateOnly(2026, 1, 1), Ete), annee[0].Start);
        Assert.Equal(22, annee[9].Kwh!.Value, 6);   // octobre
        Assert.Equal(8, annee[10].Kwh!.Value, 6);   // novembre : depuis le dernier relevé d'octobre
        Assert.Null(annee[0].Kwh);
    }

    [Fact]
    public void Une_remise_a_zero_ne_gonfle_pas_la_barre()
    {
        var jour = new DateOnly(2026, 10, 15);
        var index = new[] { H(jour, 8, 5000), H(jour, 9, 2), H(jour, 10, 3) };

        var barres = EnergyPeriods.Aggregate(index, EnergyPeriod.Day, jour, Ete, Plus_tard);

        Assert.Equal(0, barres[8].Kwh);     // première heure connue, sans montée propre
        Assert.Equal(2, barres[9].Kwh);     // reparti de 0
        Assert.Equal(1, barres[10].Kwh);
    }

    [Fact]
    public void Les_barres_a_venir_sont_vides()
    {
        var jour = new DateOnly(2026, 10, 15);
        var index = new[] { H(jour, 0, 10), H(jour, 1, 11), H(jour, 2, 12) };
        var maintenant = EnergyDays.Midnight(jour, Ete).AddHours(2).AddMinutes(30);

        var barres = EnergyPeriods.Aggregate(index, EnergyPeriod.Day, jour, Ete, maintenant);

        Assert.Equal(1, barres[2].Kwh);     // l'heure en cours compte déjà
        Assert.All(barres.Skip(3), b => Assert.Null(b.Kwh));
    }

    [Fact]
    public void Un_jour_de_changement_d_heure_a_25_barres_d_une_heure_reelle()
    {
        // 25/10/2026 : à 3 h, il est 2 h. Les deux « 2 h » sont deux barres, la deuxième à +01:00.
        var jour = new DateOnly(2026, 10, 25);
        var minuit = EnergyDays.Midnight(jour, Paris);
        var index = Enumerable.Range(0, 25).Select(i => new HistoryBucket(minuit.AddHours(i), i, i, i, i, 1)).ToList();

        var barres = EnergyPeriods.Aggregate(index, EnergyPeriod.Day, jour, Paris, Plus_tard);

        Assert.Equal(25, barres.Count);
        Assert.Equal(2, barres[2].Start.Hour);
        Assert.Equal(2, barres[3].Start.Hour);
        Assert.Equal(TimeSpan.FromHours(1), barres[3].Start.Offset);
        Assert.All(barres.Skip(1), b => Assert.Equal(1, b.Kwh));
    }

    [Theory]
    [InlineData(EnergyPeriod.Day, "2026-12-01", "2026-12-01", "2026-12-02")]
    [InlineData(EnergyPeriod.Month, "2026-12-09", "2026-12-01", "2027-01-01")]
    [InlineData(EnergyPeriod.Year, "2026-12-09", "2026-01-01", "2027-01-01")]
    public void Les_bornes_d_une_periode_sont_ses_minuits_locaux(EnergyPeriod periode, string date, string debut, string fin)
    {
        var (de, a) = EnergyPeriods.Bounds(periode, DateOnly.Parse(date), Ete);

        Assert.Equal(EnergyDays.Midnight(DateOnly.Parse(debut), Ete), de);
        Assert.Equal(EnergyDays.Midnight(DateOnly.Parse(fin), Ete), a);
        Assert.Equal(EnergyDays.Midnight(DateOnly.Parse(debut).AddDays(-1), Ete), EnergyPeriods.ReadFrom(periode, DateOnly.Parse(date), Ete));
    }
}
