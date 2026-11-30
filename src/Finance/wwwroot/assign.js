/* What Buchungen, Kategorien, Regeln, Händler and Sammlungen share (PAGES.md "Milestones 3 and 4"): the person's categories in memory (one call), the round marks
 * (the merchant's picture, else the category's symbol on its colour, else the initial), the category chip, and the dialogs that choose or make a category.
 * The category picker is a STOPGAP until the base has its own category picker (asked of the base: SendMessage to main, 2026-11-30); replace it then (CODE-07). */
import { t } from '/base/i18n.js';
import { h, icon, api, openDialog, field, formValues, toast } from '/base/base.js';
import { avatar } from '/base/parts.js';
import { send } from '/lib.js';

/** The symbols a category, a merchant or a collection may carry: the same list as the server's (CategoryDefaults.Symbols); a test compares the two. */
export const SYMBOLS = ['cart', 'fork', 'coffee', 'flame', 'drop', 'wifi', 'car', 'fuel', 'plug', 'parking', 'bus', 'plane', 'bag', 'shirt', 'pill', 'heart', 'paw', 'child', 'school', 'ticket',
  'bank', 'receipt', 'gift', 'piggy', 'coins', 'debt', 'briefcase', 'arrows', 'refund', 'tag', 'home', 'shield', 'refresh', 'play', 'cloud', 'activity', 'globe', 'eye', 'bookmark', 'wallet',
  'card', 'safe', 'chart', 'house-loan', 'star', 'bolt', 'folder', 'bell', 'key', 'sun', 'moon'];

/* ---------- the categories in memory ---------- */

/** All categories of the person: `get`, `name`, `path` ("Essen › Bäckerei"), `color` and `icon` (the category's own, else its parent's up to the root), `children`, the roots. */
export function buildCategories(items) {
  const byId = new Map(items.map((c) => [c.id, c]));
  const kids = new Map();
  for (const c of items) { const key = c.parentId || ''; if (!kids.has(key)) kids.set(key, []); kids.get(key).push(c); }
  const inherited = (id, field) => {
    for (let c = byId.get(id), i = 0; c && i < 6; c = byId.get(c.parentId), i++) if (c[field] !== undefined && c[field] !== null) return c[field];
    return undefined;
  };
  const cats = {
    items, byId, roots: kids.get('') || [],
    get: (id) => byId.get(id),
    children: (id) => kids.get(id) || [],
    name: (id) => (byId.get(id) ? byId.get(id).name : ''),
    color: (id) => inherited(id, 'color'),
    icon: (id) => inherited(id, 'icon'),
    path(id) { const names = []; for (let c = byId.get(id), i = 0; c && i < 6; c = byId.get(c.parentId), i++) names.unshift(c.name); return names.join(' › '); },
    /** The category and everything below it. */
    subtree(id) { const out = []; const walk = (x) => { out.push(x); for (const k of cats.children(x)) walk(k.id); }; walk(id); return out; },
    /** Every category that is not archived, as a flat list in the order of the tree. */
    flat() { const out = []; const walk = (c, depth) => { if (!c.archivedAt) out.push({ ...c, depth }); for (const k of cats.children(c.id)) walk(k, depth + 1); }; for (const r of cats.roots) walk(r, 0); return out; },
  };
  return cats;
}

export async function loadCategories() { return buildCategories((await api('GET', '/api/categories')).items); }

/** The merchants as a booking's row needs them (one small call), by id. */
export async function loadMerchants() {
  const { items } = await api('GET', '/api/merchants?lite=true');
  return new Map(items.map((m) => [m.id, m]));
}

/** Replaces the children of an element; a part that is not there (null) is left out, where replaceChildren would write the word "null". */
export const fill = (el, ...kids) => el.replaceChildren(...kids.flat().filter(Boolean));

/* ---------- marks ---------- */

export const merchantImage = (m) => (m && m.pictureVersion ? `/api/merchants/${m.id}/picture?v=${m.pictureVersion}` : undefined);

export const categoryMark = (cats, id, size) => avatar({ name: cats.name(id), icon: cats.icon(id), cat: cats.color(id), size });

/** The round mark of a merchant: its picture, else its own symbol and colour, else its category's, else the initial. */
export const merchantMark = (m, cats, categoryId, size) =>
  avatar({ name: m.name, image: merchantImage(m), icon: m.icon || (categoryId ? cats.icon(categoryId) : undefined), cat: m.color ?? (categoryId ? cats.color(categoryId) : undefined), size });

/** The round mark in front of a booking (PAGES: the merchant's picture, else the category's symbol on its colour, else the initial). */
export function bookingMark(b, cats, merchants, size) {
  const m = b.merchantId ? merchants.get(b.merchantId) : null;
  if (m) return merchantMark(m, cats, b.categoryId, size);
  if (b.categoryId) return avatar({ name: b.counterparty || cats.name(b.categoryId), icon: cats.icon(b.categoryId), cat: cats.color(b.categoryId), size });
  return avatar({ name: b.counterparty || b.purpose || '?', size });
}

