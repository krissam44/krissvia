#!/bin/sh
#
# Installe ou met à jour Krissvia sur le Raspberry Pi, depuis l'archive extraite (docs/DEPLOIEMENT.md).
#
#     tar -xzf krissvia-<version>.tar.gz -C /tmp/krissvia-<version>
#     sudo /tmp/krissvia-<version>/raspberry/installer.sh
#
# Le même script sert aux deux : il est idempotent. Ce qu'il garantit, et pourquoi :
#
#  1. ARRÊT VÉRIFIÉ AVANT DE TOUCHER À QUOI QUE CE SOIT. krissvia.service porte Restart=always : un service qui
#     paraît arrêté peut être revenu dix secondes plus tard, et deux processus sur la même base SQLite, c'est ce
#     qui a corrompu celle de DomoMud le 02/10/2026. On attend que systemd dise « inactive » ET qu'aucun processus
#     de l'utilisateur krissvia (cœur ou plugin) ne reste.
#
#  2. LE PROGRAMME EST REMPLACÉ EN ENTIER, LES DONNÉES JAMAIS. /opt/krissvia/{server,plugins,raspberry} sont
#     supprimés puis recopiés : un fichier retiré d'une version ne traîne pas dans la suivante. Rien de propre
#     à la machine n'y vit — base, clés, données des plugins et widgets sont dans /var/lib/krissvia, les secrets
#     dans /etc/krissvia/krissvia.env.
#
#  3. LE DOSSIER DE LA BASE APPARTIENT À krissvia. SQLite écrit -wal et -shm à côté du fichier : c'est le
#     DOSSIER qui doit être modifiable, pas seulement krissvia.db.

set -eu

UTILISATEUR=krissvia
PROGRAMME=/opt/krissvia
DONNEES=/var/lib/krissvia
SAUVEGARDES=/var/backups/krissvia
CONFIG=/etc/krissvia
DOTNET=/usr/bin/dotnet

SOURCE=$(cd "$(dirname "$0")/.." && pwd)

erreur() { echo "ERREUR : $1" >&2; exit 1; }
info() { echo "→ $1"; }

[ "$(id -u)" -eq 0 ] || erreur "à lancer avec sudo."
[ -f "$SOURCE/server/Krissvia.Server.dll" ] || erreur "$SOURCE/server/Krissvia.Server.dll introuvable : lancer le script depuis l'archive extraite."
[ "$SOURCE" != "$PROGRAMME" ] || erreur "extraire l'archive ailleurs que dans $PROGRAMME (par exemple /tmp/krissvia-<version>)."

# ── Prérequis ─────────────────────────────────────────────────────────────────
[ -x "$DOTNET" ] || erreur "$DOTNET introuvable. Si dotnet est installé ailleurs : sudo ln -s \"\$(command -v dotnet)\" $DOTNET"
"$DOTNET" --list-runtimes | grep -q '^Microsoft.AspNetCore.App 10\.' \
    || erreur "le runtime ASP.NET Core 10 n'est pas installé (dotnet --list-runtimes)."
command -v sqlite3 >/dev/null || echo "ATTENTION : sqlite3 absent, la sauvegarde échouera (sudo apt install sqlite3)."

# ── Utilisateur et dossiers ───────────────────────────────────────────────────
if ! id "$UTILISATEUR" >/dev/null 2>&1; then
    info "Création de l'utilisateur système $UTILISATEUR"
    useradd --system --home-dir "$DONNEES" --no-create-home --shell /usr/sbin/nologin "$UTILISATEUR"
fi

install -d -o root -g root -m 755 "$PROGRAMME"
install -d -o "$UTILISATEUR" -g "$UTILISATEUR" -m 750 "$DONNEES"
install -d -o "$UTILISATEUR" -g "$UTILISATEUR" -m 700 "$SAUVEGARDES"
install -d -o root -g root -m 755 "$CONFIG"

# Une installation déplacée à la main peut avoir laissé des fichiers à root dans le dossier des données ;
# un krissvia.db-shm à root suffit à empêcher le démarrage.
chown -R "$UTILISATEUR:$UTILISATEUR" "$DONNEES"

