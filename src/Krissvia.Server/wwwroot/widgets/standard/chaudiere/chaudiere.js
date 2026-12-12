import { KvWidget, esc, nombre, absence, icone } from "../commun.js";

const FLAMME = "#ff7043", GRIS = "#78909c", ORANGE = "#ffa726";

/** « 14:32 » aujourd'hui, « 11/12 14:32 » un autre jour. */
function heure(instant) {
    if (!instant) return "";
    const d = new Date(instant);
    const h = d.toLocaleTimeString("fr-FR", { hour: "2-digit", minute: "2-digit" });
    return d.toDateString() === new Date().toDateString() ? h : `${d.toLocaleDateString("fr-FR", { day: "2-digit", month: "2-digit" })} ${h}`;
}

/**
 * Demande de chauffe de la chaudière (docs/CHAUFFAGE-EAU.md § 4.4) : en demande ou au repos, depuis quand et pourquoi,
 * le poids des pièces qui demandent face au seuil, et la liste des pièces. Tout vient de l'entité publiée par le cœur :
 * la carte ne décide rien. Avec une sortie relais, son pied dit le dernier ordre donné à la chaudière.
 */
class KvChaudiere extends KvWidget {
    static historique = "chaudiere";
    static css = `
        .entete { display: flex; align-items: center; gap: 8px; margin-bottom: 6px; }
        .entete .nom { font-weight: 600; font-size: .9rem; flex: 1; }
        .entete .ms { font-size: 1.4rem; }
        .badge { padding: 2px 8px; border-radius: 6px; font-size: .68rem; font-weight: 700; white-space: nowrap; }
        .raison { font-size: .85rem; }
        .jauge { height: 6px; border-radius: 3px; margin-top: 6px; background: color-mix(in srgb, var(--kv-text-secondary, #888) 20%, transparent); overflow: hidden; }
        .jauge > div { height: 100%; border-radius: 3px; transition: width .4s; }
        .pieces { display: flex; flex-direction: column; gap: 4px; margin-top: 8px; overflow: hidden; }
        .piece-l { display: flex; align-items: center; gap: 8px; font-size: .8rem; white-space: nowrap; overflow: hidden; }
        .piece-l .n { flex: 0 1 auto; min-width: 3em; overflow: hidden; text-overflow: ellipsis; }
        .point { width: 8px; height: 8px; border-radius: 50%; flex-shrink: 0; }
        /* La raison cède la place avant le nom de la pièce. */
        .piece-l .r { flex: 0 1000 auto; min-width: 0; margin-left: auto; font-size: .7rem; color: var(--kv-text-secondary, #777); overflow: hidden; text-overflow: ellipsis; }
        .attente { color: ${ORANGE}; }
        .refus { color: var(--kv-error, #d33); }`;

    /** Le pied d'une chaudière commandée par relais : le dernier ordre, ou son refus. */
    relais(ordre) {
        if (!ordre) return `<div class="detail bas">Relais : aucun ordre depuis le démarrage.</div>`;
        if (!ordre.accepted) return `<div class="detail bas refus">Relais : ordre refusé à ${heure(ordre.at)}, renvoyé toutes les 30 s.</div>`;
        const rattrape = String(ordre.origin ?? "").endsWith(":rattrapage") ? " (rattrapé)" : "";
        return `<div class="detail bas">Relais : ${ordre.demand ? "chaudière en marche" : "chaudière arrêtée"} à ${heure(ordre.at)}${rattrape}.</div>`;
    }

    rendu() {
        const entite = this._entities.chaudiere;
        const etat = this._states.chaudiere;
        const v = etat?.value && typeof etat.value === "object" ? etat.value : {};
        const manque = absence(etat, entite);
        const demande = !manque && v.demand === true;

        const [libelle, couleur] = manque ? ["", GRIS] : demande ? ["DEMANDE", FLAMME] : ["REPOS", GRIS];
        const badge = libelle ? `<span class="badge" style="background:${couleur}22;color:${couleur};border:1px solid ${couleur}44">${libelle}</span>` : "";
        const entete = `<div class="entete">${icone("local_fire_department", `color:${couleur}`)}<div class="nom">Chaudière</div>${badge}</div>`;
        if (manque) return `<div class="carte">${entete}${manque}</div>`;

        const raison = `<div class="raison">${esc(v.reason_label ?? "")}${v.since ? ` <span class="detail">depuis ${heure(v.since)}</span>` : ""}</div>`;
        // L'état ne bascule qu'après confirmation, et pas avant le temps minimal de marche ou d'arrêt.
        const attente = v.pending_since
            ? `<div class="detail attente">${demande ? "Arrêt" : "Demande"} en confirmation depuis ${heure(v.pending_since)}</div>` : "";

        const seuil = Number(v.threshold) || 0;
        const poids = Number(v.weight) || 0;
        const part = seuil > 0 ? Math.min(1, poids / seuil) : 0;
        const jauge = seuil > 0
            ? `<div class="detail">Poids des pièces : ${nombre(poids, 2)} / ${nombre(seuil, 2)}</div>
               <div class="jauge"><div style="width:${part * 100}%;background:${poids >= seuil ? FLAMME : ORANGE}"></div></div>` : "";

        const pieces = Array.isArray(v.rooms) ? v.rooms : [];
        // Les pièces qui demandent d'abord : ce sont elles qui expliquent l'état.
        const liste = pieces.length === 0
            ? `<div class="detail">Aucune pièce choisie : réglez la chaudière.</div>`
            : [...pieces].sort((a, b) => (b.demanding === true) - (a.demanding === true)).map(p => `
                <div class="piece-l" title="${esc(p.reason_label ?? "")}">
                    <span class="point" style="background:${p.demanding ? FLAMME : GRIS}"></span>
                    <span class="n">${esc(p.name ?? p.id)}</span>
                    <span class="r">${esc(p.reason_label ?? "")}</span>
                </div>`).join("");

        const sortie = v.output === "relay" ? this.relais(v.last_order)
            : `<div class="detail bas">Mesure seule : aucune sortie vers la chaudière.</div>`;
        const cadre = demande ? `box-shadow: inset 0 0 0 1px ${FLAMME}55, 0 4px 20px ${FLAMME}22;` : "";
        return `<div class="carte" style="border-radius:12px;${cadre}">${entete}${raison}${attente}${jauge}<div class="pieces">${liste}</div>${sortie}</div>`;
    }
}

customElements.define("kv-chaudiere", KvChaudiere);
