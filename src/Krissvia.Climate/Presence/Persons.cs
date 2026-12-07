using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Krissvia.Contracts;
using Krissvia.Core.Configuration;
using Krissvia.Core.Registry;
using Krissvia.Core.States;

namespace Krissvia.Climate.Presence;

/// <summary>L'avatar d'une personne dans le bandeau.</summary>
public enum PersonAvatar
{
    Man = 0,
    Woman = 1,
}

/// <summary>
/// Une personne du foyer, suivie par ses appareils (capteurs <c>binary_sensor</c> de classe <c>presence</c> : son
/// smartphone vu par la Livebox, plus tard une montre). Présente dès qu'UN de ses appareils l'est.
/// </summary>
public sealed record Person
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public PersonAvatar Avatar { get; init; }
    public IReadOnlyList<string> DeviceEntityIds { get; init; } = [];
}

/// <summary>Où en est une personne.</summary>
public enum PersonPresence
{
    Present,
    Away,

    /// <summary>
    /// Aucun appareil présent, mais au moins un sans valeur (Livebox injoignable, plugin arrêté) ou aucun appareil :
    /// on ne prétend pas savoir qu'elle est partie, comme pour la présence du foyer.
    /// </summary>
    Unknown,
}

/// <param name="Since">Depuis quand : l'arrivée du premier appareil présent, ou le départ du dernier parti.</param>
public sealed record PersonState(string Id, string Name, PersonAvatar Avatar, PersonPresence Presence, DateTimeOffset? Since)
{
    /// <summary>Le calcul, pur : la personne, l'état de ses appareils.</summary>
    public static PersonState Compute(Person p, IEntityStateReader states)
    {
        var etats = p.DeviceEntityIds.Select(id => states.Get(id) is { Available: true } s && s.TryGetBool(out var la) ? (la, s.ChangedSince) : ((bool, DateTimeOffset)?)null).ToList();
        var presents = etats.Where(e => e is (true, _)).Select(e => e!.Value.Item2).ToList();
        if (presents.Count > 0) return new(p.Id, p.Name, p.Avatar, PersonPresence.Present, presents.Min());
        if (etats.Count == 0 || etats.Any(e => e is null)) return new(p.Id, p.Name, p.Avatar, PersonPresence.Unknown, null);
        return new(p.Id, p.Name, p.Avatar, PersonPresence.Away, etats.Max(e => e!.Value.Item2));
    }
}

/// <summary>Configuration refusée, avec la raison à montrer telle quelle.</summary>
public sealed class PersonValidationException(string message) : Exception(message);

/// <summary>
/// Les personnes du foyer (collection <c>personnes</c>) et leur présence, recalculée par la boucle de présence toutes
/// les 10 s. Le bandeau les montre, grisées quand elles sont absentes.
/// </summary>
public sealed partial class PersonService(IConfigurationStore store, IEntityRegistry registry, IEntityStateReader states)
{
    public const string Collection = "personnes";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    private readonly SemaphoreSlim _verrou = new(1, 1);
    private SortedDictionary<string, Person> _personnes = new(StringComparer.Ordinal);
    private bool _charge;

    /// <summary>Présence de chaque personne, dans l'ordre de la liste.</summary>
    public IReadOnlyList<PersonState> States { get; private set; } = [];

    /// <summary>Une personne a été ajoutée, modifiée, supprimée, ou sa présence a changé. Levé hors verrou.</summary>
    public event Action? Changed;

    public IReadOnlyList<Person> List() => [.. _personnes.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _verrou.WaitAsync(ct);
        try
        {
            if (_charge) return;
            foreach (var document in await store.ListAsync(Collection, ct))
            {
                try
                {
                    if (JsonSerializer.Deserialize<Person>(document.Json, Json) is { } p) _personnes[p.Id] = p;
                }
                catch (JsonException)
                {
                    // Illisible : écartée, les autres restent affichées.
                }
            }

            _charge = true;
            States = Calculer();
        }
        finally
        {
            _verrou.Release();
        }
    }

    /// <summary>Crée (identifiant vide) ou remplace une personne. Lève <see cref="PersonValidationException"/>.</summary>
    public async Task<Person> SaveAsync(Person personne, CancellationToken ct = default)
    {
        var nom = personne.Name?.Trim() ?? "";
        if (nom.Length is 0 or > 40) throw new PersonValidationException("nom : de 1 à 40 caractères.");
        if (!Enum.IsDefined(personne.Avatar)) throw new PersonValidationException("avatar inconnu.");

        var appareils = personne.DeviceEntityIds.Distinct(StringComparer.Ordinal).ToList();
        foreach (var id in appareils)
        {
            var e = await registry.GetAsync(id, ct);
            if (e is null) throw new PersonValidationException($"appareil : l'entité « {id} » n'existe pas.");
            if (e is not { Kind: EntityKind.BinarySensor, DeviceClass: DeviceClasses.Presence })
                throw new PersonValidationException($"appareil : « {e.DisplayName} » n'est pas un capteur de présence.");
        }

        await LoadAsync(ct);
        Person enregistree;
        await _verrou.WaitAsync(ct);
        try
        {
            var id = string.IsNullOrEmpty(personne.Id) ? NouvelIdentifiant(nom) : personne.Id;
            if (!IdentifiantValide().IsMatch(id)) throw new PersonValidationException("identifiant invalide.");
            enregistree = personne with { Id = id, Name = nom, DeviceEntityIds = appareils };
            await store.SaveAsync(Collection, new ConfigurationDocument(id, JsonSerializer.Serialize(enregistree, Json)), ct);
            _personnes[id] = enregistree;
            States = Calculer();
        }
        finally
        {
            _verrou.Release();
        }

        Changed?.Invoke();
        return enregistree;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        await LoadAsync(ct);
        await _verrou.WaitAsync(ct);
        try
        {
            if (!_personnes.ContainsKey(id)) return false;
            await store.DeleteAsync(Collection, id, ct);
            _personnes.Remove(id);
            States = Calculer();
        }
        finally
        {
            _verrou.Release();
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Recalcule la présence de chacun (boucle de présence, toutes les 10 s). Prévient si elle a changé.</summary>
    public async Task UpdateAsync(CancellationToken ct = default)
    {
        await LoadAsync(ct);
        bool change;
        await _verrou.WaitAsync(ct);
        try
        {
            var nouveaux = Calculer();
            change = !nouveaux.SequenceEqual(States);
            States = nouveaux;
        }
        finally
        {
            _verrou.Release();
        }

        if (change) Changed?.Invoke();
    }

    private List<PersonState> Calculer() => [.. List().Select(p => PersonState.Compute(p, states))];

    /// <summary>« Christian » → « christian », « Marie-Hélène » → « marie-helene » ; suffixé s'il est déjà pris.</summary>
    private string NouvelIdentifiant(string nom)
    {
        var normalise = new string(nom.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        var base_ = normalise.Length == 0 ? "personne" : normalise[..Math.Min(normalise.Length, 40)];
        var id = base_;
        for (var n = 2; _personnes.ContainsKey(id); n++) id = $"{base_}-{n}";
        return id;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex IdentifiantValide();
}
