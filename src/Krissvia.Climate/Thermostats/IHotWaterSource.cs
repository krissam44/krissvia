namespace Krissvia.Climate.Thermostats;

/// <summary>
/// La chaudière qui alimente les vannes, vue du moteur : dit si elle chauffe l'eau (docs/CHAUFFAGE-EAU.md § 1, tableau,
/// ligne « Apprentissage de la pente »). Une montée de la pièce chaudière arrêtée fausserait la pente apprise.
/// </summary>
public interface IHotWaterSource
{
    /// <summary>Vrai si la chaudière est commandée en demande, faux si elle est arrêtée ; null si Krissvia ne la commande pas.</summary>
    bool? IsHeatingWater { get; }
}
