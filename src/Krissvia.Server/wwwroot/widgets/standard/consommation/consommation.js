import { KvWidget, esc, absence } from "../commun.js";

const FR = "fr-FR";
const MOIS = ["janv.", "févr.", "mars", "avr.", "mai", "juin", "juil.", "août", "sept.", "oct.", "nov.", "déc."];
const MOIS_LONG = ["janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre"];
const ONGLETS = [["year", "Année"], ["month", "Mois"], ["day", "Jour"]];
const BLEU = "#3d6fc4";
/** Une période en cours se relit au plus toutes les 5 minutes : l'index change chaque minute, l'heure consolidée toutes les 10. */
const RAFRAICHIR_MS = 5 * 60 * 1000;

/** « 2026-10-01 » du jour local. */
function jourLocal(d = new Date()) {
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
}

/** Décale une date « AAAA-MM-JJ » d'une période (jour, mois au 1ᵉʳ, année au 1ᵉʳ janvier), sans passer par l'heure UTC. */
function decaler(jour, periode, sens) {
    const [a, m, j] = jour.split("-").map(Number);
    const d = periode === "day" ? new Date(a, m - 1, j + sens)
        : periode === "month" ? new Date(a, m - 1 + sens, 1)
        : new Date(a + sens, 0, 1);
    return jourLocal(d);
}

function premierJour(jour, periode) {
    const [a, m] = jour.split("-");
    return periode === "day" ? jour : periode === "month" ? `${a}-${m}-01` : `${a}-01-01`;
}

function libellePeriode(jour, periode) {
    const [a, m, j] = jour.split("-");
    return periode === "day" ? `${j}/${m}/${a}` : periode === "month" ? `${MOIS_LONG[Number(m) - 1]} ${a}` : a;
}

function nombre(v, decimales) {
    return v.toLocaleString(FR, { minimumFractionDigits: decimales, maximumFractionDigits: decimales });
}

/** Un pas d'axe « rond » (1, 2, 2,5, 5 × 10ⁿ) pour environ quatre graduations. */
function pasRond(max) {
    const brut = max / 4;
    const p = Math.pow(10, Math.floor(Math.log10(brut)));
    return [1, 2, 2.5, 5, 10].map(k => k * p).find(k => k >= brut);
}

/**
 * Consommation électrique d'un compteur (un index d'énergie, kWh), en histogramme : les heures d'un jour, les jours
 * d'un mois, les mois d'une année ; en kWh ou en euros au prix du kWh de l'écran Électricité. Lit
 * `GET /api/entities/{id}/energy` par l'hôte (`kv.energy`), ou directement sur un hôte qui ne le connaît pas encore.
 * Cliquer une barre d'année ouvre son mois, une barre de mois son jour.
 */
class KvConsommation extends KvWidget {
    #periode = null;
    #jour = jourLocal();
    #mesure = null;
    #donnees = null;
    #erreur = null;
    #cle = null;
    #lu = 0;
    #demande = 0;
    #observateur = null;
    #racine = null;

