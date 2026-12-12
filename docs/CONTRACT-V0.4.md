# Contrat plugin ↔ cœur — v0.4 : tête thermostatique et valeur réglable

> 12/12/2026. Complète la v0.3 (`CONTRACT-V0.3.md`). Rien n'est figé tant que la version commence par `0.`. Raison :
> piloter des radiateurs à eau par des têtes thermostatiques Zigbee (conception : `CHAUFFAGE-EAU.md`). Jusqu'ici, le
> contrat ne connaissait que des interrupteurs tout-ou-rien, des lumières et des volets ; rien pour envoyer une consigne
> ou régler une valeur.

## 1. Ajouts, et seulement des ajouts

Aucun message nouveau : la 0.4 ajoute deux types d'entité, trois commandes, trois bornes facultatives du descripteur
et trois classes. Un cœur 0.4 accepte les plugins 0.2, 0.3 et 0.4 ; le `welcome` renvoie la version du plugin. Un
plugin qui ne publie aucune de ces entités ne voit aucune différence. Le SDK C# parle 0.4 ; le SDK Python reste en 0.3,
ce qui lui suffit tant qu'il ne publie pas de vanne.

## 2. Tête thermostatique : `heating_valve`

Une tête de radiateur **pilotée par consigne** : elle régule elle-même, Krissvia lui dit quelle température viser.
Distincte de `climate`, qui reste le thermostat publié par le cœur (module Climate) : une vanne est ce qu'un thermostat
pilote, pas un thermostat. Domaine de l'identifiant : `valve.` (`valve.vanne_salon`).

**Valeur** : un objet (`HeatingValveFields`).

```json
{ "target": 19.5, "mode": "heat", "heating": true, "temperature": 21.0, "sensor": "remote" }
```

| Champ | Sens |
|---|---|
| `target` | consigne de la vanne, en °C |
| `mode` | `heat` (régule sur sa consigne), `off` (arrêtée, garde son hors-gel), `auto` (suit son planning interne) |
| `heating` | la vanne chauffe en ce moment |
| `temperature` | température mesurée par la sonde de la vanne, en °C |
| `sensor` | sonde sur laquelle elle régule : `local`, `remote` (température externe reçue), `remote_offline` (l'externe ne lui parvient plus, elle est revenue d'elle-même sur sa sonde). Absent si le modèle n'accepte pas de température externe |

**Commandes**

| Commande | Arguments | Effet | Confirmée par (ordre vérifié) |
|---|---|---|---|
| `turn_on` | — | régule (`mode: heat`) | `mode` = `heat` |
| `turn_off` | — | arrêt (`mode: off`) ; c'est la coupure de l'inhibiteur | `mode` = `off` |
| `set_temperature` | `{"temperature": 19.5}` | consigne | `target` égal à la valeur envoyée, à 0,05 °C près |
| `set_external_temperature` | `{"temperature": 21.3}`, ou `{"temperature": null}` | la vanne régule sur cette température (sonde de la pièce) ; `null` la ramène sur sa propre sonde | rien : aucun état ne la prouve (vérification `not_applicable`) |

- L'expéditeur envoie une consigne déjà alignée sur `step` et dans `min`…`max` : le plugin refuse une valeur hors
  bornes, et la vérification compare à 0,05 °C près.
- La température externe se renvoie régulièrement : une vanne qui ne la reçoit plus repasse en `remote_offline`. Le
  plugin ne la synchronise pas lui-même (Zigbee2MQTT ne le fait pas non plus).

## 3. Valeur réglable : `number`

Un nombre qu'on règle : une ouverture de vanne, une correction de sonde, demain une température de départ de chaudière.
Domaine : `number.`. **Valeur** : un nombre, dans l'unité `unit`. **Commande** `set_value` `{"value": 40}`. Pas d'état
attendu : la vérification vaut `not_applicable`.

## 4. Bornes du descripteur

`EntityDescriptor` gagne `min`, `max` et `step`, facultatifs, pour un `number` ou la consigne d'une `heating_valve` :

```json
{ "unique_id": "0x…:valve", "kind": "heating_valve", "min": 5, "max": 30, "step": 0.5,
  "commands": ["turn_on", "turn_off", "set_temperature", "set_external_temperature"] }
```

Le registre du cœur ne les garde pas encore : ils servent au plugin, et le cœur les reprendra quand un moteur en aura
besoin (pilotage des vannes, `CHAUFFAGE-EAU.md` § 5, PR 4).

## 5. Classes

| Classe | Type | Sens |
|---|---|---|
| `valve_position` | `number` | ouverture d'une vanne, en % (0 = fermée) |
| `heating_duty` | `sensor` | part du temps passé à chauffer, en % (sur la dernière heure pour une tête thermostatique) |
| `window_detected` | `binary_sensor` | fenêtre ouverte **déduite** par un appareil (chute rapide de température), pas un contact. Distincte d'`opening`, que l'alarme et la supervision prennent pour un vrai capteur d'ouverture |

## 6. Ce qui n'est pas encore là

- Aucun plugin ne publie encore ces entités : la traduction Zigbee2MQTT de la SONOFF TRV-ZBT est la PR suivante
  (`CHAUFFAGE-EAU.md` § 2.2).
- Aucun moteur ne les pilote : les thermostats restent sur leurs relais.
- L'écran Entités les range dans « Autre », sans affichage propre de la valeur.
