/* Buchungen (PAGES.md): one endless list by day, opening at the newest day and loading older ones as one scrolls; every day's band shows the balance at the end of that day.
 * The bar with the search stays at the top; an account is a filter chip (#/bookings/<accountId>); choosing several only after "Auswählen". */
import { t, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, switchField, formValues, badge, notice, toast, errorText, ApiError } from '/base/base.js';
import { dayList, dayLabelOf, avatar, toolbar } from '/base/parts.js';
import { loadConnections, bankOfAccounts, refreshNow } from '/bank/state.js';
import { fmtMoney, moneyNode, accountMenu, manualBookingDialog, loadAll } from '/lib.js';

const NO_DAY = '0001-01-01';          // the key of the bookings a file brought without any day; they come last
// what narrows the list; kept while the person moves around, so a search is still there after a booking was saved
const kept = { q: '', direction: '', from: '', to: '' };

export async function bookingsPage(app, { accountId }) {
  const [groups, accounts, connections] = await Promise.all([loadAll('/api/groups'), loadAll('/api/accounts'), loadConnections()]);
  const banks = bankOfAccounts(connections);   // accounts a bank fills, by the account's id
  const account = accountId ? accounts.find((a) => a.id === accountId) : null;
  if (accountId && !account) throw new ApiError(404, { error: 'not_found' });
  const ctx = { groups, accounts, refresh: app.refresh, openImport: app.openImport, bankOf: (a) => banks.get(a.id), bankRefresh: (a) => refreshNow(a, app.refresh) };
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
  // "Heute" has its place in the bar from the start and is only made visible: a chip that came and went would change the bar's height and push the list.
  // STOPGAP until the base's toolbar has a slot that costs no height of its own (asked of the base: SendMessage to main, 2026-11-30)
  const todayChip = h('button', { class: 'chip bk-today off', type: 'button', tabindex: '-1', 'aria-hidden': 'true', onclick: () => scrollTo({ top: 0, behavior: 'smooth' }) }, icon('clock'), t('day.today'));
  const showToday = (on) => { todayChip.classList.toggle('off', !on); todayChip.tabIndex = on ? 0 : -1; todayChip.setAttribute('aria-hidden', String(!on)); };
  const chipsOf = () => [
    account ? { label: account.name, onRemove: () => { location.hash = '#/bookings'; } } : null,
    kept.direction ? { label: t('filter.' + kept.direction), onRemove: () => change({ direction: '' }) } : null,
    kept.from || kept.to ? { label: `${kept.from ? fmtDay(kept.from) : '…'} – ${kept.to ? fmtDay(kept.to) : '…'}`, onRemove: () => change({ from: '', to: '' }) } : null,
  ].filter(Boolean);
  const paintActive = () => { bar.setChips(chipsOf()); bar.setCount(0, chipsOf().length); };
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
  const bar = toolbar({
    label: t('bookings.label'),
    search: { label: t('common.search'), placeholder: t('bookings.search'), value: kept.q, onInput: (v) => { kept.q = v.trim(); list.reload(); } },
    filters: [{ label: t('filter.title'), icon: 'filter', run: filterDialog }],
    menu: () => (account ? accountMenu(account, ctx)
      : [{ label: t('menu.import'), icon: 'download', run: () => app.openImport() }, { label: t('menu.accounts'), icon: 'wallet', href: '#/' }]),
    menuLabel: t('accounts.more', { name: account ? account.name : t('bookings.label') }),
  });
  bar.setExtra(todayChip);
  paintActive();

  /* ---------- the list ---------- */
  async function load({ dir, cursor, limit }) {
    // nothing is booked in the future; what is expected comes with contracts and budgets (milestone 4); a pending row of a bank stands at its own day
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
    b.status === 'pending' ? (b.endedAt ? badge(t('booking.gone'), 'warn') : badge(t('booking.pending'))) : null,
    b.isIgnored ? badge(t('booking.ignored')) : null,
    b.isManual ? badge(t('booking.byHand')) : null,
  ].filter(Boolean);
  const list = dayList({
    label: t('bookings.label'),
    load,
    day: (b) => b.day || NO_DAY,
    dayLabel: (key) => (key === NO_DAY ? t('bookings.noDay') : dayLabelOf(key)),
    onChoose: paintBar,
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
    // a day's band sticks right under the bar: where the bar itself sticks (under the shell's head on a phone, a little off the window's edge on a wide screen) plus its height
    top: () => (parseFloat(getComputedStyle(bar.el).top) || 0) + bar.height(),
    onTopDay: (day) => { const first = list.el.querySelector('.day'); showToday(day ? !!first && first.dataset.day !== day : scrollY > 200); },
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
  // a pending row the bank no longer reports was neither booked nor replaced; the person may delete it (the server allows nothing else of a bank's rows)
  const gone = (b) => b.status === 'pending' && !!b.endedAt;
  function bookingDialog(b) {
    const form = h('form', { class: 'form' },
      gone(b) ? notice(t('booking.goneHint'), 'warn') : null,
      h('dl', { class: 'facts' }, ...[
        [t('booking.amount'), moneyNode(b.amount, b.currency)],
        [t('booking.account'), names.get(b.accountId)],
        [t('booking.day'), b.day ? fmtDay(b.day) : t('bookings.noDay')],
        b.valueDay ? [t('booking.valueDay'), fmtDay(b.valueDay)] : null,
        b.counterparty ? [t('booking.counterparty'), b.counterparty] : null,
        b.purpose ? [t('booking.purpose'), h('span', { class: 'pre', text: b.purpose })] : null,
        [t('booking.status'), t(b.status === 'pending' ? 'booking.pending' : 'booking.booked') + ' · ' + t(b.isManual ? 'booking.byHand' : banks.has(b.accountId) ? 'booking.fromBank' : 'booking.fromFile')],
      ].filter(Boolean).flatMap(([k, v]) => [h('dt', { text: k }), h('dd', null, v)])),
      field({ label: t('booking.note'), name: 'note', type: 'textarea', value: b.note, rows: 3, maxlength: 2000 }),
      switchField({ label: t('booking.ignore'), hint: t('booking.ignoreHint'), name: 'isIgnored', checked: b.isIgnored }));
    const save = async () => {
      const v = formValues(form);
      list.update(await api('PUT', '/api/bookings/' + b.id, { note: v.note, isIgnored: v.isIgnored, refundOfId: b.refundOfId }));
      toast(t('booking.updated'), { kind: 'ok' });
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('booking.deleteTitle'), text: t(gone(b) ? 'booking.deleteGoneText' : 'booking.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
      await api('DELETE', '/api/bookings/' + b.id);
      app.refresh();
    };
    openDialog({
      title: b.counterparty || b.purpose || t('booking.noName'), body: form,
      actions: [...(b.isManual || gone(b) ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []),
        { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }],
    });
  }

  // the button reads "Auswählen" until choosing starts and "Fertig" while it runs (dayList's onChoose)
  function paintBar(choosing) {
    app.bar([
      { label: t(choosing ? 'table.selectDone' : 'bookings.choose'), icon: 'check-circle', kind: 'ghost', run: () => { list.choose(!list.choosing()); return false; } },
      ...(manual.length ? [{ label: t('bookings.new'), icon: 'plus', kind: 'primary', run: () => { manualBookingDialog({ account, accounts, onDone: app.refresh }); return false; } }] : []),
    ]);
  }
  paintBar(false);
  return { title: '', body: h('div', { class: 'page bk-page' }, bar.el, list.el) };
}