# ── Arrêt vérifié ─────────────────────────────────────────────────────────────
etait_actif=non
if systemctl is-active --quiet krissvia 2>/dev/null; then
    etait_actif=oui
    info "Arrêt de krissvia"
    systemctl stop krissvia
fi
n=0
while systemctl is-active --quiet krissvia 2>/dev/null || pgrep -u "$UTILISATEUR" >/dev/null 2>&1; do
    n=$((n + 1))
    [ $n -le 30 ] || erreur "krissvia ne s'arrête pas (processus : $(pgrep -u "$UTILISATEUR" -d ' ' || true)). Rien n'a été modifié."
    sleep 1
done

# ── Programme ─────────────────────────────────────────────────────────────────
info "Copie du programme dans $PROGRAMME"
rm -rf "$PROGRAMME/server" "$PROGRAMME/plugins" "$PROGRAMME/raspberry"
cp -R "$SOURCE/server" "$SOURCE/plugins" "$SOURCE/raspberry" "$PROGRAMME/"
chown -R root:root "$PROGRAMME"
chmod -R u=rwX,go=rX "$PROGRAMME"

# Ceinture : l'archive porte déjà le droit d'exécution des plugins C#, mais une archive refaite à la main ne
# l'aurait pas, et le cœur afficherait alors « Permission denied » dans la page Services.
for fiche in "$PROGRAMME"/plugins/*/plugin.json; do
    if [ ! -f "$fiche" ] || grep -q '"runtime"' "$fiche"; then continue; fi
    exe=$(sed -n 's/.*"executable"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$fiche" | head -1)
    if [ -n "$exe" ] && [ -f "$(dirname "$fiche")/$exe" ]; then chmod 755 "$(dirname "$fiche")/$exe"; fi
done

# ── Secrets ───────────────────────────────────────────────────────────────────
if [ ! -f "$CONFIG/krissvia.env" ]; then
    info "Création de $CONFIG/krissvia.env (clé d'API tirée au hasard)"
    cle=$(head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n')
    umask 077
    sed "s/^Api__Key=.*/Api__Key=$cle/" "$SOURCE/raspberry/krissvia.env.exemple" > "$CONFIG/krissvia.env"
    umask 022
fi
chown root:root "$CONFIG/krissvia.env"
chmod 600 "$CONFIG/krissvia.env"

# ── Copie des sauvegardes hors de la machine ──────────────────────────────────
# Une clé dédiée, sans phrase de passe (le timer tourne sans personne), lisible du seul utilisateur krissvia. Elle
# ne sert à rien tant que DISTANT n'est pas réglé dans sauvegarde.env, et ne permet côté destination que de déposer.
if [ ! -f "$CONFIG/sauvegarde.env" ]; then
    install -o root -g root -m 600 "$SOURCE/raspberry/sauvegarde.env.exemple" "$CONFIG/sauvegarde.env"
fi
if [ ! -f "$CONFIG/sauvegarde-distante" ] && command -v ssh-keygen >/dev/null; then
    info "Création de la clé de copie des sauvegardes ($CONFIG/sauvegarde-distante)"
    ssh-keygen -q -t ed25519 -N '' -C "sauvegarde-krissvia@$(hostname)" -f "$CONFIG/sauvegarde-distante"
fi
if [ -f "$CONFIG/sauvegarde-distante" ]; then
    chown "$UTILISATEUR:$UTILISATEUR" "$CONFIG/sauvegarde-distante"
    chmod 600 "$CONFIG/sauvegarde-distante"
    touch "$CONFIG/sauvegarde-distante.hotes"
    chown "$UTILISATEUR:$UTILISATEUR" "$CONFIG/sauvegarde-distante.hotes"
    chmod 644 "$CONFIG/sauvegarde-distante.hotes"
fi
command -v rsync >/dev/null || echo "ATTENTION : rsync absent, la copie hors de la machine échouera (sudo apt install rsync)."

# ── Unités systemd ────────────────────────────────────────────────────────────
info "Installation des unités systemd"
install -m 644 "$SOURCE/raspberry/krissvia.service" /etc/systemd/system/
install -m 644 "$SOURCE/raspberry/sauvegarde-krissvia.service" "$SOURCE/raspberry/sauvegarde-krissvia.timer" /etc/systemd/system/
install -m 755 "$SOURCE/raspberry/sauvegarde-krissvia.sh" /usr/local/bin/
systemctl daemon-reload
systemctl enable --quiet krissvia.service
systemctl enable --quiet --now sauvegarde-krissvia.timer

