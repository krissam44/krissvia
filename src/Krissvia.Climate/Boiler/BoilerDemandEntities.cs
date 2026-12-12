using System.Text.Json;
using System.Text.Json.Nodes;
using Krissvia.Contracts;
using Krissvia.Core.Commands;
using Krissvia.Core.Registry;
using Krissvia.Core.States;

namespace Krissvia.Climate.Boiler;

/// <summary>
/// Publie la demande de chauffe comme une entité du cœur (intégration <c>coeur.chaudiere</c>, classe
/// <c>boiler_demand</c>), historisée par son champ <c>demand</c>. Rien n'est déclaré tant qu'elle n'a jamais été
/// activée : sur le Pi, aucune entité n'apparaît.
/// </summary>
public sealed class BoilerDemandEntities(BoilerDemandService service, IEntityRegistry registry, IEntityStateWriter writer)
{
    public const string IntegrationId = CoreIntegrations.Boiler;
    public const string UniqueId = "demande";

    private readonly SemaphoreSlim _verrou = new(1, 1);
    private string? _entite;
    private string? _publie;

    public async Task PublishAsync(CancellationToken ct = default)
    {
        if (service.LastTickAt is null) return;   // désactivée, ou rien de calculé : « jamais reçu » vaut mieux qu'un état inventé

        await _verrou.WaitAsync(ct);
        try
        {
            if (_entite is null)
            {
                await registry.RegisterAsync(IntegrationId,
                [
                    new DeviceDescriptor
                    {
                        UniqueId = UniqueId, Name = "Chaudière",
                        Entities = [new EntityDescriptor { UniqueId = UniqueId, Kind = EntityKind.Sensor, Name = "Demande de chauffe", DeviceClass = DeviceClasses.BoilerDemand }],
                    },
                ], ct);
                _entite = (await registry.FindByUniqueIdAsync(IntegrationId, UniqueId, ct))?.EntityId;
                if (_entite is null) return;
            }

            var etat = Etat(service.Settings, service.State, service.Rooms, service.LastOrder);
            var json = etat.GetRawText();
            if (json == _publie) return;

            writer.Update(_entite, etat);
            _publie = json;
        }
        finally
        {
            _verrou.Release();
        }
    }

    /// <summary>L'état publié (pur, testé), docs/CHAUFFAGE-EAU.md § 4.4.</summary>
    public static JsonElement Etat(BoilerDemandSettings reglages, BoilerDemandState etat, IReadOnlyList<RoomDemand> pieces, BoilerOrder? ordre = null) =>
        JsonSerializer.SerializeToElement(new JsonObject
        {
            ["demand"] = etat.Demand,
            ["since"] = etat.ChangedAt,
            ["reason"] = etat.Reason,
            ["reason_label"] = BoilerDemand.Label(etat.Reason),
            ["pending_since"] = etat.PendingSince,
            ["weight"] = Math.Round(pieces.Where(p => p.Demanding).Sum(p => p.Weight), 2),
            ["threshold"] = reglages.Threshold,
            ["rooms"] = new JsonArray([.. pieces.Select(p => (JsonNode)new JsonObject
            {
                ["id"] = p.Id,
                ["name"] = p.Name,
                ["weight"] = p.Weight,
                ["demanding"] = p.Demanding,
                ["reason"] = p.Reason,
                ["reason_label"] = BoilerDemand.Label(p.Reason),
            })]),
            ["output"] = reglages.DrivenRelay is null ? "none" : "relay",
            ["relay"] = reglages.DrivenRelay,
            ["relay_inverted"] = reglages.DrivenRelay is null ? null : reglages.RelayInverted,
            ["last_order"] = ordre is null ? null : new JsonObject
            {
                ["entity_id"] = ordre.EntityId,
                ["demand"] = ordre.Demand,
                ["relay_on"] = ordre.RelayOn,
                ["at"] = ordre.At,
                ["accepted"] = ordre.Accepted,
                ["origin"] = ordre.Origin,
            },
        });
}
