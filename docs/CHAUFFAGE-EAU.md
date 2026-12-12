# Chauffage à eau : vannes thermostatiques et chaudière gaz

> Conception du 12/12/2026, sans code. Objectif : début janvier 2027 (emménagement le 3-4), la seconde instance de
> Krissvia (Proxmox, sa propre base) pilote les radiateurs à eau de la maison par des vannes **SONOFF TRV Gen2**
> (Zigbee2MQTT), puis la chaudière **Viessmann Vitodens 222-W**. Le moteur des thermostats reste le même. Les
> thermostats à relais du Pi (films sous parquet, radiateurs électriques) ne changent pas de comportement : tout ce
> qui suit est un **choix par thermostat**, et le choix par défaut est le comportement actuel.

## 0. Questions à poser avant d'écrire le code

Les réponses changent la partie chaudière (§ 3) et quelques réglages des vannes. Les questions sont classées de la plus
bloquante à la moins bloquante.

**Chaudière**
1. **Plaque signalétique** (sous la chaudière ou derrière la façade) : le **type** exact (B2LA, B2LB, B2LF, B2LH…), le
   numéro de fabrication et l'année. Une photo suffit. Toute la partie chaudière en dépend (§ 3.1).
2. **Régulation** : une photo de l'écran. S'agit-il d'un petit écran noir et blanc avec des touches, d'un écran 3,5"
   ou d'un écran tactile 7" ? La régulation est-elle à température constante ou en fonction de l'extérieur (loi
   d'eau) ? Que fait l'entrée « 96 » si elle est déjà utilisée, et le verrouillage externe bloque-t-il aussi l'eau
   chaude sanitaire (§ 3.2) ?
3. **Sonde extérieure** : y en a-t-il une, raccordée à la chaudière (petit boîtier sur un mur nord) ? La courbe de
   chauffe (pente, parallèle) est-elle réglée ?
4. **Thermostat d'ambiance actuel** : y en a-t-il un (Vitotrol, thermostat filaire, sans fil avec récepteur) ? Si oui,
   où est-il raccordé (bornier, connecteur) ? Un pont est-il posé à la place ?
5. **Vitoconnect ou Wi-Fi intégré** : la chaudière est-elle déjà dans ViCare ? Le vendeur cède-t-il le compte, ou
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

Un nouveau champ de `ThermostatSettings`, `Actuator`, avec trois valeurs :

| Valeur | Libellé | Ce que Krissvia pilote | Quand |
|---|---|---|---|
| `Relay` (**défaut**) | Relais | `SwitchEntityIds` en tout-ou-rien, par cycles TPI de 10 min : **inchangé** | Le Pi, aujourd'hui et demain |
| `ValveSetpoint` | Consigne de vanne | la **consigne** de chaque vanne ; la vanne régule | Janvier 2027 |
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
| Apprentissage de la pente | puissance ≥ 0,9 | condition remplacée : `running_state = heat`, consigne envoyée ≥ ambiante + 1 °C, et chaudière en demande si elle est pilotée (§ 4). Sans cela, une montée chaudière éteinte fausserait la pente | ouverture ≥ 90 % (même règle que le relais) |
| Préchauffage (avance) | inchangé | la consigne à venir est envoyée en avance, avec le même calcul (pente apprise, prévision) | inchangé |
| Préchauffage à pleine puissance (correctif proposé le 12/12, à venir) | 100 % tant que la pièce est à plus de 0,2-0,3 °C sous la consigne à venir | équivalent : **surconsigne**. On envoie consigne à venir + 2 °C (30 °C au plus) tant que la pièce est à plus de 0,3 °C dessous, puis la consigne exacte. Le PID de la vanne ne bride donc pas l'ouverture en approche, et la pente apprise reste mesurée vanne grande ouverte | 100 % d'ouverture, comme le relais |
| Rattrapage | état du relais ≠ ordre, 30 s après | **consigne publiée ≠ consigne envoyée** (ainsi que `system_mode` et le choix de sonde), avec un délai plus long, 3 min : la vanne est un appareil Zigbee en sommeil, elle ne répond pas dans la seconde | ouverture publiée ≠ ouverture envoyée, même délai |
| Auto-TPI | inchangé | **masqué** : il n'y a ni Kp ni Ki à proposer, puisque la vanne régule | retrouve son sens (u = ouverture, λ = 2 h) ; l'ouverture n'étant pas proportionnelle au débit, le R² risque d'être faible. Le service refuse alors de proposer, comme aujourd'hui |
| Sonde perdue (failsafe) | coupure (inhibition) | **régulation dégradée** plutôt que coupure : on cesse d'envoyer la température externe, la vanne passe d'elle-même en `remote_source_offline` sur sa propre sonde et garde la consigne. Couper le chauffage d'une maison en janvier pour une sonde muette ferait plus de dégâts | retour au mode « Consigne de vanne » tant que la sonde manque |
| Fenêtre « Couper » | inhibition → `turn_off` des relais | inhibition → `turn_off` des vannes, traduit en `system_mode: off`. La vanne garde son hors-gel (`frost_protection_temperature`, 5-15 °C) | idem |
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

## 3. La chaudière Vitodens 222-W

Ce qui suit vient des documents Viessmann et des projets cités, lus le 12/12/2026. **[non confirmé]** marque ce que
les sources ne disent pas clairement. Rien ne remplace la plaque signalétique (question 1).

### 3.1 Trois générations, trois façons de faire

« Vitodens 222-W » désigne des chaudières très différentes selon leur **type** :

| Type | Période documentée | Régulation | Interface de service |
|---|---|---|---|
| **B2LA** (3,2-35 kW) | notice FR 12/2012, guide de planification 4/2015 | boîtier **Vitotronic** livré à part, au choix : **100 HC1B** (température constante) ou **200 HO1B** (loi d'eau, sonde extérieure fournie d'après le guide [non confirmé pour tous les colis]) | **Optolink** (port optique sur le boîtier) |
| **B2LF** (2,5-32 kW) | notice DE 8/2023 | module central **HMU**. Le mode se choisit à la mise en service : loi d'eau, constant, ou piloté par la température ambiante. Écran 3,5" noir et blanc | **bus CAN** externe, PlusBus, **Wi-Fi intégré**. Pas d'Optolink |
| **B2LH** (1,9/2,5-32 kW) | notice FR 2/2025 | écran tactile couleur 7" | « Viessmann One Base », Wi-Fi intégré, bus CAN externe |

- Pour reconnaître la génération à l'écran : un boîtier Vitotronic amovible avec port optique, c'est une B2LA ; un écran
  3,5" noir et blanc, une B2LF ; un tactile 7" couleur, une B2LH. Ces deux dernières portent une étiquette avec un QR
  code pour ViCare.
- Aucune source trouvée ne documente de 222-W de type B2LB ou B2LE **[non confirmé]**. Si la plaque en indique un, il
  faut reprendre ce paragraphe.

Sources : [guide de planification B2LA, 2015](https://community.viessmann.de/viessmann/attachments/viessmann/customers-gas/6575/1/Planungsanleitung.pdf),
[notice B2LA (FR)](https://www.manualslib.fr/manual/69494/Viessmann-Vitodens-222-W-B2La.html),
[notice B2LF (DE)](https://community.viessmann.de/viessmann/attachments/viessmann/customers-gas/110985/1/5855203VMA00012_1.pdf),
[prospectus B2LF](https://www.heizman24.de/media/pdf/12/e9/60/VI-Prospekt-222-W-B2LF.pdf),
[notice B2LH (FR)](https://files.izi-by-edf-renov.fr/files/catalogue/produits/notice-installation-chaudiere-Viessmann-Vitodens-222-W.pdf),
[fiche technique B2LH](https://files.izi-by-edf-renov.fr/files/catalogue/produits/fiche-technique-chaudiere-Viessmann-Vitodens-222-W.pdf).

### 3.2 Les options comparées

| Option | B2LA (Vitotronic) | B2LF / B2LH (HMU, One Base) | Pour | Contre |
|---|---|---|---|---|
| **Contact de thermostat d'ambiance, tout-ou-rien** | thermostat Vitotrol 100 : UTA en 230 V, ou UTDB à contact sec ; fiche 230 V « 96 » avec contact sans potentiel, pont L-1 à retirer, d'après la notice B2LA. La borne exacte de l'UTA et son effet sur une HO1B en loi d'eau ne sont pas confirmés **[non confirmé]** | fiche **96**, « entrée configurable 230 V, sans potentiel ». Fonction « thermostat d'ambiance » **seulement** en mode constant ou piloté par l'ambiance. **En loi d'eau**, la même entrée ne sert que de **verrouillage externe** (marche ou blocage) ou de **demande externe**, à température de départ fixe (paramètre 528.0) | local, simple, un relais sec suffit. Le verrouillage externe garde la loi d'eau et coupe quand aucune pièce ne demande : c'est la sortie idéale du § 4 | toucher au bornier, avec l'accord du chauffagiste. On ne sait pas si le verrouillage bloque aussi l'eau chaude sanitaire **[à vérifier dans la notice du type exact]** |
| **Interface locale** | **Optolink** : [vcontrold](https://github.com/openv/vcontrold) (appareil `VScotHO1`, protocole P300 d'après la communauté), [VitoWiFi](https://github.com/bertmelis/VitoWiFi) (ESP32), ou [optolink-splitter](https://github.com/philippoo66/optolink-splitter) : un Pi, une tête optique, du MQTT en lecture et en écriture, et ViCare qui continue de fonctionner à travers lui. [optolink-bridge](https://github.com/kristian/optolink-bridge) ne fait que lire | **CAN** : [open3e](https://github.com/open3e/open3e), qui cite la 222-W dans son journal. Il faut un Pi avec interface CAN à 250 kbit/s, ou un ESP32-S3 avec le micrologiciel open3e-esp32. Lecture des températures de départ et des consignes ; écriture « brute » par identifiant de donnée. Sur le bus interne, le projet déconseille d'écrire. Pas de port optique sur les modèles récents ([témoignage](https://community.home-assistant.io/t/controlling-viessmann-vitodens-gas-heater-boilers-locally-new-models-100-w-200-w-after-2018/644447)) | local, riche : brûleur, modulation, départ, extérieur, consignes et mode ; sans cloud | matériel à fabriquer ou acheter ; projets communautaires sans garantie. La liste des données inscriptibles de la 222-W n'est pas confirmée **[non confirmé]** ; [iobroker.e3oncan](https://www.npmjs.com/package/iobroker.e3oncan) la documente en partie |
| **Cloud ViCare** | passerelle Vitoconnect 100 **OPTO1** (compatible HO1B d'après [Viessmann](https://www.viessmann.de/de/viessmann-apps/vitoconnect-opto-ot2.html)) | **Wi-Fi intégré**, sans passerelle | officiel ; écrit les consignes des programmes et la courbe de chauffe ([liste des fonctions](https://community.viessmann.de/viessmann/attachments/viessmann/dev-viessmann-api/464/1/allFeatures.pdf)) | dépend d'Internet et de Viessmann. **1 450 appels par 24 h** en offre gratuite ([FAQ](https://developer.viessmann-climatesolutions.com/start/faq.html)), 120 par 10 min, et l'application ViCare consomme le même quota ([Home Assistant](https://www.home-assistant.io/integrations/vicare/)). Cela suffit pour quelques changements de mode par heure, pas pour une boucle de régulation |
| **OpenTherm** | non documenté | non mentionné dans les notices B2LF et B2LH | — | Viessmann ne propose la passerelle OT2 qu'aux Vitodens 1xx-W et 050-W ([Viessmann](https://www.viessmann.co.uk/residential/smart-home/viessmann-apps/vitoconnect)). L'existence d'une extension OpenTherm pour la 222-W n'est pas confirmée **[non confirmé]**. **À écarter.** OpenTherm désactiverait de toute façon la loi d'eau de la chaudière |

### 3.3 Démarrer en loi d'eau, sans piloter la chaudière

C'est le **mode de janvier**. La chaudière garde sa propre régulation : courbe de chauffe sur la sonde extérieure,
réduit de nuit si son programme le prévoit, eau chaude sanitaire intacte. Les vannes, pilotées par Krissvia, dosent
la chaleur pièce par pièce.

- **Ce qui marche** : chaque pièce atteint sa consigne. Le planning, l'absence, la fenêtre et le préchauffage
  fonctionnent. Aucun câblage, aucune garantie en jeu.
- **Ce qui coûte** : la chaudière maintient la boucle chaude même quand aucune pièce ne demande. Les pertes restent
  limitées pour une chaudière à condensation qui module et une boucle intérieure. La courbe de chauffe joue
  directement sur ces pertes : une courbe basse (pente 0,8 à 1,2 pour des radiateurs) fait chauffer les vannes plus
  longtemps, mais condenser mieux.
- **Toutes vannes fermées** : sur la B2LF, la pompe ne descend pas sous 60 % pour garantir le débit par la
  **soupape de décharge interne** (notice B2LF). Sur la B2LA, la présence d'un by-pass n'est pas confirmée
  **[non confirmé]** : on garde alors un radiateur sans tête (question 8). Le guide 2015 recommande aussi une bouteille
  de découplage contre les cycles courts dans les maisons à faibles besoins.
- **Mesurer avant de piloter** : la PR 5 (§ 5) fait tourner le module du § 4 sans sortie. Après deux semaines, on sait
  combien d'heures par jour aucune pièce ne demande, donc ce que rapporterait le pilotage de la chaudière.
- La compensation par la température ambiante (`Raumtemperaturaufschaltung`) de la chaudière demande une commande à
  distance Viessmann avec sonde. Elle ne sert pas ici : ce sont les vannes qui tiennent compte de chaque pièce.

### 3.4 Recommandation

1. **Janvier** : loi d'eau, sans pilotage (§ 3.3).
2. **Ensuite**, selon la plaque :
   - **B2LF / B2LH** : relais sec sur la fiche 96 en **verrouillage externe**, piloté par le § 4, si la notice
     confirme que l'eau chaude sanitaire n'est pas bloquée. Puis **open3e** sur le bus CAN externe, en lecture
     d'abord, pour voir le brûleur, la modulation et le départ dans Krissvia.
   - **B2LA (HO1B)** : **optolink-splitter**. Il lit tout, écrit le mode et les consignes du circuit, et garde ViCare.
     Le contact de la fiche 96 vient en complément, si le chauffagiste confirme son effet en loi d'eau.
   - **ViCare** en dernier recours, ou pour un simple affichage : le cloud et le quota s'accordent mal avec le
     principe de Krissvia de rester local.
3. Le plugin chaudière (PR 7) parle MQTT, comme optolink-splitter et open3e. Il publie des `Sensor` (départ, retour,
   extérieur, modulation), un `BinarySensor` (brûleur) et des `Number` (consignes, § 2.1). Il ne référence que
   `Contracts`.

### 3.5 Le débit minimal

Quelle que soit l'option, quand toutes les vannes ferment, l'eau doit encore pouvoir circuler : soupape de décharge
interne de la B2LF, sinon un radiateur sans tête, sinon une soupape différentielle posée par le chauffagiste. Le
module du § 4 ne garantit rien de ce côté-là : il coupe la demande, pas la pompe.

## 4. Le module « Demande de chauffe » : agréger les pièces pour la chaudière

Un module du cœur, `src/Krissvia.Climate/Boiler/`, sur le modèle du délesteur : une fonction pure qui décide, un service
qui la nourrit et l'applique, une entité publiée par le cœur. Sur le Pi, il n'est pas configuré et n'a aucun effet.

### 4.1 La demande d'une pièce

Pour chaque thermostat déclaré « sur la chaudière » (en pratique, ceux qui pilotent des vannes) :

| Actionneur | La pièce demande quand… | Elle cesse de demander quand… |
|---|---|---|
| Consigne de vanne | au moins une de ses vannes publie `heating = true`, **ou** la pièce est à plus de 0,3 °C sous sa consigne. La seconde condition couvre une vanne qui tarde à publier | aucune vanne ne chauffe **et** la pièce est à 0,1 °C ou moins de sa consigne |
| Ouverture de vanne | puissance TPI ≥ 10 % | puissance TPI < 5 % |

- Une pièce en **préchauffage** demande : c'est précisément quand il faut de l'eau chaude.
- Une pièce en Off, fenêtre ouverte (Couper) ou en absence réglée sur Off ne demande pas.
- **Hors-gel** : une pièce sous 7 °C demande toujours, quel que soit son mode.
- Une pièce **sans information** (sonde et vannes muettes) ne demande pas. Si **aucune** pièce n'a d'information, la
  demande est forcée : la chaudière, en loi d'eau, et les vannes, sur leur sonde, se régulent seules. Mieux vaut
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
| Contact (fiche 96 : verrouillage externe ou thermostat d'ambiance) | un switch (relais sec) : `turn_on` = demande. On le câble pour que le relais **au repos** laisse la chaudière libre (pas de verrouillage) : Krissvia ou le relais en panne, elle retombe sur sa loi d'eau |
| Interface locale ou cloud (§ 3.2) | demande → mode chauffage normal du circuit ; fin de demande → mode réduit ou veille, selon ce que la régulation offre. Plus tard : la température de départ suit la pièce la plus demandeuse (`Number`, `set_value`) |
| Aucune (loi d'eau seule, § 3.3) | rien à piloter : le module tourne quand même et publie sa demande. On voit ainsi, avant de câbler quoi que ce soit, combien de fois par jour la chaudière aurait été arrêtée |

### 4.4 Publication

Un sensor objet publié par le cœur, de classe `boiler_demand` : `{"demand": true, "since": …, "rooms": [{"id", "weight",
"demanding", "reason"}], "output": "relay" | "setpoint" | "none", "last_order": …}`. Il est historisé et a sa carte
au tableau de bord. La décision est une fonction pure (`BoilerDemand.Decide(état précédent, pièces, réglages,
maintenant)`), testée comme `Tpi` et `Preheat`.

## 5. Découpage en PR

Les PR sont ordonnées de la plus petite à la plus grosse, pour être opérationnel **début janvier en mode « Consigne de
vanne », chaudière en loi d'eau** (§ 3.3). Chacune incrémente `Directory.Build.props` (2ᵉ chiffre, puisque ce sont des
nouveautés) et ajoute son entrée au `CHANGELOG.md`. Les numéros de version suivent l'ordre réel de fusion, y compris
pour le correctif du préchauffage à pleine puissance. Le Pi peut recevoir chacune sans rien changer à son chauffage.

| # | PR | Contenu | Taille | Pour janvier |
|---|---|---|---|---|
| 1 | **Contrat 0.4 : vanne et valeur réglable** | `EntityKind.HeatingValve` et `Number`, `Min`, `Max` et `Step`, trois commandes, trois classes (§ 2.1), `ContractInfo.Version` à 0.4 ; `CommandBus.EtatAttendu` pour la vanne ; `docs/CONTRACT-V0.4.md`. Aucun comportement nouveau | S | oui |
| 2 | **Zigbee2MQTT : la TRV-ZBT** | `VanneBinding`, liste blanche étendue (§ 2.2), tests sur le `bridge/devices` capté sur une vanne réelle. Mesures sur l'appareil : pas de la consigne, délai de `remote_source_offline`, délai de réponse. Procédure d'installation dans le document : réglages à faire une fois dans Zigbee2MQTT (`smart_temperature_control: ON`, `open_window`, verrouillage, firmware) | S-M | oui |
| 3 | **Réglage « actionneur »** | `Actuator` (`Relay` par défaut, `ValveSetpoint`), `ValveEntityIds`, validation, références (`ClimateEntityReferences`) ; dans l'écran du thermostat, le choix de l'actionneur et la liste des vannes. Le moteur ne pilote pas encore les vannes : statut « Actionneur non pris en charge ». **Test de non-régression** : un thermostat lu sans le champ vaut `Relay`, et tous les tests existants passent sans modification | M | oui |
| 4 | **Moteur : mode « Consigne de vanne »** | consigne, sonde externe (§ 1.4), mode `heat` et `off`, rattrapage à 3 min, délai de vérification de l'inhibiteur pour les vannes, sonde perdue en régulation dégradée, fenêtre, surconsigne du préchauffage, apprentissage de la pente, instantané (puissance = `heating_duty`, chauffe = une vanne en `heat`), série d'historique `heating`, Auto-TPI masqué. Tests du moteur avec un faux bus, comme les tests actuels | M-L | **oui** |
| 5 | **Demande de chauffe, sans sortie** | le module du § 4, sa carte, son historique ; sortie `none` | M | utile : il mesure la demande dès les premiers jours |
| 6 | **Demande de chauffe : sortie relais** | sortie vers un switch, après réponse aux questions 1 à 4 et 7 et si le contact existe (§ 3.2) | S | janvier ou février |
| 7 | **Plugin chaudière** | selon le § 3.4 : interface locale (préférée) ou ViCare. Lecture d'abord (températures, brûleur, modulation), écriture du mode ensuite | L | après l'emménagement |
| 8 | **Mode « Ouverture de vanne »** | `ValveOpening`, `Number` des positions dans le plugin, essais préalables sur une vanne (§ 1.3) | M | plus tard, si besoin |
| 9 | **Correction lente de la consigne** | intégrale sur la consigne envoyée, pour une pièce sans sonde Krissvia (§ 1.4) | S | si besoin |

**Calendrier visé.** PR 1 à 3 avant le 24/12. Le travail sur la PR 2 commence dès qu'une vanne est reçue, sur le
Zigbee2MQTT de la seconde instance ou un Zigbee2MQTT d'essai. PR 4 avant le 31/12. PR 5 dans la première semaine de
janvier. À l'emménagement : vannes appairées, thermostats créés en « Consigne de vanne », chaudière laissée sur sa
propre régulation. Les PR 6 et 7 attendent les réponses du § 0.
