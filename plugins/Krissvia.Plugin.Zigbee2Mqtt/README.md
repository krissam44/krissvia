# Plugin Zigbee2MQTT

Relie un Zigbee2MQTT au cœur Krissvia : il lit le réseau sur le broker MQTT, déclare les appareils au cœur,
lui transmet les mesures et exécute ses ordres. Il ne décide jamais de rien : la régulation reste au cœur.

```
Zigbee2MQTT ──MQTT──▶ plugin ──WebSocket (contrat 0.2)──▶ cœur Krissvia
```

## Configuration

**Lancé par le cœur (page Services)** : les réglages se saisissent dans la fiche du service, qui les lui
transmet au lancement ; ils l'emportent sur les fichiers ci-dessous. **Lancé à la main** (Visual Studio,
service systemd) :

`appsettings.json` à côté de l'exécutable, complété par `appsettings.Local.json` (jamais versionné : mot de
passe du broker, jeton), puis par les variables d'environnement et la ligne de commande. Modèle :
`appsettings.Local.example.json`, à copier en `appsettings.Local.json`.

| Clé | Défaut | Rôle |
|---|---|---|
| `Mqtt:Host` | — (obligatoire) | adresse **IP** du broker (la résolution DNS échoue parfois en silence sous systemd) |
| `Mqtt:Port` | 1883 | |
| `Mqtt:Username`, `Mqtt:Password` | aucun | |
| `Mqtt:BaseTopic` | `zigbee2mqtt` | `base_topic` de Zigbee2MQTT |
| `Krissvia:Url` | `ws://127.0.0.1:12795/plugins` | point d'entrée du cœur |
| `Krissvia:PluginId` | `zigbee2mqtt` | devient l'`integration_id` du registre : ne plus le changer ensuite |
| `Krissvia:Token` | aucun | jeton déclaré dans `PluginHost:Tokens` du cœur |

Variables d'environnement : `Mqtt__Host`, `Krissvia__Token`, etc.

## Ce qui devient une entité

L'identité d'une entité est **l'adresse IEEE + la propriété** (`0x00158d0001000001:temperature`). Renommer un
appareil dans Zigbee2MQTT ne change donc rien côté cœur : le plugin suit le nouveau `friendly_name` pour lire
et pour publier.

| Zigbee2MQTT | Entité | Valeur |
|---|---|---|
| `switch` (chaque voie : `state`, `state_l1`…) | `switch` | booléen ; ordres `turn_on`, `turn_off`, `toggle` |
| `light` | `light` | `{"on", "brightness": 0..100}` ; `set_brightness` en % (Zigbee2MQTT compte de 0 à 254) |
| `cover` | `cover` | `{"state", "position"}` ; `open`, `close`, `stop`, `set_position` |
| `climate` avec une consigne `occupied_heating_setpoint` modifiable et un `system_mode` qui connaît `heat` et `off` | `heating_valve` (contrat 0.4), identifiant `<ieee>:valve` | `{"target", "mode", "heating", "temperature", "sensor"}` ; `turn_on` / `turn_off` (mode `heat` / `off`), `set_temperature`, et `set_external_temperature` si la tête a une température externe et un choix de sonde |
| `temperature`, `local_temperature`, `humidity`, `pressure`, `illuminance`, `co2`, `power`, `energy`, `total_energy`, `voltage`, `current`, `battery`, `heat_percentage_hour` (classe `heating_duty`) | `sensor` | nombre, dans l'unité du contrat (mV → V, mA → A, Wh → kWh, kW → W) ; `energy` et `total_energy` sont des index (`total_increasing`) |
| `contact`, `occupancy`, `presence`, `water_leak`, `smoke`, `tamper`, `vibration`, `battery_low`, `open_window_detected` (classe `window_detected`) | `binary_sensor` | true = état actif : **ouvert**, présence, fuite… |
| `action` | `event` | « single », « double »… |

**Liste blanche délibérée.** Les réglages (`power_on_behavior`, `child_lock`, consignes, délais) et les
diagnostics (`linkquality`) ne deviennent pas des entités. Une propriété **modifiable** n'est jamais une
mesure. On ajoute une propriété à la liste quand un besoin réel apparaît.

Le coordinateur et les appareils désactivés ne sont pas déclarés. Une tête thermostatique (`climate`) donne sa
sonde (`local_temperature`, identifiant inchangé) et, si elle peut être arrêtée, une vanne pilotée par consigne : la
régulation reste au cœur, qui lui envoie la consigne (`docs/CHAUFFAGE-EAU.md`).

## Tête thermostatique SONOFF TRV Gen2 (TRV-ZBT)

