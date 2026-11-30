/* Buchungen (PAGES.md): one endless list by day, opening at the newest day and loading older ones as one scrolls; every day's band shows the balance at the end of that day.
 * The bar with the search stays at the top; an account is a filter chip (#/bookings/<accountId>); choosing several only after "Auswählen". Milestone 3 adds the category (the
 * mark, and a chip on a wide screen), the merchant's picture, the marks Umbuchung, Aufgeteilt, Erstattung and In Sammlung, and in the filter category, collection, merchant,
 * "Kategorie prüfen" and "Nur Umbuchungen" (booking-ui.js has the row and the dialog). */
import { t, tp, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, field, switchField, formValues, toast, errorText, badge, ApiError } from '/base/base.js';
import { dayList, dayLabelOf, toolbar, avatar } from '/base/parts.js';
import { loadConnections, bankOfAccounts, refreshNow } from '/bank/state.js';
import { fmtMoney, moneyNode, accountMenu, manualBookingDialog, loadAll, loadAccounts, today } from '/lib.js';
import { shareDialog, loadSharedAssignData, modeWords } from '/share-ui.js';
import { pickCategory, loadCategories } from '/assign.js';
import { bookingUi, loadAssignData } from '/booking-ui.js';
import { attempt, wrapActions } from '/feedback.js';

const NO_DAY = '0001-01-01';          // the key of the bookings a file brought without any day; they come last
// what narrows the list; kept while the person moves around, so a search is still there after a booking was saved
const kept = { q: '', direction: '', from: '', to: '', categoryIds: [], collectionId: '', merchantId: '', contractId: '', unconfirmed: false, transfers: false, noFuture: false, counted: false, notSavings: false, uncategorised: false, accountIds: [], drill: false };

