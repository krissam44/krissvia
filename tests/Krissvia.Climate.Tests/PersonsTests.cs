using Krissvia.Climate.Presence;
using Krissvia.Contracts;
using Krissvia.Core.Configuration;
using Krissvia.Core.Registry;
using Krissvia.Core.Tests;

namespace Krissvia.Climate.Tests;

/// <summary>Les personnes du bandeau : présentes dès qu'un de leurs appareils l'est, jamais « parties » sans le savoir.</summary>
public class PersonsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 18, 0, 0, TimeSpan.Zero);

    private sealed class Magasin : IConfigurationStore
    {
        public Dictionary<(string, string), string> Documents { get; } = [];

        public Task<IReadOnlyList<ConfigurationDocument>> ListAsync(string collection, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ConfigurationDocument>>(Documents
                .Where(kv => kv.Key.Item1 == collection)
                .Select(kv => new ConfigurationDocument(kv.Key.Item2, kv.Value)).ToList());

        public Task SaveAsync(string collection, ConfigurationDocument document, CancellationToken ct = default)
        {
            Documents[(collection, document.Id)] = document.Json;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string collection, string id, CancellationToken ct = default) =>
            Task.FromResult(Documents.Remove((collection, id)));
    }

    private sealed class Banc
    {
        public Magasin Magasin { get; } = new();
        public FakeStateReader Etats { get; } = new();
        public EntityRegistry Registre { get; } = new(new InMemoryEntityRepository());
        public PersonService Service { get; }

        public Banc()
        {
            Service = new PersonService(Magasin, Registre, Etats);
            Registre.RegisterAsync("livebox",
            [
                Appareil("telephone"), Appareil("montre"),
                new DeviceDescriptor
                {
                    UniqueId = "couloir", Name = "Couloir",
                    Entities = [new EntityDescriptor { UniqueId = "couloir", Kind = EntityKind.BinarySensor, DeviceClass = DeviceClasses.Occupancy }],
                },
            ]).GetAwaiter().GetResult();
        }

        private static DeviceDescriptor Appareil(string id) => new()
        {
            UniqueId = id, Name = id,
            Entities = [new EntityDescriptor { UniqueId = id, Kind = EntityKind.BinarySensor, Name = "Présence", DeviceClass = DeviceClasses.Presence }],
        };

        public string Id(string unique) => Registre.Loaded.Single(e => e.UniqueId == unique).EntityId;

        public void Mettre(string unique, bool present, DateTimeOffset a, bool disponible = true) => Etats.Set(Id(unique), present, a, disponible);

        public Person Christian(params string[] appareils) =>
            new() { Id = "christian", Name = "Christian", DeviceEntityIds = [.. appareils.Select(Id)] };
    }

    // ── Calcul ───────────────────────────────────────────────────────────────

    [Fact]
    public void Un_appareil_present_suffit_depuis_l_arrivee_du_premier()
    {
        var b = new Banc();
        b.Mettre("telephone", true, T0.AddHours(-2));
        b.Mettre("montre", false, T0.AddHours(-5));

        var e = PersonState.Compute(b.Christian("telephone", "montre"), b.Etats);

        Assert.Equal(PersonPresence.Present, e.Presence);
        Assert.Equal(T0.AddHours(-2), e.Since);
    }

    [Fact]
    public void Absente_quand_tous_ses_appareils_sont_partis_depuis_le_depart_du_dernier()
    {
        var b = new Banc();
        b.Mettre("telephone", false, T0.AddHours(-1));
        b.Mettre("montre", false, T0.AddHours(-3));

        var e = PersonState.Compute(b.Christian("telephone", "montre"), b.Etats);

        Assert.Equal(PersonPresence.Away, e.Presence);
        Assert.Equal(T0.AddHours(-1), e.Since);
    }

    [Fact]
    public void Un_appareil_injoignable_ne_la_fait_pas_partir()
    {
        // Livebox injoignable : la dernière valeur dit « absent », mais elle n'est plus exploitable.
        var b = new Banc();
        b.Mettre("telephone", false, T0, disponible: false);

        Assert.Equal(PersonPresence.Unknown, PersonState.Compute(b.Christian("telephone"), b.Etats).Presence);
    }

    [Fact]
    public void Sans_appareil_ni_valeur_la_presence_est_inconnue()
    {
        var b = new Banc();

        Assert.Equal(PersonPresence.Unknown, PersonState.Compute(b.Christian(), b.Etats).Presence);
        Assert.Equal(PersonPresence.Unknown, PersonState.Compute(b.Christian("telephone"), b.Etats).Presence);
    }

    // ── Service ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Une_personne_enregistree_survit_au_redemarrage_avec_un_identifiant_tire_du_nom()
    {
        var b = new Banc();
        var p = await b.Service.SaveAsync(new Person { Id = "", Name = " Marie-Hélène ", Avatar = PersonAvatar.Woman, DeviceEntityIds = [b.Id("telephone")] });

        Assert.Equal("marie-helene", p.Id);
        Assert.Equal("Marie-Hélène", p.Name);

        var relu = new PersonService(b.Magasin, b.Registre, b.Etats);
        await relu.LoadAsync();
        var lu = relu.List().Single();
        Assert.Equal((p.Id, p.Name, p.Avatar), (lu.Id, lu.Name, lu.Avatar));
        Assert.Equal(p.DeviceEntityIds, lu.DeviceEntityIds);
    }

    [Fact]
    public async Task Deux_homonymes_ont_deux_identifiants()
    {
        var b = new Banc();
        await b.Service.SaveAsync(new Person { Id = "", Name = "Alex" });
        var second = await b.Service.SaveAsync(new Person { Id = "", Name = "Alex" });

        Assert.Equal("alex-2", second.Id);
        Assert.Equal(2, b.Service.List().Count);
    }

    [Fact]
    public async Task Seul_un_capteur_de_presence_peut_suivre_une_personne()
    {
        var b = new Banc();

        var ex = await Assert.ThrowsAsync<PersonValidationException>(() =>
            b.Service.SaveAsync(new Person { Id = "", Name = "Christian", DeviceEntityIds = [b.Id("couloir")] }));
        Assert.Contains("capteur de présence", ex.Message);
        await Assert.ThrowsAsync<PersonValidationException>(() =>
            b.Service.SaveAsync(new Person { Id = "", Name = "Christian", DeviceEntityIds = ["binary_sensor.inconnu"] }));
        await Assert.ThrowsAsync<PersonValidationException>(() => b.Service.SaveAsync(new Person { Id = "", Name = "  " }));
    }

    [Fact]
    public async Task Un_depart_previent_le_bandeau_une_seule_fois()
    {
        var b = new Banc();
        b.Mettre("telephone", true, T0);
        await b.Service.SaveAsync(b.Christian("telephone"));
        var changements = 0;
        b.Service.Changed += () => changements++;

        await b.Service.UpdateAsync();
        Assert.Equal(0, changements);   // rien n'a bougé

        b.Mettre("telephone", false, T0.AddMinutes(30));
        await b.Service.UpdateAsync();
        await b.Service.UpdateAsync();

        Assert.Equal(1, changements);
        Assert.Equal(PersonPresence.Away, b.Service.States.Single().Presence);
    }

    [Fact]
    public async Task Supprimer_une_personne_la_retire_du_bandeau()
    {
        var b = new Banc();
        await b.Service.SaveAsync(b.Christian("telephone"));

        Assert.True(await b.Service.DeleteAsync("christian"));

        Assert.Empty(b.Service.States);
        Assert.Empty(b.Magasin.Documents);
        Assert.False(await b.Service.DeleteAsync("christian"));
    }
}
