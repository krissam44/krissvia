using System.Globalization;
using Krissvia.Climate.Presence;

namespace Krissvia.Server.Components.Layout;

/// <summary>
/// Les personnes du bandeau, suivies par les changements de présence que publie <see cref="PersonService"/> (recalcul
/// toutes les 10 s par la boucle de présence).
/// </summary>
public partial class PersonnesBandeau
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    [Inject] private PersonService Personnes { get; set; } = default!;
    [Inject] private TimeProvider Horloge { get; set; } = default!;

    private IReadOnlyList<PersonState> _etats = [];

    protected override async Task OnInitializedAsync()
    {
        await Personnes.LoadAsync();
        _etats = Personnes.States;
        Personnes.Changed += SurChangement;
    }

    private void SurChangement() => InvokeAsync(() =>
    {
        _etats = Personnes.States;
        StateHasChanged();
    });

    private static string Classe(PersonState p) => p.Presence switch
    {
        PersonPresence.Away => "absente",
        PersonPresence.Unknown => "inconnue",
        _ => "presente",
    };

    private string Infobulle(PersonState p) => p.Presence switch
    {
        PersonPresence.Present => $"{p.Name} : présent·e{Depuis(p.Since)}",
        PersonPresence.Away => $"{p.Name} : absent·e{Depuis(p.Since)}",
        _ => $"{p.Name} : présence inconnue (appareil injoignable ou aucun appareil associé)",
    };

    /// <summary>« depuis 14:05 » aujourd'hui, « depuis le 06/12 à 18:30 » avant.</summary>
    private string Depuis(DateTimeOffset? depuis)
    {
        if (depuis is not { } d) return "";
        var local = TimeZoneInfo.ConvertTime(d, Horloge.LocalTimeZone);
        var aujourdhui = TimeZoneInfo.ConvertTime(Horloge.GetUtcNow(), Horloge.LocalTimeZone).Date;
        return local.Date == aujourdhui
            ? $" depuis {local.ToString("HH:mm", Fr)}"
            : $" depuis le {local.ToString("dd/MM", Fr)} à {local.ToString("HH:mm", Fr)}";
    }

    public void Dispose() => Personnes.Changed -= SurChangement;
}