/** `review` opens with "Kategorie prüfen" on; `offers` opens the review of the transfers that are offered (both come from the start page). */
export async function bookingsPage(app, { accountId, review, offers, filter }) {
  const [groups, { items: accounts, shared: sharedAccounts }, connections, ownData, pairs] = await Promise.all([loadAll('/api/groups'), loadAccounts(), loadConnections(), loadAssignData(), api('GET', '/api/transfers/candidates')]);
  if (review) kept.unconfirmed = true;
  // a figure of Auswertung opens the list that makes it (ARCHITECTURE 16.1): the filter is in the address, and goes again when the person leaves it
  if (filter) {
    const q = new URLSearchParams(filter);
    Object.assign(kept, { q: '', direction: q.get('direction') || '', from: q.get('from') || '', to: q.get('to') || '', categoryIds: (q.get('categoryIds') || '').split(',').filter(Boolean), collectionId: q.get('collectionId') || '', merchantId: q.get('merchantId') || '',
      contractId: '', unconfirmed: false, transfers: false, noFuture: true, counted: true, notSavings: q.get('notSavings') === '1', uncategorised: q.get('uncategorised') === '1', accountIds: (q.get('accountIds') || '').split(',').filter(Boolean), drill: true });
  } else if (kept.drill) Object.assign(kept, { direction: '', from: '', to: '', categoryIds: [], collectionId: '', merchantId: '', noFuture: false, counted: false, notSavings: false, uncategorised: false, accountIds: [], drill: false });
  const banks = bankOfAccounts(connections);   // accounts a bank fills, by the account's id
  // an account somebody shared with the person is read through the shared parts of the server: the owner's categories, the merchants of its bookings, and none of the person's own filters
  const own = accountId ? accounts.find((a) => a.id === accountId) : null;
  const sharedAccount = accountId && !own ? sharedAccounts.find((a) => a.id === accountId) : null;
  const account = own || sharedAccount;
  if (accountId && !account) throw new ApiError(404, { error: 'not_found' });
  const shared = sharedAccount ? { mode: sharedAccount.mode, owner: sharedAccount.owner } : null;
  const data = shared ? await loadSharedAssignData(accountId) : ownData;
  const ctx = { groups, accounts, refresh: app.refresh, openImport: app.openImport, bankOf: (a) => banks.get(a.id), bankRefresh: (a) => refreshNow(a, app.refresh), share: (a) => shareDialog({ account: a, onDone: app.refresh }) };
  const names = new Map([...accounts, ...(sharedAccount ? [sharedAccount] : [])].map((a) => [a.id, a.name]));
  const manual = shared ? (shared.mode === 'editor' && sharedAccount.source === 'manual' && sharedAccount.isActive ? [sharedAccount] : []) : accounts.filter((a) => a.source === 'manual' && a.isActive);
  const ui = bookingUi({ data, names, banks, accounts, shared, showAccount: !account, changed: (b) => list.update(b.day && b.day >= today() && (b.status === 'pending' || b.day > today()) ? { ...b, ahead: true, key: b.id } : b), reload: () => list.reload() });

  // without an account the balance is the sum of the accounts in the currency most accounts are in (no rates before milestone 5)
  const counts = new Map();
  for (const a of accounts.filter((x) => x.isActive)) counts.set(a.currency, (counts.get(a.currency) || 0) + 1);
  const currency = [...counts].sort((a, b) => b[1] - a[1])[0]?.[0];

  /* ---------- the balance at the end of each day ---------- */
  const ends = new Map();
  async function fetchEnds(items) {
    const days = [...new Set(items.map((b) => b.day).filter((d) => d && !ends.has(d)))];
    if (shared || !days.length || !(account || currency)) return;
    const q = new URLSearchParams({ days: days.join(',') });
    if (account) q.set('accountId', account.id); else q.set('currency', currency);
    const res = await api('GET', '/api/balances/day-ends?' + q);
    for (const d of res.days) ends.set(d.day, { ...d, currency: res.currency });
  }
  const dayValue = (items, day) => {
    const ahead = futureValue(day);
    if (ahead && (day > today() || items.some((x) => x.ahead || x.expected))) return ahead;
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
  const collectionName = (id) => (data.collections.find((c) => c.id === id) || { name: '?' }).name;
  const chipsOf = () => [
    account ? { label: account.name, onRemove: () => { location.hash = '#/bookings'; } } : null,
    kept.direction ? { label: t('filter.' + kept.direction), onRemove: () => change({ direction: '' }) } : null,
    kept.from || kept.to ? { label: `${kept.from ? fmtDay(kept.from) : '…'} – ${kept.to ? fmtDay(kept.to) : '…'}`, onRemove: () => change({ from: '', to: '' }) } : null,
    ...kept.categoryIds.map((id) => ({ label: data.cats.name(id) || '?', onRemove: () => change({ categoryIds: kept.categoryIds.filter((x) => x !== id) }) })),
    kept.collectionId ? { label: collectionName(kept.collectionId), onRemove: () => change({ collectionId: '' }) } : null,
    kept.merchantId ? { label: (data.merchants.get(kept.merchantId) || { name: '?' }).name, onRemove: () => change({ merchantId: '' }) } : null,
    kept.contractId ? { label: (data.contracts.find((c) => c.id === kept.contractId) || { name: '?' }).name, onRemove: () => change({ contractId: '' }) } : null,
    kept.counted ? { label: t('filter.counted'), onRemove: () => change({ counted: false, notSavings: false, uncategorised: false, accountIds: [], drill: false }) } : null,
    kept.uncategorised ? { label: t('filter.uncategorised'), onRemove: () => change({ uncategorised: false }) } : null,
    kept.noFuture && !kept.drill ? { label: t('filter.noFuture'), onRemove: () => change({ noFuture: false }) } : null,
    kept.unconfirmed ? { label: t('filter.review'), onRemove: () => change({ unconfirmed: false }) } : null,
    kept.transfers ? { label: t('filter.transfers'), onRemove: () => change({ transfers: false }) } : null,
  ].filter(Boolean);
  const paintActive = () => { bar.setChips(chipsOf()); bar.setCount(0, chipsOf().length - (account ? 1 : 0)); };
  function change(next) { Object.assign(kept, next); paintActive(); list.reload(); }
  function filterDialog() {
    let categoryIds = [...kept.categoryIds];
    const categoryRow = h('div', { class: 'field' }, h('span', { class: 'label', text: t('filter.category') }), h('div', { class: 'chips' }));
    const paintCategories = () => categoryRow.lastChild.replaceChildren(...categoryIds.map((id) => h('span', { class: 'chip on list-bar-chip' }, h('span', { text: data.cats.name(id) }),
      h('button', { class: 'chip-x', type: 'button', 'aria-label': t('toolbar.remove', { name: data.cats.name(id) }), onclick: () => { categoryIds = categoryIds.filter((x) => x !== id); paintCategories(); } }, icon('x')))),
      h('button', { class: 'chip', type: 'button', onclick: async () => { const chosen = await pickCategory({ cats: data.cats, multiple: true, selected: categoryIds, title: t('filter.category'), reload: async () => (data.cats = await loadCategories()) }); if (chosen !== undefined) { categoryIds = chosen; paintCategories(); } } }, icon('plus'), t('filter.pickCategories')));
    paintCategories();
    const merchantOptions = [['', t('filter.anyMerchant')], ...[...data.merchants.values()].sort((a, b) => a.name.localeCompare(b.name)).map((m) => [m.id, m.name])];
    const form = h('form', { class: 'form' },
      field({ label: t('booking.account'), name: 'accountId', type: 'select', value: account ? account.id : '', options: [['', t('filter.allAccounts')], ...accounts.map((a) => [a.id, a.name])] }),
      field({ label: t('filter.direction'), name: 'direction', type: 'select', value: kept.direction, options: [['', t('filter.anyDirection')], ['in', t('filter.in')], ['out', t('filter.out')]], search: false }),
      field({ label: t('filter.from'), name: 'from', type: 'date', value: kept.from }),
      field({ label: t('filter.to'), name: 'to', type: 'date', value: kept.to }),
      categoryRow,
      field({ label: t('filter.collection'), name: 'collectionId', type: 'select', value: kept.collectionId, options: [['', t('filter.anyCollection')], ...data.collections.map((c) => [c.id, c.name])], search: data.collections.length > 10 }),
      merchantOptions.length > 1 ? field({ label: t('filter.merchant'), name: 'merchantId', type: 'select', value: kept.merchantId, options: merchantOptions, search: true }) : null,
      data.contracts.length ? field({ label: t('filter.contract'), name: 'contractId', type: 'select', value: kept.contractId, options: [['', t('filter.anyContract')], ...data.contracts.map((c) => [c.id, c.name])], search: data.contracts.length > 10 }) : null,
      switchField({ label: t('filter.noFuture'), hint: t('filter.noFutureHint'), name: 'noFuture', checked: kept.noFuture }),
      switchField({ label: t('filter.review'), hint: t('filter.reviewHint'), name: 'unconfirmed', checked: kept.unconfirmed }),
      switchField({ label: t('filter.transfers'), name: 'transfers', checked: kept.transfers }));
    openDialog({
      title: t('filter.title'), body: form, size: 's',
      actions: [
        { label: t('filter.reset'), kind: 'ghost', side: 'start', run: () => { Object.assign(kept, { direction: '', from: '', to: '', categoryIds: [], collectionId: '', merchantId: '', contractId: '', unconfirmed: false, transfers: false, noFuture: false, counted: false, notSavings: false, uncategorised: false, accountIds: [], drill: false }); if (account) location.hash = '#/bookings'; else change({}); } },
        { label: t('common.cancel'), kind: 'ghost' },
        { label: t('filter.apply'), kind: 'primary', run: () => {
          const v = formValues(form);
          Object.assign(kept, { direction: v.direction, from: v.from, to: v.to, categoryIds, collectionId: v.collectionId || '', merchantId: v.merchantId || '', contractId: v.contractId || '', noFuture: v.noFuture, unconfirmed: v.unconfirmed, transfers: v.transfers });
          if ((v.accountId || '') !== (account ? account.id : '')) location.hash = '#/bookings' + (v.accountId ? '/' + v.accountId : '');
          else change({});
        } },
      ],
    });
  }
  const bar = toolbar({
    label: t('bookings.label'),
    search: { label: t('common.search'), placeholder: t('bookings.search'), value: kept.q, onInput: (v) => { kept.q = v.trim(); list.reload(); } },
    filters: shared ? [] : [{ label: t('filter.title'), icon: 'filter', run: filterDialog }],
    menu: shared ? undefined : () => wrapActions(account ? accountMenu(account, ctx)
      : [{ label: t('menu.import'), icon: 'download', run: () => app.openImport() }, { label: t('menu.accounts'), icon: 'wallet', href: '#/accounts' }]),
    menuLabel: t('accounts.more', { name: account ? account.name : t('bookings.label') }),
  });
  bar.setExtra(todayChip);
  paintActive();

  /* ---------- the list ---------- */
  // the future is part of the list (PAGES.md): pending bookings, the expected payments of contracts and the rest of budgets, from today on. A filter that only bookings can answer
  // (a merchant, a collection, the review of categories, transfers) leaves it out, and so does "Zukunft ausblenden"; then the past list is every booking again
  const withFuture = !shared && !kept.noFuture && !kept.merchantId && !kept.collectionId && !kept.unconfirmed && !kept.transfers;
  const filterParams = () => {
    const q = new URLSearchParams();
    if (account) q.set('accountId', account.id);
    for (const key of ['q', 'direction']) if (kept[key]) q.set(key, kept[key]);
    if (kept.categoryIds.length) q.set('categoryIds', kept.categoryIds.join(','));
    if (kept.contractId) q.set('contractId', kept.contractId);
    return q;
  };
  const future = { from: null, running: 0, foreign: false, balance: new Map(), base: null };
  const scopeCurrency = account ? account.currency : currency;
  /** The sums of a page of the future added to today's balance: what the balance will be at the end of each day ("voraussichtlich"). */
  function addSums(sums) {
    const touched = new Set();
    for (const s of sums) {
      if (s.currency !== scopeCurrency) { future.foreign = true; continue; }
      if (account && s.accountId && s.accountId !== account.id) continue;
      future.running += Math.round(Number(s.amount) * 100);
      touched.add(s.day);
      future.balance.set(s.day, future.running);
    }
  }
  async function load({ dir, cursor, limit }) {
    if (dir === 'newer') {
      if (!withFuture) return { items: [], next: null };
      if (cursor === null || cursor === undefined) { future.running = 0; future.foreign = false; future.balance.clear(); future.from = null; await fetchEnds([{ day: today() }]); future.base = ends.get(today()) || null; }
      // a cursor is "year:<from>" to begin the next year, or the server's cursor within the year asked for
      const year = cursor && cursor.startsWith('year:') ? cursor.slice(5) : null;
      if (year) { future.from = year; }
      const q = filterParams();
      q.set('limit', limit);
      if (future.from) q.set('from', future.from);
      if (cursor && !year) q.set('cursor', cursor);
      const page = await api('GET', '/api/bookings/ahead?' + q);
      addSums(page.sums);
      const items = page.items.map((r) => (r.booking ? { ...r.booking, key: r.booking.id, ahead: true } : { ...r, key: `${r.source}:${r.refId}:${r.day}`, expected: true }));
      const next = page.next || (page.more ? 'year:' + new Date(new Date(page.horizonEnd + 'T00:00:00').getTime() + 86400000).toISOString().slice(0, 10) : null);
      // the oldest first, as the list asks for the newer direction
      return { items, next };
    }
    if (shared) {
      // the server answers a shared account for words, a direction and a period of days; a filter that names the owner's own rows is not offered (ARCHITECTURE 17.6)
      const q = new URLSearchParams({ accountId: account.id, limit });
      for (const key of ['q', 'direction', 'from', 'to']) if (kept[key]) q.set(key, kept[key]);
      if (cursor) q.set('cursor', cursor);
      return api('GET', '/api/bookings?' + q);
    }
    const q = filterParams();
    q.set('limit', limit);
    for (const key of ['from', 'to', 'collectionId', 'merchantId']) if (kept[key]) q.set(key, kept[key]);
    if (kept.unconfirmed) q.set('unconfirmed', 'true');
    if (kept.transfers) q.set('transfers', 'true');
    if (kept.counted) q.set('counted', '1');
    if (kept.notSavings) q.set('notSavings', '1');
    if (kept.uncategorised) q.set('uncategorised', '1');
    if (kept.accountIds.length) q.set('accountIds', kept.accountIds.join(','));
    if (withFuture) q.set('past', 'true');
    if (cursor) q.set('cursor', cursor);
    const page = await api('GET', '/api/bookings?' + q);
    await fetchEnds(page.items);
    return page;
  }

  /** A row of the future that is not a booking: the mark of its kind, its name, the word Vertrag or Budget, and its amount in the quiet look. */
  function expectedRow(r) {
    const contract = r.source === 'contract';
    const income = Number(r.amount) > 0;
    return {
      lead: contract ? (r.categoryId ? categoryMarkOf(r.categoryId) : avatar({ name: r.label })) : avatar({ name: r.label, icon: 'piggy', cat: 4 }),
      title: contract ? r.label : t('booking.budgetOf', { name: r.label, left: fmtMoney(Math.abs(Number(r.amount)), r.currency) }),
      sub: h('span', { class: 'bk-sub' }, badge(t(contract ? (income ? 'booking.incomeMark' : 'booking.contractMark') : 'booking.budgetMark')), r.late ? badge(t('booking.late'), 'warn') : null),
      value: moneyNode(r.amount, r.currency),
      quiet: true,
    };
  }
  const categoryMarkOf = (id) => avatar({ name: data.cats.name(id), icon: data.cats.icon(id), cat: data.cats.color(id) });
  const futureValue = (day) => {
    if (!future.base || future.base.amount === undefined || future.foreign || !future.balance.has(day) || day < today()) return null;
    const amount = Math.round(Number(future.base.amount) * 100) + future.balance.get(day);
    const money = fmtMoney(amount / 100, future.base.currency);
    return h('span', { class: 'bk-bal', title: t('bookings.expectedBalance', { amount: money }) }, h('span', { class: 'bk-exp-word', text: t('bookings.expectedWord') + ' ' }), money);
  };

  /** Several bookings changed by one action: the server counts, the list is read again (a rule may have changed more than the ones that were chosen). */
  async function bulk(picked, l, body, text) {
    try {
      const r = await api('POST', '/api/bookings/bulk', { ids: picked.filter((b) => !b.expected).map((b) => b.id), ...body });
      toast(text ? text(r) : t('booking.updated'), { kind: 'ok' });
      l.clearSelection(); l.reload();
    } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  }
  const chooseCollection = () => new Promise((resolve) => {
    let picked;
    const dlg = openDialog({ title: t('bulk.toCollection'), size: 's', onClose: () => resolve(picked),
      body: data.collections.filter((c) => c.status !== 'archived').length
        ? h('ul', { class: 'list' }, data.collections.filter((c) => c.status !== 'archived').map((c) => h('li', null, h('button', { class: 'row row-button', type: 'button', onclick: () => { picked = c.id; dlg.close(); } }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.name }))))))
        : h('p', { class: 'muted', text: t('bulk.noCollections') }) });
  });
  const list = dayList({
    label: t('bookings.label'),
    load,
    day: (b) => b.day || NO_DAY,
    dayLabel: (key) => (key === NO_DAY ? t('bookings.noDay') : dayLabelOf(key)),
    onChoose: paintBar,
    dayValue,
    row: (b) => (b.expected ? expectedRow(b) : { ...ui.row(b), quiet: b.ahead || b.isIgnored }),
    rowKey: (b) => b.key || b.id,
    onRowClick: (b) => (b.expected ? (location.hash = (b.source === 'contract' ? '#/contracts/' : '#/budgets/') + b.refId) : ui.open(b)),
    selection: shared ? undefined : { button: false, actions: [
      { label: t('bulk.category'), icon: 'tag', run: async (picked, l) => { const id = await pickCategory({ cats: data.cats, title: t('bulk.category'), reload: async () => (data.cats = await loadCategories()) }); if (id !== undefined) await bulk(picked, l, { action: 'category', categoryId: id }); } },
      { label: t('bulk.toCollection'), icon: 'folder', run: async (picked, l) => { const id = await chooseCollection(); if (id) await bulk(picked, l, { action: 'collection_add', collectionId: id }); } },
      { label: t('bulk.confirm'), icon: 'check-circle', run: (picked, l) => bulk(picked, l, { action: 'confirm_category' }, (r) => tp('bulk.confirmed', r.changed)) },
      { label: t('booking.ignore'), icon: 'eye-off', run: (picked, l) => bulk(picked, l, { action: 'ignore' }) },
      { label: t('booking.unignore'), icon: 'eye', run: (picked, l) => bulk(picked, l, { action: 'unignore' }) },
    ] },
    // a day's band sticks right under the bar: where the bar itself sticks (under the shell's head on a phone, a little off the window's edge on a wide screen) plus its height
    top: () => (parseFloat(getComputedStyle(bar.el).top) || 0) + bar.height(),
    onTopDay: (day) => { const first = list.el.querySelector('.day'); showToday(day ? !!first && first.dataset.day !== day : scrollY > 200); },
    empty: { icon: 'list', title: t('bookings.empty.title'), text: t('bookings.empty.text'), action: shared ? undefined : { label: t('accounts.import'), icon: 'download', run: () => app.openImport(account && account.id) } },
  });

  /* ---------- the transfers that are offered ---------- */
  function offersDialog() {
    const leg = (l) => h('div', { class: 'row bk-leg' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: names.get(l.accountId) || '' }), h('span', { class: 'row-sub', text: [l.day ? fmtDay(l.day) : null, l.counterparty].filter(Boolean).join(' · ') })), h('span', { class: 'row-end' }, moneyNode(l.amount, l.currency)));
    const body = h('div', { class: 'stack' });
    const paint = (items) => body.replaceChildren(...(items.length ? items.map((o) => h('div', { class: 'stack s offer' }, leg(o.first), leg(o.second),
      h('div', { class: 'bk-actions' }, h('span', { class: 'muted', text: t('booking.sure.' + o.confidence) }),
        h('button', { class: 'btn mini primary', type: 'button', onclick: (e) => attempt(e.currentTarget, async () => { await api('POST', '/api/transfers/link', { firstId: o.first.id, secondId: o.second.id }); const fresh = await api('GET', '/api/transfers/candidates'); paint(fresh.items); list.reload(); }, t('booking.linked')) }, t('booking.link'))))) : [h('p', { class: 'muted', text: t('offers.none') })]));
    paint(pairs.items);
    openDialog({ title: t('offers.title'), body, size: 'm', actions: [{ label: t('common.close'), kind: 'ghost' }] });
  }
  const reviewCard = !shared && pairs.items.length ? h('button', { class: 'panel pad bk-review', type: 'button', onclick: offersDialog }, icon('arrows'), h('span', { text: tp('offers.card', pairs.items.length) }), icon('right')) : null;
  if (offers && pairs.items.length && !shared) setTimeout(offersDialog, 0);

  // the button reads "Auswählen" until choosing starts and "Fertig" while it runs (dayList's onChoose)
  function paintBar(choosing) {
    app.bar([
      ...(shared ? [] : [{ label: t(choosing ? 'table.selectDone' : 'bookings.choose'), icon: 'check-circle', kind: 'ghost', run: () => { list.choose(!list.choosing()); return false; } }]),
      ...(manual.length ? [{ label: t('bookings.new'), icon: 'plus', kind: 'primary', run: () => { manualBookingDialog({ account, accounts: manual, onDone: app.refresh }); return false; } }] : []),
    ]);
  }
  paintBar(false);
  const sharedLine = shared ? h('p', { class: 'muted foot-note' }, t('share.byOwner', { owner: shared.owner, mode: modeWords(shared.mode) }) + ' · ' + t('share.notCounted')) : null;
  return { title: '', body: h('div', { class: 'page bk-page' }, sharedLine, bar.el, reviewCard, list.el) };
}
