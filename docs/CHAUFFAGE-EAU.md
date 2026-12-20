# Chauffage à eau : vannes thermostatiques et chaudière gaz

> Conception du 12/12/2026, sans code. Objectif : début janvier 2027 (emménagement le 3-4), la seconde instance de
> Krissvia (Proxmox, sa propre base) pilote les radiateurs à eau de la maison par des vannes **SONOFF TRV Gen2**
> (Zigbee2MQTT), puis la chaudière **Viessmann Vitodens 222-W**. Le moteur des thermostats reste le même. Les
> thermostats à relais du Pi (films sous parquet, radiateurs électriques) ne changent pas de comportement : tout ce
> qui suit est un **choix par thermostat**, et le choix par défaut est le comportement actuel.
>
> Mis à jour le 12/12/2026 : la chaudière est une **B2LB à régulation Vitotronic 100** (température constante, pas de
> loi d'eau), § 3 réécrit en conséquence.
>
> Mis à jour le 20/12/2026 : **notice de montage reçue** (raccordements électriques, notice 5789 598 FR, p. 15 à 18).
> Elle confirme la fiche 96 et le 0-10 V de l'extension EA1. Le thermostat actuel est un **Delta Dore Tybox filaire**, qui
> sera **retiré** : le relais de Krissvia prend sa place, seul (§ 3.4). Économies estimées au § 3.6, pièces sans vanne
> pendant la transition au § 4.5.

## 0. Questions à poser avant d'écrire le code

Les réponses changent la partie chaudière (§ 3) et quelques réglages des vannes. Les questions sont classées de la plus
bloquante à la moins bloquante.

**Chaudière**
1. ~~Plaque signalétique~~ **Répondu le 12/12** : référence VI B2LB078, « Vitodens 222-W B2LB 26 kW Vtr.100 doss. ».
   Type **B2LB**, 26 kW, régulation **Vitotronic 100** (HC1B). Reste à relever sur place le numéro de fabrication et
   l'année, et à confirmer à l'écran que la régulation est bien une Vitotronic 100 (§ 3.1).
2. ~~Régulation~~ **Répondu** : une Vitotronic 100 régule à **température d'eau constante**, sans loi d'eau (§ 3.1).
   Reste à savoir : quelle température d'eau est réglée aujourd'hui, et le programme de fonctionnement (chauffage et
   eau chaude, ou eau chaude seule).
3. ~~Sonde extérieure~~ **Sans objet** : la Vitotronic 100 n'a pas de courbe de chauffe, et sa liste d'accessoires
   ne comprend pas de sonde extérieure (§ 3.1). La notice montre bien une borne de sonde extérieure (X3, borne 1),
   mais les fonctions qui s'en servent y sont réservées « à une régulation en fonction de la température extérieure »,
   ce que la HC1B n'est pas.
4. ~~Thermostat d'ambiance actuel~~ **Répondu le 20/12** : un **Delta Dore Tybox filaire** (117 probablement, modèle
   exact à relever), sans doute raccordé sur la **fiche 96, bornes L et 1**, à la place du pont d'usine (§ 3.2). Il sera
   **retiré**, et le relais de Krissvia prendra sa place (§ 3.4). Reste à faire : une **photo de la fiche 96** et de
   ses fils avant de toucher à quoi que ce soit, pour vérifier où arrive le Tybox et si un boîtier d'extension (EA1)
   est posé.
