# Journal des versions

La version est dans `Directory.Build.props`. Elle s'affiche dans le menu ⋮ et donne son nom à l'archive de
`deploy/publier.ps1`. Chaque PR l'incrémente et ajoute ici son entrée : le 2ᵉ chiffre pour une nouveauté, le 3ᵉ pour
une correction ou un ajustement d'un écran existant (`docs/DEPLOIEMENT.md` § 6). L'appli mobile a sa propre version.

## 1.17.0 — 20/12/2026

**Thermostats : actionneur « Sans actionneur (suivi seulement) »**
- Pour une pièce dont le radiateur n'a pas encore de vanne : le thermostat calcule sa consigne (planning, absence,
  fenêtre, préchauffage) et son statut à partir de sa sonde, sans rien piloter, et sa pièce compte dans la demande de
  chauffe (« sous la consigne ») comme les autres. Choix dans l'écran du thermostat, onglet Général.
- Les thermostats à relais et à vannes ne changent pas.

## 1.16.3 — 20/12/2026

**Chauffage à eau** (documentation, aucun changement de comportement)
- `docs/CHAUFFAGE-EAU.md` mis à jour d'après la notice de montage de la chaudière (raccordements électriques) : le
  thermostat d'ambiance se raccorde sur la fiche 96, bornes L et 1, par un contact sans potentiel ; l'extension EA1
  accepte une consigne de température d'eau en 0-10 V.
- Le Tybox filaire sera retiré : le relais de Krissvia, à contact inverseur câblé sur NC, prend seul sa place, pour
  qu'une panne laisse la chaudière chauffer. Le verrouillage externe est écarté (il couperait l'eau chaude sanitaire).
- Montage retenu au tableau : un Shelly Pro 1 commande un relais modulaire Finder 22.23 (1 NO + 1 NC), dont le
  contact NC va sur la chaudière ; « Power on default » sur Off et « Auto off » à 60 min sur le Shelly.
- Ajouts : les économies estimées, les pièces sans vanne pendant la transition, et deux PR à venir (thermostat « sans
  actionneur », consigne d'eau en 0-10 V).

## 1.16.2 — 12/12/2026

**Thermostats** (régulation)
- Le préchauffage chauffe à pleine puissance jusqu'à 0,3 °C de la consigne visée, puis rend la main au TPI. L'avance
  se calcule avec la pente apprise à pleine puissance, mais le TPI modulait dès que l'écart passait sous 1,4 °C
  environ (Kp 0,6) : du 08 au 12/12, la pièce arrivait au créneau 0,2 à 0,7 °C trop froide dans 16 cas sur 18, et le
  Salon n'atteignait 19 °C qu'entre 6 h 30 et 9 h pour un créneau à 5 h. Le temps passé à pleine puissance ne
  nourrit pas l'intégrale.
- Ce correctif tournait déjà sur le Pi, publié depuis un poste non validé sous le numéro 1.9.1 (numéro pris ensuite
  par la conception du chauffage à eau) : il entre ici dans le dépôt.

## 1.16.1 — 12/12/2026

**Chauffage à eau**
- Quand Krissvia commande la chaudière par son relais, une pièce à vannes n'apprend sa vitesse de chauffe que
  chaudière en demande : une vanne ouverte sur de l'eau froide ne fausse plus la pente du préchauffage. Sans relais,
  rien ne change, et les thermostats électriques ne sont pas concernés.

## 1.16.0 — 12/12/2026

**Chauffage à eau**
- La demande de chauffe peut **commander la chaudière** par un relais posé à la place du thermostat d'ambiance
  (Vitotrol 100) : la chaudière s'arrête quand aucune pièce ne demande. Écran Chaudière, « Sortie vers la chaudière » :
  le relais (un interrupteur à contact sec), et « câblé sur le contact repos » pour le câblage sûr, où un relais éteint
  ou en panne laisse la chaudière en demande. Cinquième étape du chauffage à eau (`docs/CHAUFFAGE-EAU.md`, PR 6).
- Ordre seulement sur changement. Un ordre refusé est renvoyé 30 s plus tard, et un relais qui n'a pas suivi est
  rattrapé. Au démarrage, une pièce froide n'arrête pas la chaudière le temps de la confirmation.
- Retirer la sortie, changer de relais ou désactiver la demande remet d'abord l'ancien relais en demande : la
  chaudière reprend sa propre régulation au lieu de rester arrêtée.
- L'écran, l'entité et la carte Chaudière disent le dernier ordre donné au relais, et son refus éventuel. Le relais
  figure parmi les entités vérifiées par la supervision.
- Aucun effet sans réglage : la sortie vaut « aucune » par défaut, et rien ne change sur le Pi. Le câblage attend
  le type de thermostat installé et l'accord du chauffagiste (questions 4 et 7).

## 1.15.0 — 12/12/2026

**Tableau de bord**
- Nouvelle carte **Chaudière** (widget `chaudiere`) pour la demande de chauffe : DEMANDE ou REPOS, la raison et depuis
  quand, un changement en cours de confirmation, le poids des pièces qui demandent face au seuil, et chaque pièce avec
  sa raison (celles qui demandent en tête). Elle rappelle que la demande ne commande encore rien.
- Un clic sur la carte ouvre son historique : la part du temps où la chaudière était en demande.
- « Proposer » ajoute une section Chaudière, juste après les thermostats, dès que la demande de chauffe existe. Tant
  qu'elle n'est pas activée, il n'y a ni entité ni carte : rien ne change sur le Pi.

## 1.14.0 — 12/12/2026

**Chauffage à eau**
- Nouvel écran **Chaudière** : la **demande de chauffe** additionne les pièces qui ont besoin d'eau chaude (une vanne
  qui chauffe, une pièce sous sa consigne, un préchauffage), avec un poids par pièce et un seuil. Une pièce à plus de
  1 °C sous sa consigne ou sous le hors-gel déclenche seule ; si aucune pièce ne répond, la demande est forcée.
  Confirmation de 2 min, marche et arrêt minimaux de 10 min contre les cycles courts. Quatrième étape du chauffage à
  eau (`docs/CHAUFFAGE-EAU.md`, PR 5).