    static css = `
        .carte { gap: 8px; padding: 14px 16px; }
        .onglets { display: flex; padding: 3px; border-radius: 999px; background: color-mix(in srgb, var(--kv-text-secondary, #888) 14%, transparent); }
        .onglets button { flex: 1; border: 0; border-radius: 999px; padding: 6px 0; background: transparent; color: var(--kv-text-secondary, #777); font-weight: 600; font-size: .85rem; }
        .onglets button.actif { background: var(--kv-surface, #fff); color: var(--kv-text, #222); box-shadow: 0 1px 4px rgba(0,0,0,.15); }
        .nav { display: flex; align-items: center; gap: 10px; }
        .nav button { width: 34px; height: 34px; border-radius: 50%; border: 0; flex-shrink: 0; font-size: 1.3rem; line-height: 1;
                      background: color-mix(in srgb, var(--kv-text-secondary, #888) 14%, transparent); color: var(--kv-text, #222); }
        .nav button:disabled { opacity: .35; cursor: default; }
        .nav .periode { flex: 1; text-align: center; padding: 7px 0; border-radius: 999px; font-weight: 600; font-size: .95rem;
                        background: color-mix(in srgb, var(--kv-surface, #fff) 75%, transparent); }
        .bascule { align-self: center; display: flex; padding: 2px; border-radius: 999px; background: color-mix(in srgb, var(--kv-text-secondary, #888) 14%, transparent); }
        .bascule button { border: 0; border-radius: 999px; padding: 3px 10px; background: transparent; color: var(--kv-text-secondary, #777); font-size: .75rem; font-weight: 600; }
        .bascule button.actif { background: var(--kv-surface, #fff); color: var(--kv-text, #222); box-shadow: 0 1px 3px rgba(0,0,0,.15); }
        .bascule button:disabled { opacity: .45; cursor: default; }
        .total { text-align: center; }
        .total .l { font-size: .78rem; color: var(--kv-text-secondary, #777); }
        .total .v { font-size: 1.6rem; font-weight: 700; line-height: 1.2; }
        .graphe { flex: 1 1 auto; min-height: 90px; position: relative; }
        .graphe svg { position: absolute; inset: 0; width: 100%; height: 100%; overflow: visible; }
        .graphe .message { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; }
        .graphe text { font-size: 10px; fill: var(--kv-text-secondary, #777); font-family: inherit; }
        .graphe text.fort { font-weight: 700; fill: var(--kv-text, #222); }
        .graphe line.grille { stroke: color-mix(in srgb, var(--kv-text-secondary, #888) 30%, transparent); stroke-dasharray: 4 4; }
        .graphe rect.barre { fill: ${BLEU}; }
        .graphe g.lien { cursor: pointer; }
        .graphe g.colonne:hover rect.barre { fill: color-mix(in srgb, ${BLEU} 75%, #000); }`;

    set settings(v) {
        super.settings = v;
        this.#periode ??= ["day", "month", "year"].includes(v?.periode) ? v.periode : "month";
        this.#mesure ??= v?.mesure === "cout" ? "cout" : "kwh";
    }