Préparée le 12/12/2026 d'après ses exposes documentés (`VanneSonoffTests`, page
[TRV-ZBT](https://www.zigbee2mqtt.io/devices/TRV-ZBT.html)), **sans vanne réelle** : la première sera montée en
janvier 2027, directement sur son radiateur (elle calibre sa course sur le corps de vanne). À vérifier alors avec
son `bridge/devices`.

Entités : la sonde de la tête, la **vanne** (`heating_valve`), la pile, `heat_percentage_hour` (part de chauffe sur
la dernière heure) et `open_window_detected`. Cette dernière a sa propre classe, `window_detected` : c'est une
fenêtre **déduite** d'une chute de température, que l'alarme ne doit pas prendre pour un contact.

- **Consigne** : 5 à 30 °C, pas de 0,5 (constante du convertisseur Zigbee2MQTT ; la page ne le montre pas). Une
  consigne hors bornes ou hors du pas est **refusée**, pas arrondie : l'ordre vérifié du cœur compare la consigne
  publiée à celle envoyée.
- **Température externe** : `set_external_temperature` écrit en une fois `external_temperature_input` (arrondie au
  dixième) et `temperature_sensor_select: remote_temperature` ; `null` remet `local_temperature`. Zigbee2MQTT ne
  synchronise rien : c'est au cœur de la renvoyer régulièrement.
- **Pas de `/get`** : la tête dort sur piles et publie d'elle-même.
- **Restent dans Zigbee2MQTT**, réglés une fois à l'installation : `smart_temperature_control: ON` (la vanne régule
  par son PID), `open_window` (`OFF` dans une pièce qui a des capteurs d'ouverture, `docs/CHAUFFAGE-EAU.md` § 1.5),
  `child_lock`, `frost_protection_temperature`, firmware à jour par OTA. `heating_valve_position` et
  `idle_valve_position` ne deviendront des entités qu'avec le mode « Ouverture de vanne ».
- **À mesurer sur la vraie vanne** : le pas de consigne réellement accepté, le délai avant `remote_source_offline`
  quand la température externe cesse d'arriver, et le temps de réponse à un ordre.

## Module rail DIN SONOFF BASIC-ZB1GSP (disjoncteur commandé)

Préparé le 31/10/2026 d'après ses exposes documentés (`DisjoncteurSonoffTests`), **sans module réel** : à
vérifier avec son `bridge/devices` à réception. Il donne un `switch`, `power`, `current`, `voltage` et
`total_energy` (son index en kWh, donc une ligne de l'écran Électricité). Choisir l'usage **Disjoncteur** dans
l'écran Entités : carte « Enclencher / Couper », second clic pour couper, puissance et courant affichés.

Restent dans Zigbee2MQTT pour l'instant : `energy_today` / `_month` / `_yesterday` (des tranches de l'index, que le
cœur recalcule), l'énergie réinjectée (`output_…`), et surtout les **seuils de coupure** (`ac_current_max_overload`
0,1 à 32 A, `ac_voltage_max_overload`, `ac_power_max_overload` et leurs `…_enable`) : des réglages, que le contrat ne
sait pas encore porter. Zigbee2MQTT ne documente aucun état « déclenché » : une coupure sur surcharge se voit
comme un relais qui passe à OFF sans ordre. À trancher avec le module en main.

## Règles qui comptent

- **Contact** : Zigbee2MQTT publie `contact: true` quand c'est **fermé**, mais déclare `value_on: false`.
  Le plugin suit `value_on`, et n'applique sa propre inversion qu'en son absence ; inverser les deux fois
  retournerait toutes les portes.
- **Un appui de bouton n'est jamais rejoué** : les événements ne sont ni gardés ni renvoyés à la
  resynchronisation, sinon chaque reconnexion au cœur rappuierait sur le bouton.
- **État des relais au démarrage** : un relais ne publie qu'au changement, et Zigbee2MQTT ne retient rien sur
  le broker. À chaque connexion au broker, le plugin envoie donc un `/get` (lecture, sans effet sur le relais)
  à chaque interrupteur ou lumière lisible dont il n'a rien entendu, une fois, espacés de 200 ms, en sautant
  les appareils annoncés hors ligne. Vérifié le 15/10/2026 sur le réseau réel : les 5 relais renseignés en
  quelques secondes, au lieu d'attendre leur prochain changement d'état.
- **Resynchronisation** : à chaque connexion au cœur, le plugin renvoie la déclaration, toutes les dernières
  valeurs connues et les joignabilités.
- **Joignabilité** : `{appareil}/availability` → appareil hors ligne ; `bridge/state` hors ligne ou broker
  perdu → tout le plugin hors ligne. Les deux formats (`offline` brut, `{"state":"offline"}`) sont compris.
- **Ordres** : `accepted` veut dire « publié sur `/set` », Zigbee2MQTT n'acquittant pas ; l'effet se
  constate sur l'état republié par l'appareil. Sans broker, l'ordre échoue tout de suite (`unreachable`) :
  pas de file d'attente, donc jamais d'ordre exécuté en retard.

## Tests

`tests/Krissvia.Plugin.Zigbee2Mqtt.Tests` : la traduction sur un réseau type (`ReseauZigbee`), et la chaîne
complète contre le vrai `PluginHub` par une connexion WebSocket réelle, Zigbee2MQTT et le broker étant
simulés (`SimulateurZ2m`). Reste à valider sur un vrai réseau : les formats viennent de la documentation de
Zigbee2MQTT et des appareils connus de DomoMud, pas d'une capture.