- Elle ne commande rien encore : elle est publiée en entité (`sensor.chaudiere_demande_de_chauffe`, classe
  `boiler_demand`) et historisée, pour voir dès janvier combien de fois la chaudière aurait pu s'arrêter.
- Désactivée par défaut : sans réglage, elle ne calcule rien et ne déclare aucune entité. Seule l'entrée « Chaudière »
  apparaît dans le menu, masquable dans sa personnalisation.

## 1.13.0 — 12/12/2026

**Thermostats**
- Le mode **Consigne de vanne** fonctionne : le thermostat envoie à ses têtes thermostatiques le mode (marche, arrêt),
  la consigne alignée sur le pas de la vanne et la température de la pièce, et la vanne régule. Troisième étape du
  chauffage à eau (`docs/CHAUFFAGE-EAU.md`, PR 4), écrite sans vanne réelle.
- Économie de piles : rien n'est réécrit tant que rien ne change ; la température de la pièce part au changement de
  0,1 °C et toutes les 10 min. Une vanne réglée à la main, ou repassée sur son planning, est remise d'aplomb 3 min
  après le dernier ordre ; un ordre refusé est renvoyé après 30 s.
- Fenêtre ouverte « Couper » et mode Arrêt : la vanne passe à l'arrêt (elle garde son hors-gel). Sonde muette : pas
  de coupure, la vanne régule sur sa propre sonde jusqu'au retour de celle de la pièce. Le délestage ne touche pas les
  vannes.
- Préchauffage : la consigne à venir part en avance, 2 °C au-dessus tant que la pièce en est loin. La pente s'apprend
  quand une vanne chauffe avec une consigne nettement au-dessus de la pièce.
- La chauffe et la puissance affichées viennent des vannes. L'Auto-TPI refuse de proposer un réglage pour un thermostat
  à vannes.
- Le registre garde les bornes et le pas déclarés par un plugin (contrat 0.4).
- **Thermostats à relais inchangés** : leur chemin dans le moteur n'a pas bougé, et un test vérifie qu'un thermostat à
  relais reçoit exactement les mêmes ordres, avec ou sans thermostat à vannes à côté.