5. **Vitoconnect** (passerelle OPTO1 branchée sur l'Optolink) : la chaudière est-elle déjà dans ViCare ? Le vendeur cède-t-il le compte, ou
   faut-il réinstaller ?
6. **Circuits** : un seul circuit de radiateurs, ou aussi un plancher chauffant ou une vanne mélangeuse ? L'eau
   chaude sanitaire est produite par le ballon intégré : à confirmer.
7. **Chauffagiste et contrat d'entretien** : le contrat permet-il de raccorder un contact au bornier ou une interface
   (Optolink, bus) ? Qui fait l'entretien en 2027 ?

**Radiateurs et vannes**

8. **Inventaire** : le nombre de radiateurs par pièce, les corps de vanne (marque, filetage M30×1,5 ou autre
   adaptateur) et le nombre de vannes commandées. Un radiateur sans tête est-il prévu, par exemple un sèche-serviettes
   ou une pièce témoin ? Il assure un débit minimal quand toutes les vannes ferment (§ 3.5).
9. **Sondes de pièce** : chaque pièce aura-t-elle sa sonde Zigbee à elle, loin du radiateur ? Sans elle, la vanne
   régule sur sa propre sonde, collée au radiateur (§ 1.4).
10. **Capteurs d'ouverture** : quelles pièces en auront ? Ce choix décide si l'on garde la détection de fenêtre de la
    vanne (§ 1.5).
11. **Zigbee sur le Proxmox** : quel coordinateur, et quelle version de Zigbee2MQTT ? SONOFF demande la 2.12.1 au
    moins pour toutes les fonctions de la Gen2 (§ 1.1).
12. **Le Pi** : son Zigbee2MQTT a-t-il aujourd'hui une tête thermostatique ? Le plugin la publierait comme vanne
    après la PR 2 (§ 5). C'est sans effet sur la régulation, mais une nouvelle entité apparaîtrait.

**Comportement souhaité**

13. Si Krissvia s'arrête, chaque vanne garde sa dernière consigne (§ 1.3, secours). Cela suffit-il, ou faut-il
    aussi charger un planning de secours dans chaque vanne ?
14. Gaz : un relevé du compteur (Gazpar) est-il voulu dès janvier ? Ce n'est pas nécessaire pour réguler.

## 1. Les vannes : SONOFF TRV Gen2 (TRV-ZBT)

### 1.1 Ce que le modèle expose réellement

Le « TRV Gen2 » est le modèle **TRV-ZBT** ([fiche SONOFF](https://sonoff.tech/products/sonoff-trv-gen2-zigbee-thermostatic-radiator-valve-trv-zbt)),
**pas le TRVZB** de première génération. Leurs exposés diffèrent : la Gen1 règle l'ouverture par
`valve_opening_degree` et `valve_closing_degree`, la Gen2 par `heating_valve_position` et `idle_valve_position`.
Source : la page Zigbee2MQTT du modèle, [TRV-ZBT](https://www.zigbee2mqtt.io/devices/TRV-ZBT.html), lue le
12/12/2026 ; la page [TRVZB](https://www.zigbee2mqtt.io/devices/TRVZB.html) a servi de comparaison. Le tableau ne
reprend que ce qui figure sur la page. Accès : **É** = écriture (`/set`), **L** = lecture (publié ou `/get`).

| Besoin | Propriété Zigbee2MQTT | Accès | Valeurs |
|---|---|---|---|
| Consigne | `occupied_heating_setpoint` (dans l'exposé `climate`) | É L | 5 à 30 °C ; **pas non indiqué** |
| Température de la vanne | `local_temperature` | L | °C |
| Correction de la sonde | `local_temperature_calibration` | É L | −10 à +10, pas de 0,2 |
| Mode | `system_mode` | É L | `off`, `auto` (planning de la vanne), `heat` |
| Chauffe en cours | `running_state` | L | `idle`, `heat` |
| Part de chauffe | `heat_percentage_hour` | L | 0 à 100 % sur la dernière heure |
| Ouverture pendant la chauffe | `heating_valve_position` | É L | 0 à 100 % |
| Ouverture au repos | `idle_valve_position` | É L | 0 à 100 % ; la page conseille d'ouvrir plus en chauffe qu'au repos |
| Régulation interne | `smart_temperature_control` | É L | `ON` = PID de la vanne ; les deux réglages d'ouverture et `temperature_accuracy` sont alors **inopérants** |
| Hystérésis | `temperature_accuracy` | É L | −1 à −0,2 °C, pas de 0,2, défaut −1 |
| Température externe | `external_temperature_input` | É L | 0 à 99,9 °C ; la page précise que la synchronisation avec la sonde se fait **hors de Zigbee2MQTT** |
| Choix de la sonde | `temperature_sensor_select` | É L | `local_temperature`, `remote_temperature`, `remote_source_offline` (sonde externe perdue : la vanne revient d'elle-même sur sa sonde, et repasse sur l'externe à son retour) |
| Détection de fenêtre | `open_window` | É L | `ON` / `OFF` : coupe le radiateur si la température perd plus de 1,5 °C en 5 min |
| Fenêtre détectée | `open_window_detected` | L | `true` / `false` |
| Hors-gel | `frost_protection_temperature` | É L | 5 à 15 °C |
| Modes temporaires | `temporary_mode_mode`, `_duration`, `_target_temperature` | É L | `disabled` / `timer` / `boost` ; boost = 30 °C, 180 min au plus |
| Plannings internes | `weekly_schedule_<jour>`, `schedule_active_group` | É L | 12 changements par jour, 3 groupes |
| Pile | `battery` | L | % |
| Divers | `child_lock`, `fault_status`, `low_battery_valve_state` (`close` / `open_30`), calibrage de course | | |

Points relevés sur la page :
- Écrire `occupied_heating_setpoint` **annule** les modes Boost et Timer. Krissvia ne s'en sert pas.
- La page ne donne **ni le pas de la consigne** ni le délai après lequel la sonde externe passe en
  `remote_source_offline`. Ces deux valeurs se mesurent sur une vanne réelle (§ 5, PR 2).
- SONOFF demande Zigbee2MQTT **2.12.1** ou plus récent, et annonce le firmware 1.1.0 par OTA
  ([guide SONOFF](https://sonoff.tech/en-br/blogs/news/sonoff-trv-gen2-smart-radiator-valve-guide-installation-features-faq)).
  Ce sont des affirmations du fabricant, à vérifier à l'installation.
- Aucune commande ne fixe directement « ouvre à 40 % ». L'ouverture se règle **indirectement** :
  `smart_temperature_control` à `OFF`, puis `heating_valve_position` (ouverture tant que la vanne chauffe) et
  `idle_valve_position` (ouverture au repos). Le mode « Ouverture de vanne » (§ 1.3) repose sur cette astuce. Il faut
  la valider sur l'appareil avant d'écrire le code.

### 1.2 Le réglage « actionneur » d'un thermostat

Un nouveau champ de `ThermostatSettings`, `Actuator`, avec quatre valeurs :

| Valeur | Libellé | Ce que Krissvia pilote | Quand |
|---|---|---|---|
| `Relay` (**défaut**) | Relais | `SwitchEntityIds` en tout-ou-rien, par cycles TPI de 10 min : **inchangé** | Le Pi, aujourd'hui et demain |
| `ValveSetpoint` | Consigne de vanne | la **consigne** de chaque vanne ; la vanne régule | Janvier 2027 |
| `None` (fait en 1.17.0) | Sans actionneur (suivi seulement) | **rien** : consigne, statut et historique à partir de la sonde, pour une pièce dont le radiateur n'a pas encore de vanne ; elle compte dans la demande de chauffe (§ 4.5) | Pendant la transition |
| `ValveOpening` | Ouverture de vanne | l'**ouverture** de chaque vanne, en continu, sans cycles marche-arrêt | Plus tard, après essai (§ 1.3) |

- Un thermostat lu en base sans ce champ vaut `Relay`. La configuration du Pi n'a donc rien à migrer, et ses
  thermostats suivent exactement le même code. Un test de non-régression le vérifie (§ 5, PR 3).
- Nouveau champ `ValveEntityIds` : les vannes du thermostat, toutes pilotées ensemble (deux radiateurs dans le séjour).
  `Validate()` exige des switches en `Relay` et des vannes dans les deux autres modes. Un thermostat ne mélange pas
  relais et vannes.
- `HeatingType` reste indépendant. Il vaut `Water` pour ces pièces, ce qui fixe λ = 2 h quand l'Auto-TPI reprendra
  du sens (mode `ValveOpening`).

### 1.3 Ce que devient chaque mécanisme, mode par mode

Les étapes 1 à 5 bis du moteur restent communes : mode, planning, absence, fenêtre, sonde perdue, Off et calcul de la
consigne du préchauffage. Seules les étapes 6 (inertie) et 7 (cycle TPI), ainsi que `PiloterAsync`, dépendent de
l'actionneur.

| Mécanisme | Relais | Consigne de vanne | Ouverture de vanne |
|---|---|---|---|
| Cycle TPI (Kp, Ki, Kint) | inchangé | **aucun** : la vanne régule (PID interne, `smart_temperature_control` à `ON`) | puissance TPI → ouverture %, **sans cycle** |
| Intégrale | inchangée | **non calculée**, à 0. Option ultérieure : une correction lente de la consigne, si la vanne doit réguler sur sa propre sonde (§ 1.4) | **gardée**, avec l'anti-emballement actuel (saturation à 0 et 100 %) |
| Feed-forward extérieur, prévision | inchangés | sans objet pour la régulation ; la prévision sert encore à corriger la pente du préchauffage | inchangés |
| Inertie (coasting) | inchangée | sans objet : la vanne ferme seule au-dessus de sa consigne. Le statut « Inertie » s'affiche encore au-dessus de consigne + seuil haut | gardée : ouverture à 0 % au-dessus du seuil haut |
| Apprentissage de la pente | puissance ≥ 0,9 | condition remplacée : `running_state = heat`, consigne envoyée ≥ ambiante + 1 °C, et chaudière en demande si elle est pilotée (§ 4 ; fait le 12/12/2026 en 1.16.1, `IHotWaterSource`). Sans cela, une montée chaudière éteinte fausserait la pente | ouverture ≥ 90 % (même règle que le relais) |
| Préchauffage (avance) | inchangé | la consigne à venir est envoyée en avance, avec le même calcul (pente apprise, prévision) | inchangé |
| Préchauffage à pleine puissance (fait en 1.16.2) | 100 % tant que la pièce est à plus de 0,3 °C sous la consigne à venir | équivalent : **surconsigne**. On envoie consigne à venir + 2 °C (30 °C au plus) tant que la pièce est à plus de 0,3 °C dessous, puis la consigne exacte. Le PID de la vanne ne bride donc pas l'ouverture en approche, et la pente apprise reste mesurée vanne grande ouverte | 100 % d'ouverture, comme le relais |
| Rattrapage | état du relais ≠ ordre, 30 s après | **consigne publiée ≠ consigne envoyée** (ainsi que `system_mode` et le choix de sonde), avec un délai plus long, 3 min : la vanne est un appareil Zigbee en sommeil, elle ne répond pas dans la seconde | ouverture publiée ≠ ouverture envoyée, même délai |
| Auto-TPI | inchangé | **masqué** : il n'y a ni Kp ni Ki à proposer, puisque la vanne régule | retrouve son sens (u = ouverture, λ = 2 h) ; l'ouverture n'étant pas proportionnelle au débit, le R² risque d'être faible. Le service refuse alors de proposer, comme aujourd'hui |
| Sonde perdue (failsafe) | coupure (inhibition) | **régulation dégradée** plutôt que coupure : on cesse d'envoyer la température externe, la vanne passe d'elle-même en `remote_source_offline` sur sa propre sonde et garde la consigne. Couper le chauffage d'une maison en janvier pour une sonde muette ferait plus de dégâts | retour au mode « Consigne de vanne » tant que la sonde manque |
| Fenêtre « Couper » | inhibition → `turn_off` des relais | `turn_off` des vannes, traduit en `system_mode: off`. La vanne garde son hors-gel (`frost_protection_temperature`, 5-15 °C). **Pas par l'inhibiteur** (choix de la PR 4) : il attend la confirmation de chaque coupure pendant le passage du moteur, 5 s, ce qu'une vanne sur piles ne garantit pas ; le rattrapage à 3 min la remplace | idem |
| Fenêtre « Éco » / « Hors-gel » | régule dans ce mode | envoie la consigne de ce mode | idem |
| Délestage | inhibition | **jamais** : le délesteur ne gère que l'électrique, une vanne n'y figure pas | idem |
| Mode Off | `turn_off` | `turn_off` (`system_mode: off`, hors-gel de la vanne) | idem |
| Panne de Krissvia (secours) | le relais reste dans son dernier état | la vanne garde sa dernière consigne et régule seule, sur sa sonde si l'externe se tait. C'est le meilleur secours des trois | la vanne reste figée à sa dernière ouverture : **moins sûr**, d'où le retour planifié au PID interne (ci-dessous) |

**Écritures et pile.** Une vanne fonctionne sur piles. Le moteur garde son tick de 10 s, mais n'écrit **qu'au
changement** : consigne arrondie au pas de la vanne, température externe modifiée d'au moins 0,1 °C, ou rafraîchie
toutes les 10 min pour que la vanne ne la déclare pas perdue (délai à mesurer, § 1.1). En mode « Ouverture de vanne »,
l'ouverture est arrondie à 5 % et réécrite au plus toutes les 10 min.

**Mode de la vanne.** Krissvia met la vanne en `heat`, jamais en `auto` : en `auto`, le planning interne de la vanne
reprendrait la main au changement suivant. Les modes temporaires ne servent pas.

**Mode « Ouverture de vanne », plus tard.** Il ne sert que si la consigne de vanne déçoit : PID de la vanne trop mou ou
trop nerveux, ou besoin d'une vraie puissance pour la chaudière (§ 4). Sa mise en œuvre sur la TRV-ZBT :
`smart_temperature_control: OFF`, consigne au maximum (30 °C) pour que la vanne soit toujours « en chauffe », puis
`heating_valve_position` = puissance TPI × 100. Ce n'est pas documenté comme tel par SONOFF et il faut l'essayer. Une
vanne qui ne reçoit plus rien depuis 30 min doit en outre revenir d'elle-même en consigne : Krissvia ne peut pas le lui
imposer, et c'est la principale raison de garder ce mode pour plus tard.

### 1.4 La sonde de pièce comme température externe de la vanne

Le modèle le permet : `external_temperature_input` (0 à 99,9 °C) plus `temperature_sensor_select: remote_temperature`.
La page précise que **Zigbee2MQTT ne synchronise rien lui-même** : c'est donc à Krissvia de recopier la sonde de la
pièce, qu'il lit déjà (`TemperatureEntityId`).

- **Recommandé en mode « Consigne de vanne »** : la vanne régule alors sur la vraie température de la pièce, et non sur
  celle mesurée à 5 cm d'un radiateur chaud. La consigne envoyée peut être exactement celle du thermostat, sans
  correction.
- Envoi : à chaque changement d'au moins 0,1 °C, et au moins toutes les 10 min (§ 1.3). La même valeur part vers
  toutes les vannes du thermostat.
- Repli : si la sonde Krissvia se tait ou devient indisponible, on n'envoie plus rien, et la vanne bascule seule en
  `remote_source_offline` (§ 1.3, sonde perdue). Au retour de la sonde, le premier envoi la remet en `remote_temperature`.
- Pièce sans sonde Krissvia : la vanne régule sur sa propre sonde, et `TemperatureEntityId` vise alors la
  `local_temperature` d'une des vannes (c'est déjà une entité publiée). Le biais près du radiateur se corrige par
  `local_temperature_calibration`. Plus tard, éventuellement, il se corrigera par une intégrale lente sur la consigne
  envoyée (§ 1.3).

### 1.5 Détection de fenêtre : la vanne ou Krissvia

- Pièce **avec** capteurs d'ouverture : Krissvia décide, comme aujourd'hui (délais, action Couper, Éco ou Hors-gel). On
  met `open_window: OFF` sur ses vannes pour qu'elles ne coupent pas de leur côté. Une baisse de 1,5 °C en 5 min peut
  aussi venir d'une sonde externe qui vient de basculer.
- Pièce **sans** capteur : on laisse `open_window: ON`. `open_window_detected` est publié en binary_sensor d'une classe
  à lui (`window_detected`, § 2), **pas** `opening` : l'alarme et la supervision prennent les `opening` pour de vrais
  contacts. Un thermostat peut l'afficher, mais pas s'en servir comme capteur d'ouverture.

## 2. Le contrat (`Krissvia.Contracts`) et le plugin Zigbee2MQTT

### 2.1 Ajouts au contrat

Uniquement des ajouts, comme la v0.3 : un plugin qui ne les connaît pas ne voit aucune différence. Version du contrat
**0.4** ; le cœur accepte toujours les plugins 0.2 et 0.3.

| Ajout | Sens |
|---|---|
| `EntityKind.HeatingValve` | Tête thermostatique **pilotée par consigne**, publiée par un plugin. Distinct de `Climate`, qui reste le thermostat publié par le cœur : une vanne n'est pas un thermostat Krissvia, et elle ne doit pas apparaître dans les listes de thermostats. |
| Valeur d'une `HeatingValve` | objet `{"target": 19.5, "mode": "heat" \| "off" \| "auto", "heating": true, "temperature": 21.0, "sensor": "local" \| "remote" \| "remote_offline"}`. `temperature` est la sonde de la vanne. `sensor` est absent si le modèle n'a pas de sonde externe. |
| Commandes de `HeatingValve` | `turn_on` (régule, `heat`), `turn_off` (arrêt, hors-gel de la vanne), `set_temperature` `{"temperature": 19.5}`, `set_external_temperature` `{"temperature": 21.3}` (avec `null` : revenir à la sonde de la vanne) |
| `EntityKind.Number` | **Valeur réglable** générique : une ouverture de vanne, une correction de sonde, et demain une température de départ de chaudière (§ 3). Valeur numérique ; commande `set_value` `{"value": 40}`. |
| `EntityDescriptor.Min`, `Max`, `Step` | Facultatifs, pour un `Number` ou une consigne de `HeatingValve`. Le cœur valide et arrondit avant d'envoyer ; le plugin refuse quand même une valeur hors bornes. |
| `StandardCommands.SetTemperature`, `SetExternalTemperature`, `SetValue` | `"set_temperature"`, `"set_external_temperature"`, `"set_value"` |
| `DeviceClasses.ValvePosition` | `"valve_position"` : ouverture d'une vanne, en % (`Number`). |
| `DeviceClasses.HeatingDuty` | `"heating_duty"` : part du temps passé à chauffer, en % (`heat_percentage_hour`). |
| `DeviceClasses.WindowDetected` | `"window_detected"` : fenêtre **déduite** par un appareil, pas un contact (§ 1.5). |

Pourquoi un type `HeatingValve` plutôt que des `Number` seuls : la consigne, le mode, l'état de chauffe et le choix de
sonde forment un tout. Le moteur commande une vanne et vérifie l'effet sur **une** entité. Avec des `Number` épars, il
lui faudrait retrouver par l'appareil lequel est la consigne. `set_external_temperature` est une commande de la vanne,
et non un `Number` séparé, pour la même raison : elle écrit en une fois la température et le choix de sonde.

**Côté cœur** (`CommandBus.EtatAttendu`) : `turn_off` d'une `HeatingValve` est confirmé par `mode = off`, `turn_on`
par `mode = heat`, et `set_temperature` par `target` égal à la valeur envoyée (à 0,05 près). L'inhibiteur
(`ThermostatInhibitor`, `Coupures.CouperAsync`) coupe donc une vanne par le même `turn_off` vérifié qu'un relais. Il ne
faut qu'allonger son délai de vérification pour les vannes : 5 s ne suffisent pas à un appareil en sommeil (à mesurer,
de l'ordre de 30 à 60 s). `ClimateEntityReferences` ajoute les vannes aux références d'un thermostat, ce qui protège
une vanne utilisée de la suppression.

### 2.2 Traduction dans le plugin Zigbee2MQTT

Dans `ExposeMapper.Traduire`, cas `climate` :
- On garde l'entité `local_temperature` actuelle, **même identifiant** (`<ieee>:local_temperature`). Rien ne casse
  pour qui l'utilise déjà comme sonde.
- On ajoute une `HeatingValve`, identifiant `<ieee>:valve`, si l'exposé `climate` a un `occupied_heating_setpoint`
  modifiable et un `system_mode`. Nouveau `VanneBinding` dans `EntityBindings.cs` :
  - `Lire` : `occupied_heating_setpoint` → `target`, `system_mode` → `mode`, `running_state == "heat"` → `heating`,
    `local_temperature` → `temperature`, `temperature_sensor_select` → `sensor`. Ces deux dernières sont lues dans
    l'état complet de l'appareil, puisque le choix de sonde n'est pas dans l'exposé `climate`.
  - `Commander` : `set_temperature` → `{"occupied_heating_setpoint": x}`, borné et arrondi au `value_min`,
    `value_max` et `value_step` de l'exposé (le JSON de `bridge/devices` les donne, même si la page ne montre pas le
    pas) ; `turn_on` → `{"system_mode": "heat"}` ; `turn_off` → `{"system_mode": "off"}` ;
    `set_external_temperature` → `{"external_temperature_input": x, "temperature_sensor_select": "remote_temperature"}`,
    ou `{"temperature_sensor_select": "local_temperature"}` pour `null`. Refus explicite si l'appareil n'expose pas
    ces propriétés (une autre marque de tête).
- La liste blanche s'étend, sans changer de principe :
  - `heat_percentage_hour` → sensor `heating_duty`, en % (lecture seule) ;
  - `open_window_detected` → binary_sensor `window_detected` ;
  - `heating_valve_position` et `idle_valve_position` → `Number`, classe `valve_position`, `set_value`. Ils ne servent
    qu'au mode « Ouverture de vanne ». On peut ne les ajouter qu'avec lui.
- Les autres réglages (`open_window`, `smart_temperature_control`, `temperature_accuracy`, `child_lock`,
  hors-gel) restent hors du registre. On les règle une fois dans l'interface de Zigbee2MQTT, et la procédure
  d'installation les liste (§ 5, PR 2). Le moteur n'a pas à les connaître, et la liste blanche du plugin le veut ainsi.
- Tests : un fichier `bridge/devices` réel d'une TRV-ZBT, capté à l'installation de la première vanne, sert de
  référence, comme pour les autres modèles du plugin.

## 3. La chaudière Vitodens 222-W B2LB, Vitotronic 100

La chaudière est identifiée (question 1) : **Vitodens 222-W, type B2LB, 26 kW, régulation Vitotronic 100**, d'après
sa désignation commerciale « VI B2LB078, Vitodens 222-W B2LB 26 KW Vtr.100 ». Ce qui suit vient des documents
Viessmann et des projets cités, lus le 12/12/2026. Le guide de planification propre à la B2LB n'a pas pu être lu
(fichier trop lourd) : les caractéristiques de la régulation viennent du guide de 2015, qui décrit la même
Vitotronic 100 HC1B sur la 222-W de type B2LA. **[non confirmé]** marque ce que les sources ne disent pas clairement.

### 3.1 Ce qu'est cette chaudière

- **Génération** : la B2LB succède à la B2LA (un guide Viessmann de 2016 la liste de 2,4 à 35 kW). C'est encore la
  génération à boîtier de régulation **Vitotronic**, avec une **interface Optolink** (« Optolink Laptop-Schnittstelle »
  sur le boîtier). Ce n'est **pas** la plateforme récente (B2LF, B2LH : bus CAN, Wi-Fi intégré) : open3e ne
  s'applique pas.
- **Régulation Vitotronic 100, type HC1B**, « pour fonctionnement à température relevée » :
  - elle tient l'eau de la chaudière à une **température constante** réglée à l'écran. **Pas de loi d'eau** : ni
    courbe de chauffe, ni sonde extérieure dans sa liste d'accessoires ;
  - réglages : température de l'eau de chaudière, température de l'eau chaude sanitaire, programme (chauffage et eau
    chaude, eau chaude seule, arrêt) ;
  - eau chaude du ballon intégré gérée **en priorité** (« Vorrangschaltung ») ;
  - hors-gel toujours actif : brûleur allumé à 5 °C d'eau de chaudière, éteint à 20 °C ;
  - **pour un fonctionnement piloté par la température de la pièce, un Vitotrol 100 (UTA, UTDB ou UTDB-RF) est
    exigé** (réglementation allemande EnEV, d'après le guide) ;
  - marche et blocage externes possibles avec le boîtier d'**extension EA1**.
- **Notice de montage** (5789 598 FR, « Raccordements électriques », p. 15 à 18, reçue le 20/12/2026) :
  - **fiche 96** (230 V~) : alimentation des accessoires, **demande ou verrouillage externe**, et **thermostat
    d'ambiance** (Vitotrol 100 UTA, UTDB ou UTDB-RF) entre les bornes **L et 1**, « retirer le pont lors du
    raccordement ». Contact fermé = la chaudière chauffe ;
  - le contact doit être **sans potentiel** (il n'amène aucune tension extérieure) et respecter la **classe de
    protection II** ; câbles souples ; 6 A au plus pour tous les accessoires de la fiche 96 ;
  - **code 4b** (groupe « Général »/1) : la fonction de L-1. Par défaut, thermostat d'ambiance. **4b:1** : demande
    externe (eau chauffée à la consigne du code 9b). **4b:2** : verrouillage externe, contact fermé = **brûleur
    arrêté** ;
  - **X3** (très basse tension) : 1 = sonde extérieure, 2 = sonde de départ pour bouteille de découplage, A = récepteur
    radio. **X14** : bus KM (extensions AM1 et EA1, Vitocom). **X21** : détecteur de CO ;
  - **extension EA1** : entrées DE1 à DE3 (demande ou verrouillage externes, codes 3A, 3b, 3C) et **entrée 0-10 V**
    pour la consigne de température d'eau : **0 à 1 V, pas de consigne ; 1 V = 10 °C ; 10 V = 100 °C**. Séparation
    galvanique exigée entre la terre et le pôle moins de la source.
- Pour mémoire, la plateforme récente (B2LF, B2LH : module HMU, bus CAN, Wi-Fi intégré, fiche 96 configurable) est
  décrite dans la [notice B2LF](https://community.viessmann.de/viessmann/attachments/viessmann/customers-gas/110985/1/5855203VMA00012_1.pdf)
  et la [notice B2LH](https://files.izi-by-edf-renov.fr/files/catalogue/produits/notice-installation-chaudiere-Viessmann-Vitodens-222-W.pdf).
  Elle ne concerne pas cette maison.

Source principale : [guide de planification Vitodens 2015, § 7.1 et 7.4](https://community.viessmann.de/viessmann/attachments/viessmann/customers-gas/6575/1/Planungsanleitung.pdf)
(Vitotronic 100 HC1B, Vitotrol 100, extension H4, extension EA1). Notice B2LA en français :
[manualslib](https://www.manualslib.fr/manual/69494/Viessmann-Vitodens-222-W-B2La.html).

### 3.2 Les options pour cette chaudière

| Option | Ce que dit la source | Pour | Contre |
|---|---|---|---|
| **Contact de thermostat d'ambiance (Vitotrol 100)** | **UTA** (réf. 7170 149) : thermostat 230 V à horloge, contact 6(1) A 250 V~, câble 3 fils 1,5 mm². **UTDB** (réf. Z007 691) : à piles, **contact sans potentiel** (6(1) A 230 V~ au plus, 1 mA 5 V au moins), câble 2 fils. **UTDB-RF** : sans fil, avec récepteur. L'**extension H4** (réf. 7197 227) raccorde un UTDB ou un thermostat 24 V en très basse tension. **Fiche 96, bornes L et 1**, confirmée par la notice de montage (§ 3.1) | c'est **l'interface prévue par Viessmann** pour cette régulation : un relais sec commandé par Krissvia prend la place du Vitotrol. Local, simple, sans toucher aux réglages de la chaudière. Il ne faut ni Internet ni bus | ouvrir le bornier, avec l'accord du chauffagiste. Ce que coupe exactement l'ouverture du contact (brûleur et pompe du chauffage ; l'eau chaude sanitaire devrait continuer, puisqu'elle est prioritaire) est **[à vérifier sur place]** |
| **Extension EA1** (réf. 7452 091) | 3 entrées tout-ou-rien (blocage externe, demande d'une température minimale d'eau de chaudière), 1 entrée **0-10 V** (consigne de température d'eau de chaudière), 1 sortie relais. La Vitotronic 100 cite « marche et blocage externes » avec elle. **Confirmé par la notice de montage** : 1 V = 10 °C, 10 V = 100 °C, sous 1 V pas de consigne ; l'EA1 se raccorde au bus KM (X14) | une température d'eau commandée par Krissvia : de l'eau moins chaude par temps doux, donc une meilleure condensation, sans loi d'eau | un boîtier de plus à acheter et câbler, et une sortie 0-10 V isolée côté Krissvia. Inutile tant que le contact de thermostat suffit : c'est une PR facultative (PR 11, § 5) |
| **Optolink, en local** | [vcontrold](https://github.com/openv/vcontrold), [optolink-splitter](https://github.com/philippoo66/optolink-splitter) (un Pi, une tête optique, du MQTT en lecture et en écriture, ViCare toujours possible à travers lui), [VitoWiFi](https://github.com/bertmelis/VitoWiFi) (ESP32). L'identifiant d'appareil d'une Vitotronic 100 HC1B pour vcontrold est **[non confirmé]** | lire dans Krissvia les températures, l'état du brûleur et la modulation ; écrire la température d'eau et le programme | matériel à fabriquer ou acheter, projets communautaires sans garantie. Utile pour voir, pas indispensable pour piloter |
| **Cloud ViCare** | passerelle **Vitoconnect 100 OPTO1**, compatible HC1B d'après [Viessmann](https://www.viessmann.de/de/viessmann-apps/vitoconnect.ext.html). **1 450 appels par 24 h** en offre gratuite ([FAQ](https://developer.viessmann-climatesolutions.com/start/faq.html)), quota partagé avec l'application ([Home Assistant](https://www.home-assistant.io/integrations/vicare/)) | officiel | dépend d'Internet et de Viessmann ; passerelle à acheter si elle n'est pas déjà là (question 5) |
| **OpenTherm** | un fil du forum Viessmann indique qu'il n'y en a pas pour une B2LB, du moins en Allemagne ([forum](https://community.viessmann.de/t5/Gas/vitodens-222-W-type-B2LB-opentherm/td-p/56911)) | — | **à écarter** |
| **open3e (bus CAN)** | réservé à la plateforme récente | — | **sans objet** |

### 3.3 Démarrer à température constante, sans piloter la chaudière

C'est le **mode de janvier**. La chaudière garde sa régulation : eau à la température réglée, eau chaude sanitaire
intacte. Les vannes, pilotées par Krissvia, dosent la chaleur pièce par pièce.

- **Ce qui marche** : chaque pièce atteint sa consigne. Le planning, l'absence, la fenêtre et le préchauffage
  fonctionnent. Aucun câblage, aucune garantie en jeu.
- **Ce qui coûte** : sans loi d'eau ni thermostat qui coupe, la chaudière maintient son eau chaude **jour et nuit**,
  même quand aucune pièce ne demande. On réglera la température d'eau de chaudière aussi bas que le permet le jour le
  plus froid : vers **55 °C** au départ, pour que les retours restent assez froids pour condenser. On la remontera si
  une pièce n'atteint pas sa consigne.
- **Le Tybox existant** (question 4) : il coupe toute la chaudière dès que **sa** pièce est chaude, et les autres
  pièces n'ont plus d'eau chaude. Tant qu'il est là, on règle sa consigne au-dessus de la plus haute consigne des
  pièces (par exemple 24 °C), pour qu'il ne coupe plus que par grand chaud. S'il est retiré **avant** la pose du relais
  de Krissvia, il faut **remettre le pont entre L et 1** de la fiche 96 : sans lui, la chaudière ne chauffe plus.
- **Les radiateurs sans vanne**, tant que tous ne sont pas équipés : à température constante, ils chauffent sans
  régulation. Si beaucoup de pièces n'ont pas encore leur vanne, on garde le Tybox jusqu'à la pose du relais, ou l'on
  baisse la température d'eau.
- **Toutes vannes fermées** : la présence d'une soupape de décharge interne n'est pas confirmée pour la B2LB
  **[non confirmé]**. On garde un radiateur sans tête (question 8), ou le chauffagiste pose une soupape différentielle
  (§ 3.5).
- **Mesurer avant de piloter** : la PR 5 (§ 5) fait tourner le module du § 4 sans sortie. Après deux semaines, on sait
  combien d'heures par jour aucune pièce ne demande : autant d'heures où la chaudière aurait pu s'arrêter.

### 3.4 Recommandation

1. **Janvier** : température constante, sans pilotage (§ 3.3). Le Tybox reste en place, réglé haut, ou il est retiré
   et le pont L-1 remis.
2. **Dès que le relais est posé** (janvier ou février) : le **relais commandé par Krissvia, seul, à la place du
   Tybox**, sur la fiche 96 entre **L et 1**, piloté par le module du § 4 (PR 6). C'est là qu'est l'économie : la
   chaudière s'arrête quand aucune pièce ne demande, ce qu'elle ne sait pas faire seule.
   - **Le relais** : un contact **inverseur** (COM / NO / NC), **sec**, prévu pour **230 V** (il commute la phase de la
     chaudière elle-même), alimenté en 230 V et non sur piles, en Zigbee ou en Wi-Fi. Un relais qui n'a qu'un contact
     NO (Shelly Plus 1, par exemple) ne convient pas au câblage de secours.
   - **Le câblage** : COM et **NC** sur L et 1. Dans l'écran Chaudière, sortie « Relais à la place du thermostat
     d'ambiance » et case **« contact repos »** cochée : relais éteint = contact fermé = demande.
   - **Secours** : si Krissvia, le Pi ou le relais tombe en panne, le contact NC reste fermé et la chaudière chauffe
     en continu, à sa température d'eau, comme avec le pont d'usine. Les vannes gardent leur dernière consigne et
     régulent chaque pièce : rien ne gèle, rien ne surchauffe. Sans Tybox, Krissvia est le seul thermostat de la
     maison : ce secours n'est pas facultatif.
   - **Montage retenu au tableau électrique** (20/12/2026, références à vérifier sur les fiches techniques avant
     commande) : un **Shelly Pro 1** (DIN, Ethernet et Wi-Fi, contact sec NO) commande la bobine 230 V d'un relais
     modulaire **Finder 22.23.8.230.4000** (DIN, 1 NO + 1 NC, 20 A). Le contact **COM / NC du Finder** va sur **L et 1**
     de la fiche 96. Shelly éteint ou en panne : bobine au repos, NC fermé, la chaudière chauffe ; Krissvia **allume**
     le Shelly pour l'arrêter (case « contact repos »). Le contact du Finder est isolé de sa bobine : c'est le contact
     sans potentiel qu'exige la notice. Réglages du Shelly : **« Power on default » sur Off** (après une coupure, la
     chaudière repart) et **« Auto off » à 60 min**, garde-fou si le serveur tombe pendant un arrêt : le Shelly
     s'éteint seul et la chaudière repart ; tant que Krissvia tourne, il le rallume 30 s plus tard (rattrapage de la
     PR 6), soit environ 30 s de demande par heure d'arrêt. Le plugin Shelly n'a été vérifié que sur un Shelly EM de
     génération 1 : le Pro 1 (génération 2) est à essayer à la pose.
   - **Écartés** : un relais Zigbee DIN seul (Sunricher SR-ZG9042A-R ou équivalent) n'a qu'un contact NO et pas de
     minuterie de retour ; le **SONOFF BASIC-ZB1GSP** est un interrupteur de puissance bipolaire (phase et neutre en
     sortie), pas un contact sec ; le **Sonoff MINI-ZBD** a un NC mais n'est pas au format DIN.
   - **Pas de changement de code dans la régulation** : la fonction « thermostat d'ambiance » de L-1 est celle d'usine.
     Le **verrouillage externe (4b:2)** est écarté : il marcherait avec un simple contact NO, mais il arrête **tout le
     brûleur**, eau chaude sanitaire comprise, et demande de recoder la régulation.
   - **La pose** : le contact commute du 230 V, en classe II : par quelqu'un d'habilité, avec l'accord du chauffagiste
     (question 7). La photo de la fiche 96 (question 4) vient avant.
   - **Avant d'activer la sortie**, toutes les pièces doivent compter dans la demande, par une vanne ou par un
     thermostat « sans actionneur » (§ 4.5) : sinon Krissvia arrêterait la chaudière pendant qu'une pièce sans vanne a
     froid.
   - **Fait dans Krissvia le 12/12/2026 (PR 6, 1.16.0)**, sans attendre le bornier : écran Chaudière, sortie « Relais à
     la place du thermostat d'ambiance », un switch quelconque, et la case « contact repos » (relais éteint = demande)
     pour le câblage sûr. Ordre seulement sur changement, origine `chaudiere` dans le journal ; un ordre refusé est
     renvoyé 30 s plus tard ; un relais qui publie l'état contraire à l'ordre accepté est rattrapé 30 s après
     (`chaudiere:rattrapage`). Au démarrage, la chaudière est tenue pour en demande (la position de secours) : une pièce
     froide ne l'arrête pas le temps de la confirmation, une maison chaude l'arrête sans attendre la marche minimale.
     Retirer la sortie, changer de relais ou désactiver la demande laisse d'abord l'ancien relais en demande
     (`chaudiere:liberation`) : la chaudière reprend sa régulation au lieu de rester arrêtée. Krissvia ne peut pas
     vérifier le câblage. Reste à faire sur place : la photo (question 4), l'accord (question 7), puis la pose.
3. **Plus tard, facultatif** : **optolink-splitter** pour voir dans Krissvia le brûleur, la modulation et les
   températures (PR 7, en lecture). Puis, si l'on veut une eau moins chaude par temps doux, une température d'eau
   commandée : par l'**extension EA1 en 0-10 V**, confirmée par la notice (PR 11), ou par l'Optolink en écriture.
   Krissvia calculerait alors sa propre loi d'eau, d'après la météo et la demande des pièces.
4. **ViCare** seulement si un Vitoconnect est déjà là, et pour l'affichage : le cloud et le quota s'accordent mal
   avec le principe de Krissvia de rester local.

### 3.5 Le débit minimal

Quand toutes les vannes ferment, l'eau doit encore pouvoir circuler : un radiateur sans tête, ou une soupape
différentielle posée par le chauffagiste, puisque le by-pass interne de la B2LB n'est pas confirmé. Le module du § 4
ne garantit rien de ce côté-là : il coupe la demande, pas la pompe.

### 3.6 Les économies, en ordres de grandeur

Des estimations, pas des promesses : la mesure sera la comparaison des relevés de gaz avant et après, et le temps
« sans demande » que montre la carte Chaudière (§ 4.4).

| Levier | Gain plausible | Condition |
|---|---|---|
| Planning et absence pièce par pièce, fenêtres | 10 à 20 % | selon ce que faisait le Tybox ; environ 7 % par degré baissé, d'après l'ADEME |
| Chaudière arrêtée quand aucune pièce ne demande | quelques %, 3 à 8 % | relais posé (§ 3.4), toutes les pièces dans la demande (§ 4.5) |
| Eau moins chaude, donc meilleure condensation | quelques % de plus | EA1 en 0-10 V (PR 11), ou température d'eau réglée bas à la main |

## 4. Le module « Demande de chauffe » : agréger les pièces pour la chaudière

Un module du cœur, `src/Krissvia.Climate/Boiler/`, sur le modèle du délesteur : une fonction pure qui décide, un service
qui la nourrit et l'applique, une entité publiée par le cœur. Sur le Pi, il n'est pas configuré et n'a aucun effet.

### 4.1 La demande d'une pièce

Pour chaque thermostat déclaré « sur la chaudière » (en pratique, ceux qui pilotent des vannes, et ceux sans actionneur) :

| Actionneur | La pièce demande quand… | Elle cesse de demander quand… |
|---|---|---|
| Consigne de vanne | au moins une de ses vannes publie `heating = true`, **ou** la pièce est à plus de 0,3 °C sous sa consigne. La seconde condition couvre une vanne qui tarde à publier | aucune vanne ne chauffe **et** la pièce est à 0,1 °C ou moins de sa consigne |
| Sans actionneur (§ 4.5) | la pièce est à plus de 0,3 °C sous sa consigne, ou elle préchauffe | la pièce est à 0,1 °C ou moins de sa consigne |
| Ouverture de vanne | puissance TPI ≥ 10 % | puissance TPI < 5 % |

- Une pièce en **préchauffage** demande : c'est précisément quand il faut de l'eau chaude.
- Une pièce en Off, fenêtre ouverte (Couper) ou en absence réglée sur Off ne demande pas.
- **Hors-gel** : une pièce sous 7 °C demande toujours, quel que soit son mode.
- Une pièce **sans information** (sonde et vannes muettes) ne demande pas. Si **aucune** pièce n'a d'information, la
  demande est forcée : la chaudière, à sa température d'eau, et les vannes, sur leur sonde, se régulent seules. Mieux vaut
  chauffer un peu trop qu'une maison froide.

### 4.2 La règle

- Chaque pièce a un **poids**, 1 par défaut. Une salle de bain qu'on ne veut pas voir relancer la chaudière seule
  prend 0,5.
- **Demande** si la somme des poids des pièces demandeuses atteint le **seuil**, 1 par défaut, soit une pièce entière.
  Elle est aussi déclenchée si une pièce est à plus de 1 °C sous sa consigne, quel que soit son poids.
- **Délais minimaux**, contre les cycles courts qui usent un brûleur :
  - confirmation : la demande doit durer **2 min** avant d'allumer, pour ignorer une vanne qui s'entrouvre un instant ;
  - marche minimale : **10 min** ;
  - arrêt minimal : **10 min** ;
  - ces valeurs sont réglables. Le « hors-gel » passe outre l'arrêt minimal.
- Les vannes ne sont **jamais** commandées par ce module : il lit les thermostats, il ne les pilote pas.

### 4.3 Sortie, selon l'interface retenue au § 3

| Interface | Ce que fait la demande |
|---|---|
| Contact de thermostat d'ambiance (fiche 96, L-1, à la place du Tybox, § 3.4) | un switch (relais) inverseur câblé sur NC, case « contact repos » : relais éteint = contact fermé = demande. Krissvia ou le relais en panne, la chaudière revient **en demande** (§ 3.4) |
| Optolink ou cloud (§ 3.2) | demande → programme « chauffage et eau chaude » ; fin de demande → « eau chaude seule ». Plus tard : la température d'eau de chaudière suit la pièce la plus demandeuse (`Number`, `set_value`) |
| Aucune (température constante, § 3.3) | rien à piloter : le module tourne quand même et publie sa demande. On voit ainsi, avant de câbler quoi que ce soit, combien de fois par jour la chaudière aurait été arrêtée |

### 4.4 Publication

Un sensor objet publié par le cœur, de classe `boiler_demand` : `{"demand": true, "since": …, "reason", "reason_label",
"pending_since", "weight", "threshold", "rooms": [{"id", "name", "weight", "demanding", "reason", "reason_label"}], "output":
"relay" | "setpoint" | "none", "relay", "relay_inverted", "last_order": {"entity_id", "demand", "relay_on", "at", "accepted",
"origin"}}`. Rien n'est déclaré tant que la demande n'a jamais été activée. Il est historisé et a sa carte
au tableau de bord. La décision est une fonction pure (`BoilerDemand.Decide(état précédent, pièces, réglages,
maintenant)`), testée comme `Tpi` et `Preheat`.

### 4.5 Pendant la transition : les pièces sans vanne

Les vannes arrivent radiateur par radiateur. Une pièce sans vanne chauffe dès que la chaudière tourne, mais la demande
de chauffe ne la connaît pas : elle ne compte que les thermostats qui pilotent quelque chose. Une fois le relais posé
(§ 3.4), Krissvia pourrait donc arrêter la chaudière pendant que cette pièce a froid.

- **Tant que peu de pièces ont une vanne** : sortie « Aucune ». Les vannes dosent la chaleur de leur pièce, la
  chaudière reste à température constante (le Tybox réglé haut, ou le pont L-1), et la carte Chaudière mesure déjà ce
  qu'on gagnerait.
- **Ensuite** : chaque pièce sans vanne reçoit une **sonde** (Zigbee) et un **thermostat « sans actionneur »** : il
  calcule sa consigne (planning, absence, fenêtre) et son statut, n'envoie rien, et sa pièce compte dans la demande
  comme les autres (« sous la consigne »). C'est la PR 10 (§ 5), **faite le 20/12/2026 en 1.17.0** : actionneur
  « Sans actionneur (suivi seulement) » dans l'écran du thermostat. Le moteur prend le chemin des vannes, sans vanne :
  planning, absence, fenêtre et préchauffage changent la consigne et le statut, aucun ordre n'est envoyé, la puissance
  reste à 0 et la pente ne s'apprend pas (rien ne dit quand le radiateur chauffe). Quand la vanne arrive, on passe le
  thermostat en « Consigne de vanne » et on la choisit : la pièce garde son planning et son historique.
- **La sortie relais ne s'active** que lorsque toutes les pièces comptent, par une vanne ou par une sonde.

## 5. Découpage en PR

Les PR sont ordonnées de la plus petite à la plus grosse, pour être opérationnel **début janvier en mode « Consigne de
vanne », chaudière à température constante** (§ 3.3). Chacune incrémente `Directory.Build.props` (2ᵉ chiffre, puisque ce sont des
nouveautés) et ajoute son entrée au `CHANGELOG.md`. Les numéros de version suivent l'ordre réel de fusion, y compris
pour le correctif du préchauffage à pleine puissance. Le Pi peut recevoir chacune sans rien changer à son chauffage.

| # | PR | Contenu | Taille | Pour janvier |
|---|---|---|---|---|
| 1 | **Contrat 0.4 : vanne et valeur réglable** | `EntityKind.HeatingValve` et `Number`, `Min`, `Max` et `Step`, trois commandes, trois classes (§ 2.1), `ContractInfo.Version` à 0.4 ; `CommandBus.EtatAttendu` pour la vanne ; `docs/CONTRACT-V0.4.md`. Aucun comportement nouveau | S | oui |
| 2 | **Zigbee2MQTT : la TRV-ZBT** (faite le 12/12/2026 sans vanne réelle ; relevé et mesures en janvier) | `VanneBinding`, liste blanche étendue (§ 2.2), tests sur le `bridge/devices` capté sur une vanne réelle. Mesures sur l'appareil : pas de la consigne, délai de `remote_source_offline`, délai de réponse. Procédure d'installation dans le document : réglages à faire une fois dans Zigbee2MQTT (`smart_temperature_control: ON`, `open_window`, verrouillage, firmware) | S-M | oui |
| 3 | **Réglage « actionneur »** (fait le 12/12/2026) | `Actuator` (`Relay` par défaut, `ValveSetpoint`), `ValveEntityIds`, validation, références (`ClimateEntityReferences`) ; dans l'écran du thermostat, le choix de l'actionneur et la liste des vannes. Le moteur ne pilote pas encore les vannes : statut « Actionneur non pris en charge ». **Test de non-régression** : un thermostat lu sans le champ vaut `Relay`, et tous les tests existants passent sans modification | M | oui |
| 4 | **Moteur : mode « Consigne de vanne »** (fait le 12/12/2026 ; sans inhibiteur pour les vannes, voir § 1.3) | consigne, sonde externe (§ 1.4), mode `heat` et `off`, rattrapage à 3 min, délai de vérification de l'inhibiteur pour les vannes, sonde perdue en régulation dégradée, fenêtre, surconsigne du préchauffage, apprentissage de la pente, instantané (puissance = `heating_duty`, chauffe = une vanne en `heat`), série d'historique `heating`, Auto-TPI masqué. Tests du moteur avec un faux bus, comme les tests actuels | M-L | **oui** |
| 5 | **Demande de chauffe, sans sortie** (faite le 12/12/2026 : écran Chaudière, entité `sensor.chaudiere_demande_de_chauffe` ; carte « Chaudière » au tableau de bord le 12/12/2026, en 1.15.0) | le module du § 4, sa carte, son historique ; sortie `none` | M | utile : il mesure la demande dès les premiers jours |
| 6 | **Demande de chauffe : sortie relais** (faite le 12/12/2026 en 1.16.0, § 3.4 ; la pose attend la photo de la fiche 96, la question 7 et la PR 10) | sortie vers un switch qui remplace le thermostat d'ambiance, le Tybox (§ 3.4). Avec une Vitotronic 100, c'est la seule façon d'arrêter la chaudière quand aucune pièce ne demande : **la plus utile des PR chaudière** | S | janvier ou février |
| 7 | **Plugin chaudière** | optolink-splitter par MQTT (§ 3.4), ou ViCare si un Vitoconnect est déjà là. Lecture d'abord (températures, brûleur, modulation), écriture du programme ensuite. La température d'eau commandée passe plutôt par la PR 11 | L | facultatif, après l'emménagement |
| 8 | **Mode « Ouverture de vanne »** | `ValveOpening`, `Number` des positions dans le plugin, essais préalables sur une vanne (§ 1.3) | M | plus tard, si besoin |
| 9 | **Correction lente de la consigne** | intégrale sur la consigne envoyée, pour une pièce sans sonde Krissvia (§ 1.4) | S | si besoin |
| 10 | **Thermostat « sans actionneur »** (ajoutée et faite le 20/12/2026, en 1.17.0) | `HeatingActuator.None` : consigne, statut et historique d'une pièce sans vanne, à partir de sa sonde ; aucun ordre ; la pièce compte dans la demande de chauffe (§ 4.5) | S | avant d'activer le relais |
| 11 | **Consigne d'eau en 0-10 V** (ajoutée le 20/12/2026, facultative) | sortie de la demande de chauffe vers l'entrée 0-10 V de l'EA1 (§ 3.1) : une loi d'eau calculée par Krissvia (température extérieure ou prévision, pièce la plus demandeuse), sous 1 V hors demande. Matériel : EA1 sur le bus KM, sortie 0-10 V isolée | M | après quelques semaines de mesure |

**Calendrier visé.** PR 1 à 3 avant le 24/12. Le travail sur la PR 2 commence dès qu'une vanne est reçue, sur le
Zigbee2MQTT de la seconde instance ou un Zigbee2MQTT d'essai. PR 4 avant le 31/12. PR 5 dans la première semaine de
janvier. À l'emménagement : vannes appairées, thermostats créés en « Consigne de vanne », chaudière laissée sur sa
propre régulation, eau vers 55 °C, Tybox réglé haut ou retiré avec le pont L-1 remis (§ 3.3). La PR 6 est faite ; sa
pose attend la photo de la fiche 96 (question 4), l'accord du chauffagiste (question 7) et la création des thermostats sans actionneur (PR 10, faite).

**Hors de ce document.** Une **tablette murale** avec une version tablette de Krissvia remplacera, côté usage, le
Tybox retiré. Elle ne fera qu'afficher et commander : la régulation reste sur le serveur, et une tablette éteinte ne
change rien au chauffage. Chantier à part.
