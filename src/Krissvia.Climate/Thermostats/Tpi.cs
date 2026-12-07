namespace Krissvia.Climate.Thermostats;

/// <summary>Résultat du calcul d'un cycle TPI : figé pour toute la durée du cycle.</summary>
public readonly record struct TpiCycle(double Power, int OnSeconds, double Integral);

/// <summary>
/// Calcul TPI de DomoMud, pur :
/// <c>puissance = Kp × (cible − intérieur) + Ki × (cible − extérieur) + Kint × intégrale</c>, bornée à [0 ; 1],
/// puis convertie en durée de chauffe dans le cycle avec les délais minimaux de marche et d'arrêt.
/// </summary>
public static class Tpi
{
    /// <summary>Dépassement de consigne (°C) au-delà duquel l'intégrale est dissipée, et pas seulement décomptée.</summary>
    public const double DepassementDissipe = 0.5;

    /// <param name="integrale">Intégrale avant ce cycle, en °C·h.</param>
    /// <param name="dureeEcoulee">Temps écoulé depuis le calcul précédent : l'erreur s'intègre au prorata.</param>
    public static TpiCycle ComputeCycle(
        TpiSettings p, double cible, double interieur, double? exterieur, double integrale, TimeSpan dureeEcoulee)
    {
        var erreur = cible - interieur;
        var anticipation = exterieur is { } text && p.Ki > 0 ? p.Ki * (cible - text) : 0;

        // Intégrale : erreur × durée, bornée. C'est elle qui annule l'écart que laissent le proportionnel et
        // l'anticipation quand Ki ne colle pas exactement aux déperditions de la pièce.
        if (p.Kint > 0)
        {
            var secondes = Math.Clamp(dureeEcoulee.TotalSeconds, 0, p.CycleSeconds);

            // Anti-emballement par intégration conditionnelle : on n'accumule pas une erreur qui pousserait plus loin
            // une puissance déjà saturée (pièce froide à 100 %, pièce chaude à 0 %). Sans cela, la montée en
            // température gonflait l'intégrale, qui prolongeait ensuite la chauffe au-delà de la consigne.
            var avant = p.Kp * erreur + anticipation + p.Kint * integrale;
            var sature = (avant >= 1 && erreur > 0) || (avant <= 0 && erreur < 0);
            if (!sature) integrale = Math.Clamp(integrale + erreur * secondes / 3600.0, -p.IntegralMax, p.IntegralMax);

            // Nettement au-dessus de la consigne, on dissipe en plus de moitié par cycle, au prorata du temps. Autour
            // de la consigne, l'erreur négative se soustrait normalement : l'intégrale y TIENT la puissance d'équilibre.
            // La diviser par deux à chaque dixième de degré au-dessus, comme avant, l'empêchait de jamais s'établir.
            if (erreur < -DepassementDissipe) integrale *= Math.Pow(0.5, secondes / p.CycleSeconds);
        }

        var puissance = Math.Clamp(p.Kp * erreur + anticipation + p.Kint * integrale, 0.0, 1.0);

        var marche = (int)(puissance * p.CycleSeconds);

        if (marche > 0 && marche < p.MinOnSeconds)
        {
            // Sous la consigne : on chauffe au moins le minimum, sinon on ne l'atteindrait jamais.
            // À la consigne ou au-dessus : un micro-cycle use le relais pour rien, on l'annule.
            if (interieur < cible)
            {
                marche = p.MinOnSeconds;
                puissance = (double)p.MinOnSeconds / p.CycleSeconds;
            }
            else
            {
                marche = 0;
                puissance = 0;
            }
        }
        else if (p.CycleSeconds - marche is > 0 and var arret && arret < p.MinOffSeconds)
        {
            // Un arrêt trop court ne laisse rien refroidir : cycle plein.
            marche = p.CycleSeconds;
            puissance = 1.0;
        }

        return new TpiCycle(puissance, marche, integrale);
    }
}