    disconnectedCallback() { this.#observateur?.disconnect(); this.#observateur = null; }

    get #periodeCourante() { return this.#periode ?? "month"; }
    get #mesureCourante() { return this.#mesure ?? "kwh"; }

    rendu() {
        const entite = this._entities.compteur;
        if (!entite) return `<div class="carte"><div class="absent">Choisir un compteur dans les réglages de la carte</div></div>`;
        if (entite.unknown) return `<div class="carte">${absence(null, entite)}</div>`;
        this.#charger(entite.entity_id);

        const periode = this.#periodeCourante;
        const d = this.#donnees;
        const prix = d?.price_per_kwh;
        const cout = this.#mesureCourante === "cout" && prix != null;
        const suivantFutur = decaler(premierJour(this.#jour, periode), periode, 1) > jourLocal();
        const total = d?.total_kwh == null ? "—"
            : cout ? `${nombre(d.total_cost, 2)} €` : `${nombre(d.total_kwh, 2)} kWh`;

        return `<div class="carte" title="${esc(entite.name)}">
            <div class="onglets">${ONGLETS.map(([p, l]) => `<button data-periode="${p}" class="${p === periode ? "actif" : ""}">${l}</button>`).join("")}</div>
            <div class="nav">
                <button data-sens="-1" aria-label="Période précédente">‹</button>
                <div class="periode">${esc(libellePeriode(this.#jour, periode))}</div>
                <button data-sens="1" aria-label="Période suivante" ${suivantFutur ? "disabled" : ""}>›</button>
            </div>
            <div class="bascule">
                <button data-mesure="cout" class="${cout ? "actif" : ""}" ${prix == null && d ? `disabled title="Prix du kWh à renseigner dans l'écran Électricité"` : ""}>Coût (€)</button>
                <button data-mesure="kwh" class="${cout ? "" : "actif"}">Consommation (kWh)</button>
            </div>
            <div class="total"><div class="l">${cout ? "Coût total sur la période" : "Consommation totale sur la période"}</div><div class="v">${total}</div></div>
            <div class="graphe">${this.#erreur ? `<div class="message erreur">${esc(this.#erreur)}</div>`
                : !d ? `<div class="message absent">Chargement…</div>` : ""}</div>
        </div>`;
    }

    apresRendu(racine) {
        this.#racine = racine;
        for (const b of racine.querySelectorAll("[data-periode]"))
            b.addEventListener("click", () => this.#changer(b.dataset.periode, this.#jour));
        for (const b of racine.querySelectorAll("[data-sens]"))
            b.addEventListener("click", () => this.#changer(this.#periodeCourante, decaler(premierJour(this.#jour, this.#periodeCourante), this.#periodeCourante, Number(b.dataset.sens))));
        for (const b of racine.querySelectorAll("[data-mesure]"))
            b.addEventListener("click", () => { this.#mesure = b.dataset.mesure; this.planifier(); });

        if (!this.#observateur && typeof ResizeObserver === "function") {
            this.#observateur = new ResizeObserver(() => this.#dessiner());
            this.#observateur.observe(this);
        }
        this.#dessiner();
    }

    /** @param exact vrai pour une barre cliquée : ouvrir exactement ce jour ou ce mois. */
    #changer(periode, jour, exact = false) {
        // Changer d'onglet garde la période affichée : aujourd'hui si elle le contient, sinon son premier jour.
        if (!exact && periode !== this.#periodeCourante) {
            const actuelle = this.#periodeCourante;
            jour = premierJour(jour, actuelle) === premierJour(jourLocal(), actuelle) ? jourLocal() : premierJour(jour, actuelle);
        }
        this.#periode = periode;
        this.#jour = premierJour(jour, periode);
        this.#donnees = null;
        this.#erreur = null;
        this.planifier();
    }

    /** Lit la période affichée si elle a changé, ou si elle est en cours et que la dernière lecture date. */
    #charger(entityId) {
        const periode = this.#periodeCourante;
        const date = premierJour(this.#jour, periode);
        const cle = `${entityId}|${periode}|${date}`;
        const perime = this.#donnees?.current && Date.now() - this.#lu > RAFRAICHIR_MS;
        if (cle === this.#cle && !perime) return;
        this.#cle = cle;
        this.#lu = Date.now();
        const numero = ++this.#demande;
        this.#lire(entityId, periode, date).then(
            d => { if (numero === this.#demande) { this.#donnees = d; this.#erreur = null; this.planifier(); } },
            e => { if (numero === this.#demande) { this.#erreur = String(e?.message ?? e); this.#cle = null; this.planifier(); } });
    }

    async #lire(entityId, periode, date) {
        if (typeof this._kv?.energy === "function") return this._kv.energy("compteur", periode, date);
        const reponse = await fetch(`/api/entities/${encodeURIComponent(entityId)}/energy?period=${periode}&date=${date}`);
        const corps = await reponse.json();
        if (!reponse.ok) throw new Error(corps.error ?? `consommation indisponible (${reponse.status})`);
        return corps;
    }

    /** L'histogramme, à la taille réelle de la carte : un SVG étiré déformerait les textes. */
    #dessiner() {
        const zone = this.#racine?.querySelector(".graphe");
        const d = this.#donnees;
        if (!zone || !d || this.#erreur) return;
        const L = zone.clientWidth, H = zone.clientHeight;
        if (L < 50 || H < 50) return;

        const cout = this.#mesureCourante === "cout" && d.price_per_kwh != null;
        const valeurs = d.buckets.map(b => cout ? b.cost : b.kwh);
        const unite = cout ? "€" : "kWh";
        const max = Math.max(0, ...valeurs.filter(v => v != null));
        const pas = max > 0 ? pasRond(max) : (cout ? 0.5 : 1);
        const haut = Math.max(pas, Math.ceil(max / pas) * pas);
        const decimales = pas < 1 ? 2 : pas % 1 ? 1 : 0;
        const etiquette = v => v === 0 ? `0 ${unite}` : `${nombre(v, decimales)} ${unite}`;

        const gauche = 14 + 6.2 * etiquette(haut).length, droite = 6, hautMarge = 6, basMarge = 22;
        const l = L - gauche - droite, h = H - hautMarge - basMarge;
        const n = d.buckets.length;
        const largeur = l / n;
        const y = v => hautMarge + h - (v / haut) * h;

        const parts = [];
        for (let v = 0; v <= haut + 1e-9; v += pas)
            parts.push(`<line class="grille" x1="${gauche}" x2="${gauche + l}" y1="${y(v)}" y2="${y(v)}"/>`,
                `<text x="${gauche - 6}" y="${y(v) + 3}" text-anchor="end">${etiquette(v)}</text>`);

        // Graduations du bas : toutes les 2 h (un jour), une semaine (un mois), chaque mois (une année) — moins si la place manque.
        const periode = d.period;
        const base = periode === "day" ? 2 : periode === "month" ? 7 : 1;
        const tous = Math.max(base, Math.ceil(46 / largeur / base) * base);
        d.buckets.forEach((b, i) => {
            const x = gauche + i * largeur;
            if (i % tous === 0) {
                const cx = x + largeur / 2;
                parts.push(`<line class="grille" x1="${cx}" x2="${cx}" y1="${hautMarge}" y2="${hautMarge + h}"/>`,
                    `<text x="${cx}" y="${H - 6}" text-anchor="middle" class="${i === 0 && periode === "month" ? "fort" : ""}">${this.#axe(b.start, periode, i)}</text>`);
            }
        });

        const lien = periode !== "day";
        d.buckets.forEach((b, i) => {
            const v = valeurs[i];
            if (v == null) return;
            const marge = Math.min(2, largeur * 0.12);
            const x = gauche + i * largeur + marge, yy = y(v);
            const infobulle = `${this.#infobulle(b.start, periode)} : ${nombre(b.kwh, 2)} kWh${b.cost != null ? ` · ${nombre(b.cost, 2)} €` : ""}`;
            // Toute la colonne porte l'infobulle et le clic : une barre de mois ne fait que quelques pixels de large.
            parts.push(`<g class="colonne${lien ? " lien" : ""}" data-i="${i}"><title>${esc(infobulle)}</title>`
                + `<rect x="${gauche + i * largeur}" y="${hautMarge}" width="${largeur}" height="${h}" fill="transparent"/>`
                + (v > 0 ? `<rect class="barre" x="${x}" y="${yy}" width="${Math.max(1, largeur - 2 * marge)}" height="${hautMarge + h - yy}"/>` : "")
                + `</g>`);
        });

        zone.innerHTML = `<svg viewBox="0 0 ${L} ${H}" width="${L}" height="${H}">${parts.join("")}</svg>`;
        if (lien)
            for (const r of zone.querySelectorAll("g.lien"))
                r.addEventListener("click", () => this.#changer(periode === "year" ? "month" : "day", d.buckets[Number(r.dataset.i)].start.slice(0, 10), true));
    }

    /** Le texte d'une graduation, lu dans l'instant local rendu par le serveur (« 2026-10-08T00:00:00+02:00 »). */
    #axe(debut, periode, i) {
        const mois = Number(debut.slice(5, 7)) - 1;
        if (periode === "day") return `${debut.slice(11, 13)}:00`;
        if (periode === "year") return MOIS[mois];
        return i === 0 ? `${MOIS[mois]} '${debut.slice(2, 4)}` : `${debut.slice(8, 10)} ${MOIS[mois]}`;
    }

    #infobulle(debut, periode) {
        const mois = Number(debut.slice(5, 7)) - 1;
        if (periode === "day") {
            const h = Number(debut.slice(11, 13));
            return `${String(h).padStart(2, "0")}:00 – ${String((h + 1) % 24).padStart(2, "0")}:00`;
        }
        if (periode === "year") return `${MOIS_LONG[mois]} ${debut.slice(0, 4)}`;
        return `${Number(debut.slice(8, 10))} ${MOIS_LONG[mois]}`;
    }
}

customElements.define("kv-consommation", KvConsommation);