## 1.12.0 — 12/12/2026

**Thermostats**
- Nouveau réglage **Actionneur** dans l'onglet Général : « Relais » (par défaut) ou « Consigne de vanne », avec la
  liste des têtes thermostatiques à piloter ensemble. Les thermostats existants restent à relais, sans rien changer.
  Deuxième étape du chauffage à eau (`docs/CHAUFFAGE-EAU.md`, PR 3).
- Le moteur ne pilote pas encore les vannes : un thermostat à vannes montre la pièce et sa consigne, ne commande rien
  et s'affiche « Vannes pas encore pilotées ». Passer un thermostat des relais aux vannes lève ses coupures (fenêtre,
  sonde muette) : ses anciens radiateurs ne restent pas bloqués.
- Avec des vannes, l'onglet Régulation masque l'Auto-TPI et prévient que coefficients, cycle et inertie ne servent
  qu'aux relais.
- API : `actuator` et `valve_entity_ids` ; la supervision des références connaît les vannes.

## 1.11.0 — 12/12/2026

**Plugins**
- Zigbee2MQTT : une tête thermostatique qui a une consigne modifiable et un mode « heat » / « off » devient une
  **vanne pilotée par consigne** (`heating_valve`, contrat 0.4) : consigne, mode, chauffe en cours, sonde de la tête et
  sonde utilisée. Ordres : marche, arrêt, consigne (refusée hors bornes ou hors du pas), température externe (la sonde
  de la pièce, qui remplace celle de la tête). Première étape vers les vannes SONOFF TRV Gen2 (TRV-ZBT) de la maison
  (`docs/CHAUFFAGE-EAU.md`, PR 2) ; préparé sans vanne réelle, à vérifier à l'installation en janvier.
- Deux nouvelles mesures : `heat_percentage_hour` (part de chauffe sur l'heure) et `open_window_detected` (fenêtre
  déduite par la tête, classe à part pour que l'alarme ne la prenne pas pour un contact).
- La sonde d'une tête thermostatique garde son identifiant. Aucun thermostat ne pilote encore de vanne.

## 1.10.1 — 12/12/2026

**Thermostats**
- Documentation (`docs/CHAUFFAGE-EAU.md`, § 3) : la chaudière de la maison est identifiée, Vitodens 222-W **B2LB**
  26 kW à régulation **Vitotronic 100** (température d'eau constante, pas de loi d'eau, interface Optolink). Démarrage
  à température constante ; la voie recommandée pour arrêter la chaudière quand aucune pièce ne demande est un relais
  commandé par Krissvia à la place du thermostat Vitotrol 100. Questions et découpage en PR mis à jour.

## 1.10.0 — 12/12/2026

**Plugins**
- Contrat plugin ↔ cœur **0.4** (`docs/CONTRACT-V0.4.md`), première étape du chauffage à eau (`docs/CHAUFFAGE-EAU.md`,
  PR 1) : deux nouveaux types d'entité, la **tête thermostatique** pilotée par consigne (`heating_valve` : consigne,
  mode, chauffe, sonde ; commandes `turn_on`, `turn_off`, `set_temperature`, `set_external_temperature`) et la
  **valeur réglable** (`number`, commande `set_value`), avec des bornes facultatives `min`, `max` et `step`, et trois
  classes (`valve_position`, `heating_duty`, `window_detected`).
- Un ordre vérifié sur une tête thermostatique est confirmé par son mode (marche, arrêt) ou par sa consigne publiée.
- Les plugins 0.2 et 0.3 restent acceptés. Aucun plugin ne publie encore ces entités et rien ne change au chauffage.

## 1.9.1 — 12/12/2026

**Thermostats**
- Documentation (`docs/CHAUFFAGE-EAU.md`) : conception du chauffage à eau pour la maison (vannes SONOFF TRV Gen2,
  chaudière Viessmann Vitodens 222-W). Questions à poser, ce que la vanne expose réellement dans Zigbee2MQTT,
  réglage « actionneur » par thermostat (Relais par défaut, inchangé), ajouts au contrat, options de pilotage de la
  chaudière, module de demande de chauffe et découpage en PR. Aucun changement de comportement.

