/* Buchungen (PAGES.md): one endless list by day, opening at the newest day and loading older ones as one scrolls; every day's band shows the balance at the end of that day.
 * The bar with the search stays at the top; an account is a filter chip (#/bookings/<accountId>); choosing several only after "Auswählen". */
import { t, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, openMenu, confirmDialog, field, switchField, formValues, badge, toast, errorText, ApiError } from '/base/base.js';
import { dayList, avatar } from '/base/parts.js';
import { fmtMoney, moneyNode, accountMenu, manualBookingDialog, loadAll } from '/lib.js';

const NO_DAY = '0001-01-01';          // the key of the bookings a file brought without any day; they come last
// what narrows the list; kept while the person moves around, so a search is still there after a booking was saved
const kept = { q: '', direction: '', from: '', to: '' };

function dayLabel(key) {
  if (key === NO_DAY) return t('bookings.noDay');
  const [y, m, d] = key.split('-').map(Number);
  const date = new Date(y, m - 1, d), now = new Date();
  const diff = Math.round((date - new Date(now.getFullYear(), now.getMonth(), now.getDate())) / 86400000);
  if (diff === 0) return t('day.today');
  if (diff === -1) return t('day.yesterday');
  return fmtDay(date, { weekday: 'long', day: 'numeric', month: 'long', ...(y !== now.getFullYear() ? { year: 'numeric' } : {}) });
}

