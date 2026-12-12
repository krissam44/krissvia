# API publique

> Contrat 3 de l'architecture, en cours : thermostats et délestage. JSON en snake_case, énumérations en texte :
> le même format que la configuration enregistrée en base.

## Accès

Toute l'API (`/api/…`) exige l'en-tête `X-Api-Key`, comparé en temps constant à `Api:Key`
(`appsettings.Local.json` ou variable d'environnement `Api__Key`, jamais un fichier versionné).
Sans clé configurée, l'API n'est ouverte qu'en développement ; en production elle répond **503**
plutôt que de s'ouvrir à tout le réseau.

Une session ouverte dans l'interface d'administration (cookie `krissvia`) vaut la clé : les écrans appellent
l'API sans la connaître. Le cookie est `SameSite=Lax`, donc un autre site ne peut pas le faire partir avec un
`POST`.

## Routes

| Méthode | Route | Corps | Effet |
|---|---|---|---|
| GET | `/api/thermostats` | | Liste : `settings` + `state` (statut, consigne, température, puissance, motifs d'inhibition…) |
| GET | `/api/thermostats/{id}` | | Un thermostat |
| PUT | `/api/thermostats/{id}` | réglages (voir ci-dessous) | Crée ou remplace ; l'identifiant vient de l'URL |
| DELETE | `/api/thermostats/{id}` | | Supprime ; ses coupures (fenêtre, sonde) sont levées |
| POST | `/api/thermostats/{id}/mode` | `{"mode": "comfort"}` | Choisit un mode : **suspend le planning** et efface la consigne ajustée |
| POST | `/api/thermostats/{id}/target` | `{"temperature": 19.5}` ou `null` | Ajuste la consigne (5 à 30 °C) ; `null` revient à celle du mode. Refusée en mode `off` (Off est ferme : choisir d'abord un mode) |
| POST | `/api/thermostats/{id}/schedule` | `{"active": true}` | Active ou suspend le planning |
| PUT | `/api/thermostats/{id}/schedule` | `{"days": {…}, "default_mode": "eco"}` | Remplace le planning **seul** : mode, activation et consigne ajustée restent tels quels. Refuse un créneau de durée nulle ou hors de 00:00–23:59 |

Modes : `off`, `frost_protection`, `eco`, `comfort2`, `comfort1`, `comfort`. Choisir un mode efface la consigne
ajustée : pour chauffer à 24 °C, `mode` **puis** `target`.

Dans `state`, `status` peut valoir `coasting` (inertie) : la pièce dépasse la consigne de plus de
`coasting_high` (1 °C) et le moteur la laisse redescendre jusqu'à consigne + `coasting_low` avant de reprendre.
Erreurs : **400** avec `{"error": "…"}` lisible tel quel, **404** pour un thermostat inconnu.

## Créer un thermostat

Seuls la sonde et les radiateurs sont obligatoires ; le reste prend les valeurs de DomoMud
(confort 20 °C, éco 16,5 °C, hors-gel 7 °C, cycle 600 s, failsafe 60 min…).

```json
{
  "name": "Chambre RdC",
  "temperature_entity_id": "sensor.sonde_chbre_rdc_onenuo_temperature",
  "switch_entity_ids": ["switch.radiateur_chambre_rdc"],
  "manual_mode": "eco"
}
```

Chaque entité est vérifiée au registre **avec sa famille** (sonde = `sensor`, radiateur = `switch`,
vanne = `heating_valve`, ouverture = `binary_sensor`) : un thermostat qui vise un appareil inexistant est refusé à la saisie.

`actuator` dit ce que pilote le thermostat : `relay` (par défaut, et pour tout thermostat enregistré avant ce champ)
avec `switch_entity_ids`, ou `valve_setpoint` avec `valve_entity_ids` (têtes thermostatiques, `docs/CHAUFFAGE-EAU.md`).
L'autre liste doit être vide. Avec des vannes, le moteur leur envoie la consigne et la température de la pièce ; dans
l'état, `power` est la part de chauffe publiée par les vannes sur l'heure, `heating` vrai dès qu'une vanne chauffe.
`unsupported_actuator` reste réservé à un actionneur que la version en place ne connaît pas.

Planning : `"schedule_active": true` et

```json
"schedule": {
  "default_mode": "eco",
  "days": {
    "monday": [ { "start": "06:00:00", "end": "08:30:00", "mode": "comfort" } ],
    "saturday": [ { "start": "22:00:00", "end": "07:00:00", "mode": "comfort2" } ]
  }
}
```

Une fin à `00:00:00` veut dire minuit du soir ; une fin avant le début fait un créneau de nuit, du soir de son jour
**jusqu'au lendemain matin** (lundi 22:00 → 06:00 couvre la nuit du lundi au mardi). DomoMud comprenait le soir et
le matin du même jour : à convertir à l'import.

## Délestage

Un seul document de configuration par installation.

| Méthode | Route | Effet |
|---|---|---|
| GET | `/api/load-shedding` | `configuration`, `status` (puissance lue, seuils, équipements délestés, coupures non confirmées), `load_error` |
| PUT | `/api/load-shedding` | Remplace la configuration ; vérifiée, enregistrée, appliquée aussitôt |

```json
{
  "enabled": true,
  "subscription_kva": 6,
  "alert_percent": 80,
  "restore_percent": 70,
  "sources": [
    { "name": "Linky", "power_entity_id": "sensor.linky_apparent_power", "power_quality": "apparent" },
    { "name": "Pince", "power_entity_id": "sensor.pince_maison_apparent_power_0", "power_quality": "apparent" },
    { "name": "Somme", "kind": "equipment_sum" }
  ],
  "devices": [
    { "id": "cumulus", "name": "Chauffe-eau", "priority": 1, "nominal_power": 2000,
      "restore_delay_seconds": 120, "switch_entity_ids": ["switch.cumulus"] },
    { "id": "chambre_rdc", "priority": 5, "nominal_power": 1500,
      "switch_entity_ids": ["switch.radiateur_chambre_rdc"], "thermostat_id": "chambre_rdc" }
  ]
}
```

- Seuils déduits de l'abonnement : 6 kVA à 80 / 70 % donnent 4 800 / 4 200 VA.
- **Sources par ordre de préférence** : chaque tick prend la première dont la mesure a moins de 10 s
  (`max_reading_age_seconds`) ; `status.active_source` dit laquelle, et le journal note chaque bascule. Une
  source unique qui se tait laisserait le délesteur sans décision : la protection disparaîtrait en silence.
- Une source est `entity` (Linky en VA, `power_quality: "apparent"` ; pince en W, `"active"`, majorée de
  `active_to_apparent_factor`, 1,10 par défaut) ou `equipment_sum` : la somme des switches allumés dont la puissance
  est déclarée dans les Entités (ou la mesure de leur appareil), sans liste à tenir.
- Priorité 1 = délesté en premier. Un équipement lié à un thermostat (`thermostat_id`) est coupé par
  inhibition : consigne et mode intacts, reprise avec la consigne du moment.
- Toute coupure est vérifiée (état publié après l'ordre, 5 s) ; non confirmée, elle ne compte pas comme
  économie, l'équipement suivant est délesté, et elle est retentée toutes les 2 s.
- Aucune source fraîche : aucune décision, `status.source_unavailable` à `true` — jamais « 0 VA ».

Le Linky arrive par le plugin téléinfo (`plugins/Krissvia.Plugin.Teleinfo`), la pince Shelly par le plugin
Shelly (`plugins/Krissvia.Plugin.Shelly`), qui publie la **puissance apparente** (`…_apparent_power`, en VA) :
à prendre en `apparent`, sans majoration. Relevé du 15/10/2026 : 339 W pour 737 VA — la majoration de 10 % de la
puissance active aurait donné la moitié de la réalité.

## Programmations des équipements

Allumer ou éteindre des switches (prises, chauffe-eau…) selon un planning hebdomadaire, avec les mêmes règles de
créneaux que les thermostats (un créneau de nuit finit le lendemain matin).

| Méthode | Route | Effet |
|---|---|---|
| GET | `/api/schedules` | Liste : `settings` + `state` (`desired`, `applied`, `next_change`) |
| PUT | `/api/schedules/{id}` | Crée ou remplace ; l'identifiant vient de l'URL |
| DELETE | `/api/schedules/{id}` | Supprime ; les équipements restent dans l'état où ils sont |

```json
{
  "name": "Chauffe-eau heures creuses",
  "enabled": true,
  "switch_entity_ids": ["switch.cumulus"],
  "default_on": false,
  "days": { "monday": [ { "start": "22:00:00", "end": "06:00:00", "on": true } ] }
}
```

- La programmation n'agit qu'aux **changements** de créneau : un allumage à la main tient jusqu'au suivant. Au
  démarrage, et après toute modification, l'état attendu est appliqué une fois. Chaque ordre est vérifié et renvoyé
  tant qu'il n'est pas confirmé.
- Un switch n'a qu'un pilote : refusé s'il est le radiateur d'un thermostat ou s'il appartient déjà à une autre
  programmation. (Limite connue : l'enregistrement d'un thermostat ne vérifie pas encore l'inverse.)
- Avec le délestage : une programmation ne rallume jamais un équipement délesté, et le rétablissement remet l'état
  qu'elle veut à ce moment-là — un chauffe-eau dont le créneau s'est terminé pendant le délestage reste éteint.


## Alarme

`/api/alarm` : état, journal, réglages, et armement ou désarmement **par code** (`{"code": "1234"}` dans le corps).
Code faux **403**, clavier bloqué après trois codes faux **429** (`Retry-After`), armement refusé (porte ouverte,
capteur muet) **409** avec la liste. La clé d'API ne suffit pas à désarmer. Détail : `ALARME.md` §6.

## Sondes

`GET /api/sensors` : ce que montre l'écran Sondes, calculé par le cœur (`SensorOverview`) — `rooms` (pièce, `average`
sur les seules sondes à jour, ou **null** s'il n'y en a aucune ; `active`, `total`, `unreliable` = écartées) et `sensors`
(`entity_id`, `name`, `room`, `temperature`, `humidity` et `battery` de l'appareil, `measured_at`, `health` : `ok`,
`stale`, `offline`, `never_received`), plus `stale_after_minutes` (60). Un client affiche ces valeurs, il ne refait pas la
règle. Lecture seule.

## Détecteurs

`GET /api/detectors` : les capteurs d'ouverture et les détecteurs de mouvement (`binary_sensor` de classe `opening` ou
`occupancy`), pour la page Alarme de l'appli mobile — `detectors`, triés par pièce puis ouvertures avant mouvements :
`entity_id`, `name`, `room` (null : sans pièce), `type` (`opening` ou `motion`), `active` (ouvert, mouvement détecté ;
**null** quand l'état ne se lit pas — ni « fermé » ni « calme »), `since` (dernier changement d'état), `health` (`ok`,
`offline`, `never_received`), `battery` de l'appareil et `monitored` (surveillé par l'alarme). Pas de règle « muet » :
un contact ne publie qu'au changement d'état. Lecture seule.

## Actionneurs

`GET /api/actuators` : ce que montre l'écran Actionneurs — `rooms` (`room`, null pour « sans pièce »), chacune avec ses
`actuators` : `entity_id`, `name`, `usage` (celui de l'écran Entités), `on` (**null** : jamais publié), `available`,
`driven_by` (le thermostat qui le pilote), `scheduled_by` (la programmation), `shed` (coupé par le délesteur) et
`controllable` (joignable et pas le radiateur d'un thermostat). Les ordres passent par
`POST /api/entities/{id}/commands` (`turn_on` / `turn_off`, vérifiés). Lecture seule.

## Énergie

`GET /api/energy?days=7` (1 à 30) : les compteurs de l'écran Électricité, calculés d'après l'historique —
`price` (€/kWh, **null** s'il n'est pas renseigné : aucun coût n'est donné), et `meters` : `name`, `index_entity_id`,
`power` et `power_unit` (W, ou VA pour un Linky), `voltage`, `today_kwh` (index maintenant − index à minuit local),
`today_cost`, `days` du plus ancien au plus récent (`day`, `kwh`, `cost`, `peak_power` ; **null** = pas de mesure,
pas zéro), `today_power` : la puissance de minuit à maintenant par cases de 5 min (`at`, `mean`, `min`, `max` ;
`mean` **null** = case sans mesure ; liste vide sans entité de puissance). Même calcul que les cartes de l'écran
(`LectureCompteur`). Lecture seule.

`GET /api/energy/export.xlsx` : la même consommation, de tous les compteurs et depuis leur premier relevé, en classeur
Excel (bouton « Exporter (Excel) » de l'écran Électricité). Feuille **Jours** : une ligne par compteur et par jour
(compteur, date, jour de la semaine, semaine ISO, mois, kWh, coût, puissance max, remarque « en cours » ou « sans
mesure ») ; feuille **Semaines** : une ligne par compteur et par semaine du lundi au dimanche (année et numéro ISO, du,
au, jours mesurés, kWh, moyenne par jour mesuré, coût, remarque). Format « long » pour qu'un tableau croisé dynamique
s'en fasse directement ; nombres et dates sont de vraies valeurs, un jour sans mesure a sa ligne avec une case vide
(pas zéro). Écrit sans bibliothèque (`XlsxWorkbook`).

`GET /api/entities/{id}/energy?period=day|month|year&date=AAAA-MM-JJ` : la consommation d'**un** index d'énergie
(capteur de classe `energy`, sinon 400), barre par barre — les heures du jour, les jours du mois ou les mois de
l'année qui contiennent `date` (aujourd'hui par défaut), en heure locale. Rend `period`, `date` (premier jour de la
période), `from`, `to`, `current` (la période contient maintenant), `price_per_kwh` (**null** sans prix),
`total_kwh`, `total_cost` et `buckets` : `start` (avec son décalage, « 2026-10-08T00:00:00+02:00 »), `kwh`, `cost`
— **null** = barre sans mesure ou à venir, pas zéro. Un jour de changement d'heure a 23 ou 25 barres. Même calcul
que les jours de l'écran Électricité (`EnergyPeriods`, à partir de `EnergyDays`). Widget « Consommation électrique »,
par `kv.energy(slot, period, date)`.

## Supervision

`GET /api/supervision` : le dernier contrôle (chaque point surveillé, en panne ou non, depuis quand, alerte partie ou
non) et toutes les alertes en cours. Détail : `SUPERVISION.md` §4.

## Entités et flux en direct

Ce dont un tableau de bord ou un widget a besoin (WIDGETS.md §8) : les entités, leur dernier état, les ordres.

| Méthode | Route | Corps | Effet |
|---|---|---|---|
| GET | `/api/version` | | `{"version": "1.0.0", "commit": "edc186d3e1e4…", "label": "1.0.0 · edc186d"}` : ce qui tourne, et le commit dont c'est construit (aussi dans le menu ⋮). `commit` est null pour un binaire construit hors d'un dépôt git |
| GET | `/api/entities` | | Toutes les entités : registre, pièce, dernier état |
| GET | `/api/entities/{id}` | | Une entité ; **404** si inconnue |
| DELETE | `/api/entities/{id}` | | Supprime une entité **manquante** : **204** ; **409** `{ "used_by": [...] }` si quelque chose la vise encore ; **400** si son plugin la déclare encore ; **404** si inconnue |
| GET | `/api/entities/{id}/history` | `?from=&to=&field=&resolution=raw\|hour` | Courbe : points bruts (3 jours au plus) ou heures consolidées ; `field` pour un objet (thermostat : `temperature`, `target`, `power`, `outdoor_temperature`…). Voir HISTORIQUE.md §4 |
| POST | `/api/entities/{id}/commands` | `{"command": "turn_on", "args": {…}, "source": "widget:jauge-cuve"}` | Ordre **vérifié** : `{"outcome": "accepted", "verification": "confirmed"}`, et `detail` en cas d'échec |
| GET (WebSocket) | `/api/live` | | Flux en direct ; `?entities=a,b` restreint aux entités nommées |

```json
{
  "entity_id": "switch.cave_chauffe_eau", "name": "Chauffe-eau", "kind": "switch",
  "commands": ["turn_on", "turn_off"], "room": "Cave",
  "enabled": true, "missing": false, "integration_id": "zigbee2mqtt",
  "state": { "value": true, "available": true, "measured_at": "2026-10-16T07:08:38+00:00" }
}
```

- Les champs vides (`room`, `unit`, `device_class`…) sont omis, sauf `state`, qui vaut **null** si l'entité n'a jamais publié : ce n'est pas zéro. `available: false` : plugin arrêté ou
  appareil injoignable, la valeur est la dernière connue.
- Un ordre est refusé (**400**) si l'entité ne l'a pas déclaré. `outcome` : `accepted`, `failed`, `unreachable` ;
  `verification` : `confirmed` (l'état a suivi), `not_confirmed` (accepté, mais rien constaté dans les 10 s),
  `not_applicable` (bascule, luminosité…), `not_sent`. Un widget n'affiche pas « allumé » parce qu'il a cliqué : il
  attend l'état, qui arrive par le flux. `source` (minuscules, chiffres, `:_.-`) signe l'ordre au journal :
  `api:widget:jauge-cuve`.
- Une entité désactivée refuse les ordres (sauf ceux de sécurité du cœur).

**Thermostats** : chaque thermostat est aussi l'entité `climate.{nom}` (intégration `coeur.thermostats`).
`extra` porte `modes` (`[{"id": "comfort", "label": "Confort"}, …]`, à afficher tels quels), `min_target`,
`max_target`, `target_step`, `radiators` (radiateurs et vannes) et `configuration` (chemin de l'écran de réglage, `/thermostats/{id}`) ;
l'état est un objet : `temperature`, `humidity` (si l'appareil de la sonde en mesure une), `outdoor_temperature`
(mesurée), `outdoor_forecast` (moyenne prévue sur 2 h quand l'anticipation météo est active, voir PLUGINS-PYTHON.md §7),
`target`, `target_adjusted`, `mode`, `schedule_active`, `heating`, `power` (part de chauffe du cycle TPI, 0 à 1),
`cycle_seconds`, `coasting_high` et `coasting_low` (seuils d'inertie, en °C au-dessus de la consigne),
`window_open`, `status` et `status_label` (« Chauffe », « Préchauffage », « Inertie », « Délesté »…, calculé par le cœur : à
afficher tel quel), `next_change` (`{"at": "2026-10-22T18:00:00", "mode": "comfort", "label": "Confort"}`, heure
locale, prochaine bascule du planning dans les 24 h ; `null` planning arrêté ou absence en cours). Ordres : `set_mode` `{"mode": "eco"}` (suspend le planning), `set_schedule`
`{"active": true}` (reprend ou suspend le planning), `set_target` `{"temperature": 19.5}` ou `null`, et
`adjust_target` `{"delta": 0.5}`, appliqué par le serveur à la consigne réellement suivie — deux « + » rapides
font +1 °C, là où deux `set_target` calculés par l'écran repartiraient de la même valeur. Ces ordres n'ont pas
d'état à vérifier (`not_applicable`) : le nouvel état arrive par le flux. Un refus porte son motif dans `detail`
(« thermostat arrêté (mode off)… »).

**Délesteur** : publié par le cœur comme l'entité `sensor` de classe `load_shedding` (intégration `coeur.delestage`).
Valeur : `enabled`, `power` (VA lus), `source`, `source_unavailable`, `subscription_va`, `alert_threshold`,
`restore_threshold`, `shedding`, `shed` et `unconfirmed` (`[{"id", "name"}]`), `devices`. Pas d'ordre : il se règle dans
son écran (et `/api/load-shedding`).

**Demande de chauffe** : publiée par le cœur, une fois activée, comme l'entité `sensor` de classe `boiler_demand`
(intégration `coeur.chaudiere`, `sensor.chaudiere_demande_de_chauffe`). Valeur : `demand`, `since`, `reason`,
`reason_label`, `pending_since`, `weight`, `threshold`, `rooms`, `output` (`none` ou `relay`), `relay`, `relay_inverted`,
`last_order` (`CHAUFFAGE-EAU.md` § 4.4). Pas d'ordre : elle se règle dans l'écran Chaudière. Ses ordres au relais
portent l'origine `chaudiere` dans le journal.

**Flux** (`/api/live`, WebSocket) : à la connexion, `{"type": "entities", "entities": […]}` ; puis
`{"type": "states", "states": {"switch.cave_chauffe_eau": {…état…}}}` à chaque changement, et de nouveau
`entities` quand le registre change (entité ajoutée, renommée, désactivée). Les changements sont regroupés : un
client lent reçoit l'état le plus récent, une seule fois, jamais une file de retard. Le client n'envoie rien. Une
connexion venue d'une page d'un autre site (en-tête `Origin` différent) est refusée (**403**) : sinon cette page
ouvrirait le flux avec le cookie de session.

## Widgets et tableau de bord

| Méthode | Route | Corps | Effet |
|---|---|---|---|
| GET | `/api/widgets` | | Catalogue : `widgets` (manifeste, `script_url`, `origin` = `standard`, `local` ou `blazor`, et `blazor` = nom du composant pour un widget Blazor) et `errors` (widgets écartés, avec leur raison) |
| POST | `/api/widgets` | archive `.zip` (`Content-Type: application/zip`) | Installe ou met à jour un widget local : **201** `{ "id" }`, **400** avec la raison du refus (WIDGETS.md §14) |
| DELETE | `/api/widgets/{id}` | | Retire un widget local : **204**, **404** s'il n'y en a pas (un standard ou un widget de plugin ne se retire pas) |
| GET | `/api/dashboards` | | Les pages, dans l'ordre (une page `principal` vide si rien n'est enregistré) |
| GET | `/api/dashboards/{id}` | | Une page ; **404** si inconnue |
| PUT | `/api/dashboards/{id}` | une page (voir ci-dessous) | Crée ou remplace ; l'identifiant vient de l'URL |
| DELETE | `/api/dashboards/{id}` | | Supprime ; jamais la dernière page (**400**) |

```json
{
  "name": "Confort", "order": 0,
  "sections": [
    { "id": "thermo", "title": "Thermostats", "collapsed": false, "cols": 12,
      "cards": [ { "id": "a1", "widget": "thermostat", "entities": { "thermostat": "climate.salon" }, "cols": 6 } ] }
  ]
}
```

Une carte **suit son entité** quand elle n'a pas de `widget` : `{"id": "a2", "entity": "sensor.salon"}` prend le
widget choisi pour l'entité (champ `widget` du registre, réglé dans l'écran Entités) ou le plus précis, et lie seule
les entités du même appareil. Avec `widget`, ce sont ses `entities` qui comptent (WIDGETS.md §12).

Identifiant de page : minuscules, chiffres et `-`. Une carte est unique dans sa page (pas seulement dans sa
section). `cols` (1 à 24, en 24ᵉ d'un grand écran : 6 = quatre cartes par ligne, 3 = huit) et `rows` (1 à 4, par demi-ligne : `1.5`) sont
facultatifs : sans eux, la taille du manifeste. La réponse porte `"grid": 24`, le nombre de colonnes dans lequel
`cols` est compté. À l'envoi, `grid` est facultatif (les largeurs sont alors en 24ᵉ) ; `"grid": 12` dit qu'elles sont
en douzièmes, comme avant le 29/10/2026 : la page est convertie (largeurs doublées, de 1 à 12 seulement). Toute autre
valeur est refusée. Un widget ou une
entité disparus ne bloquent pas l'enregistrement : la carte affiche le widget « valeur » et un bandeau.
Une **section** peut avoir une `color` (`#RRGGBB`, absente = sans fond : l'écran en peint une teinte légère derrière
ses cartes), et un `cols` (1 à 24, absent = toute la ligne) : deux sections de 12 se partagent une
ligne sur grand écran. Ses cartes gardent les colonnes de la page ; une carte plus large que la section en prend la largeur.
