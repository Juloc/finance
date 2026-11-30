/* Sammlungen (PAGES.md "Sammlungen"): the list (a tile per collection with its dates, its number of bookings and its sum per currency) and the page of one collection with its
 * numbers per currency and its bookings as the same day cards as Buchungen. A booking is in many collections, so their sums are never added; the page says so in words. */
import { t, tp, fmtNumber, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, formValues, emptyState, skeleton, toast, errorText, ApiError } from '/base/base.js';
import { failure } from '/feedback.js';
import { toolbar, chips, numberBox, numberStrip, dayList, dayLabelOf, avatar } from '/base/parts.js';
import { fmtMoney, totalNote, moneyNode, loadAll, send } from '/lib.js';
import { colorChoice, symbolChoice } from '/assign.js';
import { bookingUi, loadAssignData } from '/booking-ui.js';
import { loadConnections, bankOfAccounts } from '/bank/state.js';

const NO_DAY = '0001-01-01';
export const STATES = ['active', 'completed', 'archived'];

/** "12.–20. Juli 2026": the dates of a collection in words. */
function dates(c) {
  if (!c.startsOn && !c.endsOn) return '';
  if (c.startsOn && c.endsOn) return `${fmtDay(c.startsOn)} – ${fmtDay(c.endsOn)}`;
  return c.startsOn ? t('collection.since', { day: fmtDay(c.startsOn) }) : t('collection.until', { day: fmtDay(c.endsOn) });
}

const mark = (c) => avatar({ name: c.name, icon: c.icon || 'folder', cat: c.color ?? 4 });