/** The category as a chip in its colour; a small tick says the person set or confirmed it. With onClick it is a button (it opens the picker). */
export function categoryChip(cats, id, { confirmed = false, onClick, label } = {}) {
  const cat = id ? cats.get(id) : null;
  const color = id ? cats.color(id) : undefined;
  const cls = `chip${color !== undefined ? ` cat-${color % 10} cat-soft` : ''}`;
  const body = [icon(id && cats.icon(id) ? cats.icon(id) : 'tag'), h('span', { class: 'chip-name', text: cat ? cat.name : (label || t('category.none')) }), confirmed ? h('span', { class: 'chip-tick', title: t('category.confirmed') }, icon('check')) : null];
  return h(onClick ? 'button' : 'span', { class: cls, type: onClick ? 'button' : null, onclick: onClick }, body);
}

/* ---------- the colour and symbol of a category, a merchant or a collection ---------- */

/** Ten round colours of the base, and "no colour of its own" first. Returns an element with `.value()`. */
export function colorChoice({ name = 'color', value, label }) {
  let current = value === undefined || value === null ? '' : String(value);
  const buttons = ['', ...Array.from({ length: 10 }, (_, i) => String(i))].map((v) => h('button', {
    class: `swatch${v === '' ? ' none' : ` cat-${v}`}`, type: 'button', role: 'radio', 'aria-label': v === '' ? t('choice.noColor') : t('choice.color', { n: Number(v) + 1 }), onclick: () => { current = v; paint(); } }, v === '' ? icon('x') : null));
  const el = h('div', { class: 'swatches', role: 'radiogroup', 'aria-label': label || t('choice.colorLabel'), dataset: { field: name } }, buttons);
  function paint() { buttons.forEach((b, i) => b.setAttribute('aria-checked', String((i === 0 ? '' : String(i - 1)) === current))); }
  paint();
  el.value = () => (current === '' ? null : Number(current));
  return el;
}

/** The base's symbols as a grid of round buttons, "no symbol" first. Returns an element with `.value()`. */
export function symbolChoice({ name = 'icon', value, label }) {
  let current = value || '';
  const buttons = ['', ...SYMBOLS].map((s) => h('button', { class: 'symbol', type: 'button', role: 'radio', 'aria-label': s === '' ? t('choice.noSymbol') : s, title: s, onclick: () => { current = s; paint(); } }, s === '' ? icon('x') : icon(s)));
  const el = h('div', { class: 'symbols', role: 'radiogroup', 'aria-label': label || t('choice.symbolLabel'), dataset: { field: name } }, buttons);
  function paint() { buttons.forEach((b, i) => b.setAttribute('aria-checked', String((i === 0 ? '' : SYMBOLS[i - 1]) === current))); }
  paint();
  el.value = () => current || null;
  return el;
}

/* ---------- the category dialog (also the picker's "Neue Kategorie …") ---------- */

