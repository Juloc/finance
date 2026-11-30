/* What Buchungen, Kategorien, Regeln, Händler and Sammlungen share (PAGES.md "Milestones 3 and 4"): the person's categories in memory (one call), the round marks
 * (the merchant's picture, else the category's symbol on its colour, else the initial), the category chip, and the dialogs that choose or make a category.
 */
import { t } from '/base/i18n.js';
import { h, icon, api, openDialog, field, formValues, toast } from '/base/base.js';
import { avatar, pickCategory } from '/base/parts.js';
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
export function categoryDialog({ cats, category, name = '', parentId = null, onDone, onClose }) {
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
  const dialog = openDialog({ title: category ? t('category.edit') : t('category.new'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }], onClose });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  return dialog;
}

/* ---------- the category picker (the base's, with this app's categories) ---------- */

const pickerItem = (cats, c) => ({ id: c.id, name: c.name, parentId: c.parentId, colour: cats.color(c.id), icon: cats.icon(c.id), archived: !!c.archivedAt });

/**
 * The base's pickCategory over this person's categories: resolves to `{ value, always }` (value: an id, null for none, or the ids when `multiple`) or to undefined when closed.
 * "Neue Kategorie …" opens the category dialog (`allowNew: false` for a tree of somebody else); `reload` gives the tree back after a new one was made. The latest used stay on this device (`finance.recentCategories`).
 */
export function askCategory({ cats, reload, allowNew = true, ...options }) {
  const onNew = allowNew ? (name) => new Promise((resolve) => {
    let saved = false;
    categoryDialog({ cats, name, onDone: async (made) => { saved = true; if (reload) cats = await reload(); resolve(pickerItem(cats, cats.get(made.id) || made)); }, onClose: () => { if (!saved) resolve(null); } });
  }) : undefined;
  return pickCategory({ items: cats.items.map((c) => pickerItem(cats, c)), onNew, recentKey: 'finance.recentCategories', ...options });
}
