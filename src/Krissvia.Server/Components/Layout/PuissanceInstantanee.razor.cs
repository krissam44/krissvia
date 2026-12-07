using System.Globalization;
using Krissvia.Core.Registry;
using Krissvia.Core.States;

namespace Krissvia.Server.Components.Layout;

/// <summary>
/// La puissance instantanée du bandeau : l'entité réglée dans <see cref="PuissanceBandeauService"/>, relue toutes les
/// 2 s (un Shelly EM publie toutes les 2 s ; un abonnement par onglet ouvert au bus d'événements ne vaudrait pas mieux).
/// </summary>
public partial class PuissanceInstantanee
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    [Inject] private PuissanceBandeauService Reglage { get; set; } = default!;
    [Inject] private IEntityStateReader Etats { get; set; } = default!;

    private RegisteredEntity? _entite;
    private string _valeur = "—";
    private Timer? _minuterie;

    private string Valeur => _valeur;

    private string Infobulle => _entite is null ? "" : $"{_entite.DisplayName} — voir l'écran Électricité";

    protected override async Task OnInitializedAsync()
    {
        _entite = await Reglage.EntiteAsync();
        _valeur = Lire();
        Reglage.Changed += SurReglage;
        _minuterie = new Timer(_ => Relire(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    private void SurReglage() => InvokeAsync(async () =>
    {
        _entite = await Reglage.EntiteAsync();
        _valeur = Lire();
        StateHasChanged();
    });

    private void Relire()
    {
        var nouvelle = Lire();
        if (nouvelle == _valeur) return;
        _valeur = nouvelle;
        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>« 3 945 W » ; « — » si l'entité ne dit rien d'utilisable (injoignable, pas de valeur).</summary>
    private string Lire() =>
        _entite is { } e && Etats.Get(e.EntityId) is { Available: true } s && s.TryGetNumber(out var v)
            ? $"{Math.Round(v).ToString("#,0", Fr)} {e.Unit ?? "W"}"
            : "—";

    public void Dispose()
    {
        Reglage.Changed -= SurReglage;
        _minuterie?.Dispose();
    }
}