## 1.9.0 — 09/12/2026

**Tableau de bord**
- Nouveau widget **Consommation électrique** : l'histogramme d'un compteur (index d'énergie en kWh), choisi dans les
  réglages de la carte. Onglets Année / Mois / Jour, ‹ › pour changer de période, bascule Coût (€) / Consommation
  (kWh) au prix de l'écran Électricité, total de la période. Une barre de l'année ouvre son mois, une barre du mois son
  jour ; une barre sans mesure reste vide (pas « 0 »). La période en cours se relit toutes les 5 minutes.
- Ce widget ne s'impose à aucune carte existante : il se choisit sur la carte (roue dentée) ou dans l'écran Entités.
  Le manifeste d'un widget accepte pour cela `"automatic": false` (WIDGETS.md §3).

**API**
- `GET /api/entities/{id}/energy?period=day|month|year&date=AAAA-MM-JJ` : la consommation d'un index par heure, par
  jour ou par mois, en kWh et en euros (API.md, § Énergie) ; côté widget, `kv.energy(slot, period, date)`.

## 1.8.2 — 07/12/2026

**Déploiement**
- Krissvia écoute sur le port 80 : `http://<ip-du-pi>/` suffit. Le 12795 reste ouvert pour l'appli mobile et les
  favoris déjà réglés. Si le 80 est pris à l'installation (DomoMud encore en service), l'installateur prévient et
  ne garde que le 12795 jusqu'à l'installation suivante.

**Thermostats**
- Un nouveau thermostat démarre avec Kint à 0,05 (au lieu de 0,02), la valeur recommandée depuis la 1.8.1. Les
  thermostats existants gardent la leur.
- Configuration : les textes d'aide du terme intégral suivent (Kint 0,05 et limite 10 recommandés ; ils disaient
  encore 0,02 et « 2 par défaut »).

## 1.8.1 — 07/12/2026

**Thermostats** (régulation)
- L'intégrale corrige enfin l'écart que laissent le proportionnel et l'anticipation extérieure : elle n'est plus
  divisée par deux à chaque dixième de degré au-dessus de la consigne (seulement au-delà de 0,5 °C, au prorata du
  temps), et elle ne s'accumule plus pendant une saturation (pièce froide à 100 %, pièce chaude à 0 %), ce qui évite
  le dépassement après une montée. Sa borne par défaut passe de 2 à 10 °C·h (avec Kint = 0,02, elle plafonnait à 4 %
  de puissance, sous le minimum de marche). Les thermostats existants gardent leurs réglages : pour en profiter, régler
  Kint à 0,05 et la borne à 10 dans leur configuration.
- En inertie, l'intégrale se dissipe de 20 % par cycle au prorata du temps (elle perdait 20 % toutes les 10 s).
- Le préchauffage engagé tient jusqu'au créneau : il ne s'interrompt plus quand la pièce monte plus vite que prévu,
  ce qui faisait retomber la consigne en Éco puis repartir le préchauffage.

## 1.8.0 — 07/12/2026

**Bandeau**
- Puissance instantanée en haut de chaque page (« Puissance instantanée : 3 945 W », un éclair sur mobile), relue
  toutes les 2 s ; un clic ouvre la page Électricité. Le compteur affiché se choisit dans cette page (« Puissance du
  bandeau ») : le premier compteur par défaut, un autre, ou rien.
- Les personnes de la maison en avatars (homme ou femme), en couleur si présentes, en gris si parties, en gris avec
  un « ? » si on ne sait pas (appareil injoignable). L'infobulle dit depuis quand ; un clic ouvre la page Absence.

**Absence**
- Carte « Personnes » : nom, avatar et appareils de chacun (son smartphone, suivi par la Livebox). Présente dès
  qu'un de ses appareils l'est ; partie seulement quand tous le sont. `GET /api/absence` donne aussi leur état.

## 1.7.1 — 07/12/2026