/** Make or change a category. `onDone(category)` gets the saved one. A child shows its parent's colour while it has none of its own. */
export function categoryDialog({ cats, category, name = '', parentId = null, onDone }) {
  const options = [['', t('category.root')], ...cats.flat().filter((c) => !category || !cats.subtree(category.id).includes(c.id)).map((c) => [c.id, ' '.repeat(c.depth) + c.name])];
  const color = colorChoice({ value: category ? category.color : null });
  const symbol = symbolChoice({ value: category ? category.icon : null });
  const form = h('form', { class: 'form' },
    field({ label: t('category.name'), name: 'name', value: category ? category.name : name, maxlength: 100, required: true, autocomplete: 'off' }),
    field({ label: t('category.parent'), name: 'parentId', type: 'select', value: (category ? category.parentId : parentId) || '', options, search: true }),
    h('div', { class: 'field' }, h('span', { class: 'label', text: t('category.color') }), color, h('p', { class: 'field-hint', text: t('category.colorHint') })),
    h('div', { class: 'field' }, h('span', { class: 'label', text: t('category.symbol') }), symbol));
  const save = async () => {
    const v = formValues(form);
    let saved;
    if (!await send(form, async () => {
      const body = { name: v.name, parentId: v.parentId || null, color: color.value(), icon: symbol.value(), archived: category ? !!category.archivedAt : false };
      saved = await api(category ? 'PUT' : 'POST', '/api/categories' + (category ? '/' + category.id : ''), body);
    })) return false;
    toast(t(category ? 'category.saved' : 'category.added'), { kind: 'ok' });
    onDone(saved);
  };
  const dialog = openDialog({ title: category ? t('category.edit') : t('category.new'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  return dialog;
}

/* ---------- the category picker (stopgap, see the head of this file) ---------- */

const RECENT = 'finance.recentCategories';
const recent = () => { try { return JSON.parse(localStorage.getItem(RECENT) || '[]'); } catch { return []; } };
const remember = (id) => { try { localStorage.setItem(RECENT, JSON.stringify([id, ...recent().filter((x) => x !== id)].slice(0, 6))); } catch { /* a private window: the six latest are a convenience */ } };

/**
 * Choose a category (PAGES "The category picker"): a search field, the six latest used, the tree (a root folds). One choice: a tap chooses and closes, the first row
 * is "Keine Kategorie" when `allowNone`. Several (`multiple`): every row has a round tick, a root's tick ticks its subtree, "Fertig" ends. "Neue Kategorie …" makes one
 * with the typed text as its name and returns it as the choice. Resolves to the id (null: none), an array of ids, or undefined when it was closed.
 */
/** `allowNew: false` (a tree of somebody else, which a guest only chooses from) leaves out "Neue Kategorie". */
export function pickCategory({ cats, value = null, selected = [], multiple = false, allowNone = true, allowNew = true, title, reload }) {
  return new Promise((resolve) => {
    let answer, done = false;
    const picked = new Set(selected);
    const open = new Set(value ? [cats.get(value) && cats.get(value).parentId].filter(Boolean) : []);
    const finish = (v) => { answer = v; done = true; dialog.close(); };
    const search = h('input', { class: 'input', type: 'search', placeholder: t('picker.search'), 'aria-label': t('picker.search'), autocomplete: 'off' });
    const list = h('div', { class: 'picker-list', role: multiple ? 'group' : 'listbox' });
    const row = (c, depth, text) => {
      const on = multiple ? picked.has(c.id) : c.id === value;
      const tick = multiple ? h('span', { class: 'tick', 'aria-hidden': 'true' }) : null;
      const body = [tick, categoryMark(cats, c.id, 's'), h('span', { class: 'picker-name' }, h('span', { text: c.name }), text ? h('span', { class: 'muted', text }) : null)];
      const kids = cats.children(c.id).filter((k) => !k.archivedAt);
      const fold = !search.value && !depth && kids.length ? h('button', { class: 'btn ghost icon-only picker-fold', type: 'button', 'aria-label': t(open.has(c.id) ? 'picker.fold' : 'picker.unfold', { name: c.name }), 'aria-expanded': String(open.has(c.id)),
        onclick: () => { if (open.has(c.id)) open.delete(c.id); else open.add(c.id); paint(); } }, icon(open.has(c.id) ? 'down' : 'right')) : null;
      return h('div', { class: `picker-row${on ? ' on' : ''}${depth ? ' child' : ' root'}` },
        h('button', { class: 'picker-choose', type: 'button', role: multiple ? 'checkbox' : 'option', 'aria-checked': multiple ? String(on) : null, 'aria-selected': multiple ? null : String(on),
          onclick: () => {
            if (!multiple) { remember(c.id); finish(c.id); return; }
            const ids = cats.subtree(c.id);
            if (picked.has(c.id)) ids.forEach((x) => picked.delete(x)); else ids.forEach((x) => picked.add(x));
            paint();
          } }, body),
        fold);
    };
    function paint() {
      const q = search.value.trim().toLowerCase();
      const rows = [];
      if (!q && !multiple) {
        if (allowNone) rows.push(h('button', { class: 'picker-row picker-none', type: 'button', onclick: () => finish(null) }, icon('x'), h('span', { text: t('category.none') })));
        const latest = recent().map((id) => cats.get(id)).filter((c) => c && !c.archivedAt);
        if (latest.length) rows.push(h('div', { class: 'picker-recent' }, h('span', { class: 'muted', text: t('picker.recent') }), h('div', { class: 'chips' }, latest.map((c) => categoryChip(cats, c.id, { onClick: () => { remember(c.id); finish(c.id); } })))));
      }
      if (q) {
        const hits = cats.items.filter((c) => !c.archivedAt && cats.path(c.id).toLowerCase().includes(q));
        for (const c of hits.slice(0, 60)) rows.push(row(c, c.parentId ? 1 : 0, c.parentId ? cats.path(c.parentId) : ''));
        if (!hits.length) rows.push(h('p', { class: 'muted pad', text: t('picker.nothing') }));
      } else {
        for (const r of cats.roots) {
          if (r.archivedAt) continue;
          rows.push(row(r, 0));
          if (open.has(r.id)) for (const k of cats.children(r.id)) if (!k.archivedAt) rows.push(row(k, 1));
        }
      }
      if (allowNew) rows.push(h('button', { class: 'picker-row picker-new', type: 'button', onclick: () => {
        categoryDialog({ cats, name: search.value.trim(), onDone: async (made) => { if (reload) cats = await reload(); if (multiple) { picked.add(made.id); paint(); } else { remember(made.id); finish(made.id); } } });
      } }, icon('plus'), h('span', { text: t('picker.new') })));
      list.replaceChildren(...rows);
    }
    search.addEventListener('input', paint);
    const dialog = openDialog({
      title: title || t('picker.title'), size: 's', body: h('div', { class: 'stack s' }, h('div', { class: 'search' }, icon('search'), search), list),
      actions: multiple ? [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('picker.done'), kind: 'primary', run: () => { finish([...picked]); } }] : [],
      onClose: () => resolve(done ? answer : undefined),
    });
    paint();
  });
}
