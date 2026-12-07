using Krissvia.Climate.Presence;
using Krissvia.Contracts;
using Krissvia.Core.Registry;

namespace Krissvia.Server.Components.Pages;

/// <summary>Ajout ou modification d'une personne : son nom, son avatar, ses appareils (capteurs de présence).</summary>
public partial class PersonneDialog
{
    [CascadingParameter] private IMudDialogInstance Dialogue { get; set; } = default!;
    [Inject] private PersonService Personnes { get; set; } = default!;
    [Inject] private IEntityRegistry Registre { get; set; } = default!;

    /// <summary>La personne à modifier ; null pour en ajouter une.</summary>
    [Parameter] public Person? Personne { get; set; }

    private string _nom = "";
    private PersonAvatar _avatar;
    private IReadOnlyCollection<string> _appareils = [];
    private List<RegisteredEntity> _capteurs = [];
    private bool _occupe;
    private string? _erreur;

    protected override async Task OnInitializedAsync()
    {
        _capteurs = [.. (await Registre.ListAsync())
            .Where(e => e is { Kind: EntityKind.BinarySensor, DeviceClass: DeviceClasses.Presence, Missing: false })
            .OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)];

        if (Personne is { } p)
        {
            _nom = p.Name;
            _avatar = p.Avatar;
            _appareils = p.DeviceEntityIds;
        }
    }

    private static string Libelle(PersonAvatar a) => a == PersonAvatar.Woman ? "Femme" : "Homme";

    /// <summary>« Xiaomi-14T-Pro Présence » → « Xiaomi-14T-Pro ».</summary>
    private string NomAppareil(string entityId)
    {
        var nom = _capteurs.FirstOrDefault(e => e.EntityId == entityId)?.DisplayName ?? entityId;
        return nom.EndsWith(" Présence", StringComparison.OrdinalIgnoreCase) ? nom[..^" Présence".Length] : nom;
    }

    private async Task EnregistrerAsync()
    {
        _occupe = true;
        _erreur = null;
        try
        {
            var enregistree = await Personnes.SaveAsync(new Person
            {
                Id = Personne?.Id ?? "", Name = _nom, Avatar = _avatar, DeviceEntityIds = [.. _appareils],
            });
            Dialogue.Close(DialogResult.Ok(enregistree));
        }
        catch (PersonValidationException ex)
        {
            _erreur = ex.Message;
        }
        finally
        {
            _occupe = false;
        }
    }
}