/** Make or change a collection: Name, Von – bis, Status, Farbe, Symbol, Notiz; Löschen at the foot ("Die Buchungen bleiben"). */
export function collectionDialog({ collection, onDone }) {
  const color = colorChoice({ value: collection ? collection.color : null }), symbol = symbolChoice({ value: collection ? collection.icon : null });
  const form = h('form', { class: 'form' },
    field({ label: t('collection.name'), name: 'name', value: collection ? collection.name : '', maxlength: 100, required: true, autocomplete: 'off' }),
    h('div', { class: 'bk-two' }, field({ label: t('collection.from'), name: 'startsOn', type: 'date', value: collection ? collection.startsOn || '' : '' }), field({ label: t('collection.to'), name: 'endsOn', type: 'date', value: collection ? collection.endsOn || '' : '' })),
    field({ label: t('collection.status'), name: 'status', type: 'select', value: collection ? collection.status : 'active', options: STATES.map((s) => [s, t('collection.state.' + s)]), search: false }),
    h('div', { class: 'field' }, h('span', { class: 'label', text: t('category.color') }), color), h('div', { class: 'field' }, h('span', { class: 'label', text: t('category.symbol') }), symbol),
    field({ label: t('collection.note'), name: 'note', type: 'textarea', rows: 3, value: collection ? collection.note : '', maxlength: 2000 }));
  const save = async () => {
    const v = formValues(form);
    let saved;
    if (!await send(form, async () => { saved = await api(collection ? 'PUT' : 'POST', '/api/collections' + (collection ? '/' + collection.id : ''), { name: v.name, note: v.note, color: color.value(), icon: symbol.value(), startsOn: v.startsOn || null, endsOn: v.endsOn || null, status: v.status }); })) return false;
    toast(t(collection ? 'collection.saved' : 'collection.added'), { kind: 'ok' });
    onDone(saved);
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('collection.deleteTitle'), text: t('collection.deleteText', { name: collection.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/collections/' + collection.id);
    toast(t('collection.deleted'), { kind: 'ok' });
    location.hash = '#/collections';
    onDone();
  };
  const dialog = openDialog({ title: collection ? t('collection.edit') : t('collection.new'), body: form,
    actions: [...(collection ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

const sumLine = (c) => c.sums.map((s) => [Number(s.out) !== 0 ? fmtMoney(s.out, s.currency) : null, Number(s.in) !== 0 ? fmtMoney(s.in, s.currency, { sign: true }) : null].filter(Boolean).join(' · ')).filter(Boolean);

export async function collectionsPage(app) {
  const { items } = await api('GET', '/api/collections');
  let state = 'all', query = '';
  const tile = (c) => h('li', null, h('a', { class: 'row link', href: '#/collections/' + c.id }, mark(c),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.name }), h('span', { class: 'row-sub', text: [dates(c), tp('collections.bookings', c.bookings), c.status !== 'active' ? t('collection.state.' + c.status) : null].filter(Boolean).join(' · ') })),
    h('span', { class: 'row-end collection-sum' }, ...sumLine(c).map((line) => h('span', { text: line })))));
  const list = h('div', { class: 'stack l' });
  const paint = () => {
    const shown = items.filter((c) => (state === 'all' || c.status === state) && (!query || c.name.toLowerCase().includes(query.toLowerCase())));
    list.replaceChildren(shown.length
      ? h('section', { class: 'panel' }, h('ul', { class: 'list pad-x pad-b pad-t' }, shown.map(tile)))
      : emptyState({ icon: 'folder', title: t('collections.empty.title'), text: t('collections.empty.text'), action: { label: t('collection.newShort'), icon: 'plus', run: () => collectionDialog({ onDone: app.refresh }) } }),
    h('p', { class: 'muted foot-note', text: t('collections.overlap') }));
  };
  const bar = toolbar({ label: t('collections.title'), search: { label: t('common.search'), placeholder: t('collections.search'), onInput: (v) => { query = v; paint(); } }, filters: [] });
  const filter = chips({ label: t('collections.filter'), value: 'all', items: [['all', t('collections.all')], ...STATES.map((s) => [s, t('collection.state.' + s)])].map(([value, label]) => ({ value, label })), onchange: (v) => { state = v; paint(); } });
  paint();
  app.bar([{ label: t('collection.newShort'), icon: 'plus', kind: 'primary', run: () => { collectionDialog({ onDone: app.refresh }); return false; } }]);
  return { title: t('collections.title'), back: '#/settings', body: h('div', { class: 'page narrow stack l' }, bar.el, filter, list) };
}

/** One collection: its numbers per currency, its bookings, "Buchungen hinzufügen" (a dialog with the bookings and round ticks), "Bearbeiten". */
export async function collectionPage(app, { id }) {
  const [collection, data, accounts, connections] = await Promise.all([api('GET', '/api/collections/' + id), loadAssignData(), loadAll('/api/accounts'), loadConnections()]);
  const names = new Map(accounts.map((a) => [a.id, a.name]));
  const ui = bookingUi({ data, names, banks: bankOfAccounts(connections), accounts, showAccount: true, changed: (b) => list.update(b), reload: app.refresh });
  const boxes = collection.sums.flatMap((s) => [
    numberBox({ icon: 'cart', value: fmtMoney(s.out, s.currency), label: t('collection.out') + (collection.sums.length > 1 ? ' · ' + s.currency : '') }),
    numberBox({ icon: 'coins', value: fmtMoney(s.in, s.currency), label: t('collection.in') + (collection.sums.length > 1 ? ' · ' + s.currency : '') }),
    numberBox({ icon: 'chart', value: fmtMoney(Number(s.out) + Number(s.in), s.currency), label: t('collection.net') + (collection.sums.length > 1 ? ' · ' + s.currency : '') }),
  ]);
  // the same in the report currency, every booking at its own day's rate, with the words for what it leaves out
  const cv = collection.converted;
  const convertedLine = cv && collection.sums.length > 1
    ? h('p', { class: 'muted', text: [t('collection.inReport', { out: fmtMoney(cv.out.amount, cv.out.currency), in: fmtMoney(cv.in.amount, cv.in.currency, { sign: true }) }), totalNote(cv.out) || totalNote(cv.in)].filter(Boolean).join(' · ') }) : null;
  const list = dayList({
    label: collection.name, limit: 50,
    load: async ({ dir, cursor, limit }) => {
      if (dir === 'newer') return { items: [], next: null };
      const q = new URLSearchParams({ limit, collectionId: id });
      if (cursor) q.set('cursor', cursor);
      return api('GET', '/api/bookings?' + q);
    },
    day: (b) => b.day || NO_DAY, dayLabel: (key) => (key === NO_DAY ? t('bookings.noDay') : dayLabelOf(key)),
    row: ui.row, rowKey: (b) => b.id, onRowClick: (b) => ui.open(b),
    selection: { button: false, actions: [{ label: t('collection.removeFrom'), icon: 'x', run: async (picked, l) => { await api('POST', `/api/collections/${id}/bookings/remove`, { ids: picked.map((b) => b.id) }); toast(t('collection.removed'), { kind: 'ok' }); l.clearSelection(); app.refresh(); } }] },
    empty: { icon: 'folder', title: t('collection.empty.title'), text: t('collection.empty.text') },
  });
  app.bar([
    { label: t('collection.edit'), icon: 'edit', kind: 'ghost', run: () => { collectionDialog({ collection, onDone: app.refresh }); return false; } },
    { label: t('collection.addBookings'), icon: 'plus', kind: 'primary', run: () => { addDialog(); return false; } },
  ]);

  /** The bookings that can be added: a toolbar's worth of search (and the collection's own dates as the first period), round ticks, "12 hinzufügen". */
  function addDialog() {
    const picked = new Set();
    let q = collection.startsOn ? { from: collection.startsOn, to: collection.endsOn || '' } : {};
    const box = h('div', { class: 'stack s' });
    const count = h('span', { class: 'muted' });
    const paint = async () => {
      box.replaceChildren(skeleton(6));
      try {
      const p = new URLSearchParams({ limit: 100 });
      if (q.text) p.set('q', q.text); if (q.from) p.set('from', q.from); if (q.to) p.set('to', q.to);
      const { items: rows } = await api('GET', '/api/bookings?' + p);
      box.replaceChildren(rows.length ? h('ul', { class: 'list' }, rows.filter((b) => !(b.collectionIds || []).includes(id)).map((b) => h('li', null, h('label', { class: 'row' },
        h('span', { class: 'check' }, h('input', { type: 'checkbox', 'aria-label': b.counterparty || b.purpose || t('booking.noName'), checked: picked.has(b.id), onchange: (e) => { if (e.target.checked) picked.add(b.id); else picked.delete(b.id); count.textContent = tp('collection.pick', picked.size); } })),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: b.counterparty || b.purpose || t('booking.noName') }), h('span', { class: 'row-sub', text: [b.day ? fmtDay(b.day) : null, names.get(b.accountId)].filter(Boolean).join(' · ') })),
        h('span', { class: 'row-end' }, moneyNode(b.amount, b.currency)))))) : h('p', { class: 'muted', text: t('collection.nothingToAdd') }));
      } catch (e) { box.replaceChildren(failure(e, paint)); }
    };
    const search = h('input', { class: 'input', type: 'search', placeholder: t('bookings.search'), 'aria-label': t('common.search'), oninput: (e) => { clearTimeout(search._t); search._t = setTimeout(() => { q = { ...q, text: e.target.value.trim() }; paint(); }, 250); } });
    openDialog({ title: t('collection.addBookings'), body: h('div', { class: 'stack s' }, h('div', { class: 'search' }, icon('search'), search), count, box), size: 'm',
      actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('collection.addPicked'), kind: 'primary', run: async () => { if (!picked.size) return false; await api('POST', `/api/collections/${id}/bookings`, { ids: [...picked] }); toast(t('collection.added'), { kind: 'ok' }); app.refresh(); } }] });
    count.textContent = tp('collection.pick', 0);
    paint();
  }

  return {
    title: collection.name, back: '#/collections', sub: [dates(collection), collection.status !== 'active' ? t('collection.state.' + collection.status) : null, collection.note].filter(Boolean).join(' · ') || undefined,
    body: h('div', { class: 'page narrow stack' }, boxes.length ? numberStrip(boxes, t('collection.numbers')) : null, convertedLine,
      collection.pending ? h('p', { class: 'muted', text: tp('collection.pending', collection.pending) }) : null, list.el, h('p', { class: 'muted foot-note', text: t('collections.overlap') })),
  };
}