export async function bookingsPage(app, { accountId }) {
  const [groups, accounts] = await Promise.all([loadAll('/api/groups'), loadAll('/api/accounts')]);
  const account = accountId ? accounts.find((a) => a.id === accountId) : null;
  if (accountId && !account) throw new ApiError(404, { error: 'not_found' });
  const ctx = { groups, accounts, refresh: app.refresh, openImport: app.openImport };
  const names = new Map(accounts.map((a) => [a.id, a.name]));
  const manual = accounts.filter((a) => a.source === 'manual' && a.isActive);

  // without an account the balance is the sum of the accounts in the currency most accounts are in (no rates before milestone 5)
  const counts = new Map();
  for (const a of accounts.filter((x) => x.isActive)) counts.set(a.currency, (counts.get(a.currency) || 0) + 1);
  const currency = [...counts].sort((a, b) => b[1] - a[1])[0]?.[0];

  /* ---------- the balance at the end of each day ---------- */
  const ends = new Map();
  async function fetchEnds(items) {
    const days = [...new Set(items.map((b) => b.day).filter((d) => d && !ends.has(d)))];
    if (!days.length || !(account || currency)) return;
    const q = new URLSearchParams({ days: days.join(',') });
    if (account) q.set('accountId', account.id); else q.set('currency', currency);
    const res = await api('GET', '/api/balances/day-ends?' + q);
    for (const d of res.days) ends.set(d.day, { ...d, currency: res.currency });
  }
  const dayValue = (items, day) => {
    const e = ends.get(day);
    if (!e || e.amount === undefined) return '';
    return h('span', { class: 'bk-bal' }, fmtMoney(e.amount, e.currency),
      e.complete ? null : h('span', { class: 'muted', title: t('bookings.incomplete'), role: 'img', 'aria-label': t('bookings.incomplete') }, icon('alert')));
  };

  /* ---------- the bar at the top: search, Filter, ⋯, and the active filters below ---------- */
  const headPx = () => {
    const head = document.querySelector('.shell-head');
    return head && getComputedStyle(head).display !== 'none' ? head.getBoundingClientRect().height : 0;
  };
  const search = field({ label: t('common.search'), name: 'q', type: 'search', value: kept.q, placeholder: t('bookings.search'), autocomplete: 'off', labelHidden: true });
  let timer;
  search.querySelector('input').addEventListener('input', (e) => { clearTimeout(timer); timer = setTimeout(() => { kept.q = e.target.value.trim(); list.reload(); }, 250); });
  const todayChip = h('button', { class: 'chip', type: 'button', hidden: true, onclick: () => scrollTo({ top: 0, behavior: 'smooth' }) }, icon('clock'), t('day.today'));
  const chip = (text, remove) => h('button', { class: 'chip', type: 'button', 'aria-pressed': 'true', 'aria-label': t('filter.remove', { name: text }), onclick: remove }, text, icon('x'));
  const active = h('div', { class: 'chips bk-active' });
  function paintActive() {
    const items = [
      account ? chip(account.name, () => { location.hash = '#/bookings'; }) : null,
      kept.direction ? chip(t('filter.' + kept.direction), () => change({ direction: '' })) : null,
      kept.from || kept.to ? chip(`${kept.from ? fmtDay(kept.from) : '…'} – ${kept.to ? fmtDay(kept.to) : '…'}`, () => change({ from: '', to: '' })) : null,
    ].filter(Boolean);
    active.replaceChildren(...items, todayChip);
  }
  function change(next) { Object.assign(kept, next); paintActive(); list.reload(); }
  function filterDialog() {
    const form = h('form', { class: 'form' },
      field({ label: t('booking.account'), name: 'accountId', type: 'select', value: account ? account.id : '', options: [['', t('filter.allAccounts')], ...accounts.map((a) => [a.id, a.name])] }),
      field({ label: t('filter.direction'), name: 'direction', type: 'select', value: kept.direction, options: [['', t('filter.anyDirection')], ['in', t('filter.in')], ['out', t('filter.out')]], search: false }),
      field({ label: t('filter.from'), name: 'from', type: 'date', value: kept.from }),
      field({ label: t('filter.to'), name: 'to', type: 'date', value: kept.to }));
    openDialog({
      title: t('filter.title'), body: form, size: 's',
      actions: [
        { label: t('filter.reset'), kind: 'ghost', side: 'start', run: () => { Object.assign(kept, { direction: '', from: '', to: '' }); if (account) location.hash = '#/bookings'; else change({}); } },
        { label: t('common.cancel'), kind: 'ghost' },
        { label: t('filter.apply'), kind: 'primary', run: () => {
          const v = formValues(form);
          Object.assign(kept, { direction: v.direction, from: v.from, to: v.to });
          if ((v.accountId || '') !== (account ? account.id : '')) location.hash = '#/bookings' + (v.accountId ? '/' + v.accountId : '');
          else change({});
        } },
      ],
    });
  }
  const moreMenu = (anchor) => openMenu(anchor, account ? accountMenu(account, ctx)
    : [{ label: t('menu.import'), icon: 'download', run: () => app.openImport() }, { label: t('menu.accounts'), icon: 'wallet', href: '#/' }]);
  const barEl = h('div', { class: 'bk-top' },
    h('div', { class: 'bk-top-row' }, search,
      h('button', { class: 'btn', type: 'button', onclick: filterDialog }, icon('filter'), t('filter.title')),
      h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('accounts.more', { name: account ? account.name : t('bookings.label') }), 'aria-haspopup': 'menu', onclick: (e) => moreMenu(e.currentTarget) }, icon('more'))),
    active);
  paintActive();

  /* ---------- the list ---------- */
  async function load({ dir, cursor, limit }) {
    // nothing is booked in the future; what is expected comes with contracts and budgets (milestone 4) and what is pending with the banks (milestone 2)
    if (dir === 'newer') return { items: [], next: null };
    const q = new URLSearchParams({ limit });
    if (account) q.set('accountId', account.id);
    for (const [k, v] of Object.entries(kept)) if (v) q.set(k, v);
    if (cursor) q.set('cursor', cursor);
    const page = await api('GET', '/api/bookings?' + q);
    await fetchEnds(page.items);
    return page;
  }
  const marks = (b) => [
    b.status === 'pending' ? badge(t('booking.pending')) : null,
    b.isIgnored ? badge(t('booking.ignored')) : null,
    b.isManual ? badge(t('booking.byHand')) : null,
  ].filter(Boolean);
  const list = dayList({
    label: t('bookings.label'),
    load,
    day: (b) => b.day || NO_DAY,
    dayLabel,
    dayValue,
    row: (b) => ({
      lead: avatar({ name: b.counterparty || b.purpose || '?' }),
      title: b.counterparty || b.purpose || t('booking.noName'),
      sub: h('span', { class: 'bk-sub' }, h('span', { class: 'bk-sub-text', text: [b.counterparty && b.purpose ? b.purpose : null, account ? null : names.get(b.accountId)].filter(Boolean).join(' · ') }), marks(b)),
      value: moneyNode(b.amount, b.currency),
      quiet: b.isIgnored,
    }),
    rowKey: (b) => b.id,
    onRowClick: (b) => bookingDialog(b),
    selection: { button: false, actions: [
      { label: t('booking.ignore'), icon: 'eye-off', run: (picked, l) => setIgnored(picked, true, l) },
      { label: t('booking.unignore'), icon: 'eye', run: (picked, l) => setIgnored(picked, false, l) },
    ] },
    top: () => headPx() + barEl.offsetHeight,
    onTopDay: (day) => { const first = list.el.querySelector('.day'); todayChip.hidden = !day || !first || first.dataset.day === day; },
    empty: { icon: 'list', title: t('bookings.empty.title'), text: t('bookings.empty.text'), action: { label: t('accounts.import'), icon: 'download', run: () => app.openImport(account && account.id) } },
  });

  async function setIgnored(picked, ignored, l) {
    try {
      for (const b of picked) l.update(await api('PUT', '/api/bookings/' + b.id, { note: b.note, isIgnored: ignored, refundOfId: b.refundOfId }));
      toast(t('booking.updated'), { kind: 'ok' });
    } catch (e) { toast(errorText(e), { kind: 'danger' }); }
    l.clearSelection();
  }

  /* ---------- one booking ---------- */
  function bookingDialog(b) {
    const form = h('form', { class: 'form' },
      h('dl', { class: 'facts' }, ...[
        [t('booking.amount'), moneyNode(b.amount, b.currency)],
        [t('booking.account'), names.get(b.accountId)],
        [t('booking.day'), b.day ? fmtDay(b.day) : t('bookings.noDay')],
        b.valueDay ? [t('booking.valueDay'), fmtDay(b.valueDay)] : null,
        b.counterparty ? [t('booking.counterparty'), b.counterparty] : null,
        b.purpose ? [t('booking.purpose'), h('span', { class: 'pre', text: b.purpose })] : null,
        [t('booking.status'), t(b.status === 'pending' ? 'booking.pending' : 'booking.booked') + ' · ' + t(b.isManual ? 'booking.byHand' : 'booking.fromFile')],
      ].filter(Boolean).flatMap(([k, v]) => [h('dt', { text: k }), h('dd', null, v)])),
      field({ label: t('booking.note'), name: 'note', type: 'textarea', value: b.note, rows: 3, maxlength: 2000 }),
      switchField({ label: t('booking.ignore'), hint: t('booking.ignoreHint'), name: 'isIgnored', checked: b.isIgnored }));
    const save = async () => {
      const v = formValues(form);
      list.update(await api('PUT', '/api/bookings/' + b.id, { note: v.note, isIgnored: v.isIgnored, refundOfId: b.refundOfId }));
      toast(t('booking.updated'), { kind: 'ok' });
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('booking.deleteTitle'), text: t('booking.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
      await api('DELETE', '/api/bookings/' + b.id);
      app.refresh();
    };
    openDialog({
      title: b.counterparty || b.purpose || t('booking.noName'), body: form,
      actions: [...(b.isManual ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []),
        { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }],
    });
  }

  app.bar([
    { label: t('bookings.choose'), icon: 'check-circle', kind: 'ghost', run: () => { list.choose(!list.choosing()); return false; } },
    ...(manual.length ? [{ label: t('bookings.new'), icon: 'plus', kind: 'primary', run: () => { manualBookingDialog({ account, accounts, onDone: app.refresh }); return false; } }] : []),
  ]);
  return { title: '', body: h('div', { class: 'page bk-page' }, barEl, list.el) };
}
