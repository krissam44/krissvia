using System.Text.Json;
using Krissvia.Core.Configuration;
using Krissvia.Core.History;
using Krissvia.Core.Registry;
using Krissvia.Server.Components.Historique;

namespace Krissvia.Server.Components.Layout;

/// <summary>Ce que montre le bandeau : automatique (le premier compteur), une entité choisie, ou rien.</summary>
public sealed record ChoixPuissanceBandeau(bool Automatique, string? EntityId)
{
    public static readonly ChoixPuissanceBandeau Auto = new(true, null);
}

/// <summary>
/// La puissance instantanée du bandeau : quelle entité afficher (document <c>bandeau</c> de la collection
/// <c>electricite</c>, réglé depuis l'écran Électricité). Sans réglage, la puissance du premier compteur de cet écran
/// qui en publie une : le compteur général dans une installation ordinaire.
/// </summary>
public sealed class PuissanceBandeauService(IConfigurationStore store, IEntityRegistry registry)
{
    private const string DocumentId = "bandeau";

    private sealed record Document(string? EntityId);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private ChoixPuissanceBandeau? _choix;

    /// <summary>Le réglage a changé : les bandeaux ouverts se mettent à jour.</summary>
    public event Action? Changed;

    public async Task<ChoixPuissanceBandeau> ChoixAsync(CancellationToken ct = default)
    {
        if (_choix is { } c) return c;
        var document = (await store.ListAsync(ElectricityPrice.Collection, ct)).FirstOrDefault(d => d.Id == DocumentId);
        _choix = document is not null && JsonSerializer.Deserialize<Document>(document.Json, Json) is { } d
            ? new ChoixPuissanceBandeau(false, d.EntityId)
            : ChoixPuissanceBandeau.Auto;
        return _choix;
    }

    /// <summary>L'entité à afficher, réglage appliqué ; null : rien à afficher.</summary>
    public async Task<RegisteredEntity?> EntiteAsync(CancellationToken ct = default)
    {
        var choix = await ChoixAsync(ct);
        if (!choix.Automatique)
            return choix.EntityId is { } id && await registry.GetAsync(id, ct) is { Missing: false } e ? e : null;

        return Compteur.Trouver(await registry.ListAsync(ct), await registry.ListDevicesAsync(ct))
            .Select(c => c.Puissance).FirstOrDefault(p => p is not null);
    }

    public async Task DefinirAsync(ChoixPuissanceBandeau choix, CancellationToken ct = default)
    {
        if (choix.Automatique) await store.DeleteAsync(ElectricityPrice.Collection, DocumentId, ct);
        else await store.SaveAsync(ElectricityPrice.Collection,
            new ConfigurationDocument(DocumentId, JsonSerializer.Serialize(new Document(choix.EntityId), Json)), ct);
        _choix = choix;
        Changed?.Invoke();
    }
}