**Thermostats**
- Un radiateur dont l'état réel contredit l'ordre du thermostat reçoit à nouveau l'ordre, 30 s après le précédent :
  coupé par un autre système, ordre perdu en route ou relais redémarré, il ne reste plus éteint pendant que l'écran
  affiche « Chauffe » (à pleine puissance, le thermostat ne renvoyait jamais l'ordre). Dans l'autre sens, un radiateur
  rallumé à la main pendant l'arrêt est recoupé. Chaque renvoi est signé `thermostat:<id>:rattrapage` dans le journal.

**Divers**
- Paquets NuGet à jour (MudBlazor 9.14, Microsoft.Extensions 10.0.13, Test.Sdk 18.11).
- Automatismes : cartes plus compactes.

## 1.7.0 — 29/11/2026

**Sauvegarde**
- Copie hors de la machine : après chaque sauvegarde saine, l'archive part par rsync vers une autre machine (la VM
  de la maison pour le Pi de l'appartement). La clé dédiée ne peut qu'y déposer, ni relire ni effacer. Réglage dans
  `/etc/krissvia/sauvegarde.env`, clé créée par `installer.sh` ; rien ne change tant que la destination n'est pas
  réglée. Mode d'emploi et restauration à blanc : `docs/DEPLOIEMENT.md` § 8.

**Supervision**
- Famille « Sauvegarde » : alerte si la dernière sauvegarde a plus de 12 h (timer arrêté, machine éteinte), ou si
  la copie hors de la machine n'a jamais réussi ou est en retard. Réglable dans la page Supervision.

## 1.6.1 — 28/11/2026

**Électricité**
- Le bouton « Exporter (Excel) » est aligné sur la case du prix du kWh (il se centrait sur le champ et son texte
  d'aide, donc trop bas).

## 1.6.0 — 28/11/2026

**Électricité**
- Bouton « Exporter (Excel) » : un classeur `.xlsx` avec tous les compteurs depuis leur premier relevé, une feuille
  « Jours » (date, jour de la semaine, semaine, mois, kWh, coût, puissance max) et une feuille « Semaines » (du lundi
  au dimanche, jours mesurés, kWh, moyenne par jour, coût). Une ligne par compteur et par jour (ou semaine) : un
  tableau croisé dynamique s'en fait directement. Le jour et la semaine en cours sont marqués, un jour sans mesure
  reste vide plutôt que zéro. Aussi par l'API : `GET /api/energy/export.xlsx`.

## 1.5.0 — 27/11/2026

**Tableau de bord**
- Mode édition : une carte se déplace vers une autre page (menu « Déplacer vers une autre page » de la carte, ou
  « Vers … » dans son menu compact) : à la fin de la section choisie, ou dans une section « Cartes déplacées » créée
  sur une page vide. Elle garde son widget, ses liens, sa taille et son nom ; « Enregistrer » valide, « Annuler » la
  ramène.

## 1.4.1 — 27/11/2026

**Matter**
- Documentation (`docs/MATTER.md`) : plugin vérifié avec une vraie prise SONOFF Orb Socket (appairage, marche/arrêt,
  quatre mesures) ; unité systemd du serveur Matter telle qu'installée sur le Pi ; où trouver le code dans eWeLink
  (« Activer le mode d'appairage », pas « Partager ») ; carte conseillée « Compteur d'énergie ».

## 1.4.0 — 21/11/2026

**Services**
- Listes de réglages : « Copier » sous une liste, « Coller » sous la même liste d'un autre élément la remplace (après
  confirmation si elle n'est pas vide) — la page perso d'une platine, ses liaisons, passe à une autre en deux clics.

## 1.3.1 — 21/11/2026

**Services**
- Fenêtre d'une ligne de réglages qui contient elle-même des listes (une platine) plus large ; dans les tableaux de
  réglages, le n° de ligne, les nombres (n° d'objet…) et les boutons ne prennent que leur place.

## 1.3.0 — 21/11/2026

**OpenHasp**
- Page perso : une valeur « Si oui » / « Si non » (et « Si inconnu ») selon l'état d'une entité vraie ou fausse, qui
  peut aussi changer l'image d'un `img` (`src`) ou une couleur (`text_color`, `bg_color`) : une porte ouverte ou
  fermée, une lampe allumée ou éteinte.

## 1.2.2 — 21/11/2026

**Électricité**
- Graphiques plus hauts ; tableaux par jour et par semaine sur fond teinté (bleu, violet) ; colonne « Moyenne / jour »
  dans le tableau des semaines, sur les jours mesurés (#141).

## 1.2.1 — 21/11/2026

**Électricité**
- Un onglet par compteur au lieu de cartes empilées ; les tableaux par jour et par semaine prennent la hauteur de la
  fenêtre (#139).

## 1.2.0 — 20/11/2026

**Électricité**
- Tableau jour par jour depuis le premier relevé du compteur, et non plus sur 30 jours ; à côté, un tableau par semaine
  (du lundi au dimanche, numéro ISO) avec la consommation et le coût (#137).

## 1.1.0 — 20/11/2026

Tout ce qui a été fusionné depuis l'affichage de la version (#69), soit les PR #70 à #135.

**Chauffage et confort**
- Fenêtre ouverte : délais réglés sous le capteur, et repli Éco ou hors-gel au choix (#130).
- Plusieurs capteurs d'ouverture par thermostat, pour une baie à deux vantaux (#131).
- Widget « Thermostat (cadran) » puis retouches de la roue (#85, #86).

**Automatismes**
- Création et réglage dans une fenêtre à onglets (#79).
- Déclencheur « lever ou coucher du soleil » avec décalage (#126).
- Journal durable des exécutions sur 90 jours, avec l'heure réelle de chaque action (#127, #129).

**Supervision et alertes**
- Écran Supervision lisible : pastilles par famille et onglets (#134).
- Notification ntfy quand l'IP publique change (#132).
- « Depuis » calculé sur le dernier changement d'état (`changed_at`) (#125).

**Tableau de bord et widgets**
- Widgets personnalisés installés depuis l'interface (#73).
- Grille de 24 colonnes, hauteur par demi-ligne, sections côte à côte et colorées (#74, #75, #91, #96, #99).
- Fenêtres déplaçables (#81), confirmations dans la carte (#102), corrections d'affichage (#95, #120, #124, #128).

**Entités, historique, électricité**
- Entités : colonne Valeur au choix, suppression d'une entité disparue, entités désactivées masquées, nom qui suit le plugin (#78, #80, #82, #93, #105).
- Usage « Disjoncteur » (#122).
- Courbes d'historique sur 6 h, 24 h, 7 j et 30 j (#83).
- Écran Électricité : puissance du jour et consommation sur 30 jours (#84).

**Plugins**
- Nouveaux plugins : MQTT Discovery pour ESPHome, avec les entités MQTT génériques (#87, #103) ; Imprimantes IPP, avec les pièces en SNMP (#97, #98) ; Matter (#133).
- Raspberry : services, mémoire, swap et seuils d'alerte (#121, #123).
- Proxmox : carte du nœud et disque des machines (#77).
- openHASP : page perso en JSONL, Repeindre et Redémarrer une platine, écran façon DomoMud (#70, #88, #100).
- Fiche d'un service et réglages : mise en page, réglages non enregistrés signalés, saisie d'un entier corrigée (#76, #101, #104, #106).
- Journal des plugins dans journalctl (#92).

**Socle**
- Broker MQTT commun et pastille MQTT (#72, #89).
- SQLite en `synchronous = FULL` sur chaque connexion (#71).
- Délai propre pour la dernière écriture à l'arrêt (#107).

**Appli mobile** (versions mobiles à part, 0.2)
- Écrans Thermostats, Sondes, Radiateurs, Prises, Alarme et Énergie, avec les API `/api/sensors`, `/api/actuators` et `/api/energy` (#108 à #113).
- Plusieurs lieux dans une seule appli (#117).
- APK signé (#115).
- Présence, puis ouvertures et détecteurs, sous l'alarme, avec `/api/detectors` (#116, #135).

**Documentation**
- Familles et classes des widgets dans WIDGETS.md (#94).
- Corrections diverses (#90, #114, #118, #119).

## 1.0.0

Version par défaut du SDK .NET, jamais incrémentée jusqu'ici : tout ce qui précède #70.