# ── Plugins Python ────────────────────────────────────────────────────────────
if ls "$PROGRAMME"/plugins/*/plugin.json >/dev/null 2>&1 && grep -lq '"runtime"[[:space:]]*:[[:space:]]*"python"' "$PROGRAMME"/plugins/*/plugin.json; then
    # L'interpréteur que le cœur lancera : celui de krissvia.env s'il y est réglé (environnement virtuel), sinon
    # python3. Vérifier le python3 du système quand les plugins tournent dans un venv donnerait une fausse alerte —
    # c'est le cas sur Ubuntu 24.04, dont le paquet python3-websockets est trop ancien (10.x).
    PYTHON=$(sed -n 's/^PluginHost__Runtimes__python=//p' "$CONFIG/krissvia.env" | tail -n 1)
    PYTHON=${PYTHON:-python3}
    if ! runuser -u "$UTILISATEUR" -- "$PYTHON" -c 'import websockets, sys; sys.exit(int(websockets.__version__.split(".")[0]) < 13)' 2>/dev/null; then
        echo "ATTENTION : $PYTHON ou websockets ≥ 13 manquant pour $UTILISATEUR ; les plugins Python ne démarreront pas"
        echo "            (docs/DEPLOIEMENT.md §4 : python3-websockets sur Debian 13, un environnement virtuel sur Ubuntu 24.04)."
    fi
fi

# ── DomoMud ───────────────────────────────────────────────────────────────────
if systemctl is-active --quiet domomud 2>/dev/null; then
    echo
    echo "ATTENTION : domomud est en service. N'activez dans Krissvia ni thermostat, ni délestage, ni programmation"
    echo "tant qu'il tourne : les deux piloteraient les mêmes radiateurs (docs/DEPLOIEMENT.md §7)."
    echo
fi

# ── Port 80 ───────────────────────────────────────────────────────────────────
# krissvia.service écoute sur le 80 et le 12795. Krissvia est arrêté ici : si le 80 est pris, c'est par un autre
# (DomoMud pendant la bascule), et Kestrel refuserait de démarrer. On ne garde alors que le 12795, par un ajout que
# ce script retire de lui-même dès que le 80 est libre.
AJOUT_PORT=/etc/systemd/system/krissvia.service.d/installer-port.conf
if command -v ss >/dev/null && ss -Hltn 'sport = :80' | grep -q .; then
    mkdir -p "$(dirname "$AJOUT_PORT")"
    cat > "$AJOUT_PORT" <<'FIN'
# Écrit par installer.sh : le port 80 était pris. Retiré à la prochaine installation si le 80 est libre.
[Service]
Environment=ASPNETCORE_URLS=http://0.0.0.0:12795
FIN
    echo "ATTENTION : le port 80 est déjà pris ($(ss -Hltnp 'sport = :80' | grep -o 'users:(("[^"]*' | cut -d'"' -f2 | head -n 1)) ;"
    echo "            Krissvia n'écoute que sur le 12795. Relancer ce script une fois le 80 libéré."
    PORT=12795
elif [ -f "$AJOUT_PORT" ] && grep -q '^# Écrit par installer.sh' "$AJOUT_PORT"; then
    rm -f "$AJOUT_PORT"
    rmdir "$(dirname "$AJOUT_PORT")" 2>/dev/null || true
    PORT=80
else
    PORT=80
fi
systemctl daemon-reload

# ── Démarrage ─────────────────────────────────────────────────────────────────
info "Démarrage de krissvia"
systemctl start krissvia
sleep 3
systemctl is-active --quiet krissvia || erreur "krissvia ne démarre pas : journalctl -u krissvia -n 50 --no-pager"

[ "$etait_actif" = oui ] && quoi="mis à jour" || quoi="installé"
echo
IP=$(hostname -I | awk '{print $1}')
[ "$PORT" = 80 ] && echo "Krissvia $quoi : http://$IP/ (et http://$IP:12795)" || echo "Krissvia $quoi : http://$IP:12795"
echo "Premier démarrage : le lien de création du compte est dans le journal :"
echo "    journalctl -u krissvia --no-pager | grep installation"
