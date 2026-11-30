/* Planung › Verträge (PAGES.md "Planung › Verträge"): what comes back. At the top the cost per month and year of the fixed costs, a card of proposals the app found in the
 * bookings (the person says yes or no), a card of price changes, then the list of contracts as soft tiles with their marks; a tap opens the dialog (Allgemein, Laufzeit und
 * Kündigung, Zahlungen). A merge is a dialog of its own. Detection never makes a contract by itself. */
import { t, tp, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, segmented, switchField, formValues, emptyState, badge, toast, errorText, ApiError } from '/base/base.js';
import { toolbar, chips, numberBox, numberStrip, foldCard, avatar, spark } from '/base/parts.js';
import { fmtMoney, moneyNode, readAmount, today, loadAll, send } from '/lib.js';
import { askCategory, loadCategories, categoryChip, loadMerchants } from '/assign.js';
import { attempt, loadInto } from '/feedback.js';
import { planCapsule, contractMark, cycleText, CYCLES } from '/plan.js';
import { sharedPlanCard } from '/share-ui.js';

const UNITS = ['days', 'weeks', 'months'];
const daysUntil = (day) => Math.round((new Date(day + 'T00:00:00') - new Date(today() + 'T00:00:00')) / 86400000);

/** The quiet marks of a contract, in the one look of the marks. */
function marks(c) {
  return [
    c.cancelBy && daysUntil(c.cancelBy) >= 0 && daysUntil(c.cancelBy) <= 60 ? badge(t('contract.cancelBy', { day: fmtDay(c.cancelBy) }), 'warn') : null,
    c.missingSince ? badge(t('contract.missing'), 'warn') : null,
    c.cancelState === 'confirmed' ? badge(t('contract.cancelled')) : null,
    !c.countsAsFixedCost ? badge(t('contract.notFixed')) : null,
    c.ended ? badge(t('contract.ended')) : null,
  ].filter(Boolean);
}

/** Make or change a contract. `data` are the categories and merchants, `accounts` all accounts. onDone() draws the page again. */
export async function contractDialog({ contract, data, accounts, onDone, prefill }) {
  const c = contract || { direction: 'expense', cycle: 'monthly', interval: 1, currency: accounts[0] ? accounts[0].currency : 'EUR', isActive: true, countsAsFixedCost: true, cancelState: 'none', ...(prefill || {}) };
  const state = { categoryId: c.categoryId || null, direction: c.direction };
  const categoryRow = h('div', { class: 'bk-field' });
  const paintCategory = () => categoryRow.replaceChildren(h('span', { class: 'label', text: t('contract.category') }), h('div', { class: 'bk-field-body' },
    categoryChip(data.cats, state.categoryId, { onClick: async () => { const chosen = await askCategory({ cats: data.cats, value: state.categoryId, reload: async () => (data.cats = await loadCategories()) }); if (chosen !== undefined) { state.categoryId = chosen.value; paintCategory(); } } })));
  paintCategory();
  const cancelDay = c.cancelBy ? h('p', { class: 'field-hint', text: t('contract.cancelByLine', { day: fmtDay(c.cancelBy) }) }) : null;
  const form = h('form', { class: 'form' },
    h('h3', { class: 'section-title', text: t('contract.general') }),
    field({ label: t('contract.name'), name: 'name', value: c.name || '', maxlength: 100, required: true, autocomplete: 'off' }),
    field({ label: t('contract.matchText'), name: 'matchText', value: c.matchText || '', maxlength: 100, autocomplete: 'off', hint: t('contract.matchTextHint') }),
    segmented({ name: 'direction', label: t('contract.direction'), value: c.direction, options: [['expense', t('contract.expense')], ['income', t('contract.income')]], onchange: (v) => { state.direction = v; } }),
    h('div', { class: 'bk-two' }, field({ label: t('contract.amount'), name: 'amount', inputmode: 'decimal', value: c.amount || '', required: true, autocomplete: 'off' }),
      field({ label: t('contract.currency'), name: 'currency', value: c.currency, maxlength: 3, autocomplete: 'off' })),
    h('div', { class: 'bk-two' }, field({ label: t('contract.every'), name: 'interval', type: 'number', min: 1, max: 52, value: c.interval || 1, required: true }),
      field({ label: t('contract.cycle'), name: 'cycle', type: 'select', value: c.cycle, options: CYCLES.map((x) => [x, t('cycle.unit.' + x)]), search: false })),
    field({ label: t('contract.anchor'), name: 'anchorOn', type: 'date', value: c.anchorOn || today(), required: true, hint: t('contract.anchorHint') }),
    field({ label: t('contract.account'), name: 'accountId', type: 'select', value: c.accountId || '', options: [['', t('contract.noAccount')], ...accounts.map((a) => [a.id, a.name])], search: accounts.length > 10 }),
    categoryRow,
    switchField({ label: t('contract.fixed'), hint: t('contract.fixedHint'), name: 'countsAsFixedCost', checked: c.countsAsFixedCost }),
    field({ label: t('contract.endsOn'), name: 'endsOn', type: 'date', value: c.endsOn || '' }),
    h('h3', { class: 'section-title', text: t('contract.term') }),
    field({ label: t('contract.minTerm'), name: 'minTermEndsOn', type: 'date', value: c.minTermEndsOn || '' }),
    h('div', { class: 'bk-two' }, field({ label: t('contract.notice'), name: 'noticeValue', type: 'number', min: 0, max: 3650, value: c.noticeValue ?? '' }),
      field({ label: t('contract.noticeUnit'), name: 'noticeUnit', type: 'select', value: c.noticeUnit || 'months', options: UNITS.map((u) => [u, t('contract.unit.' + u)]), search: false })),
    switchField({ label: t('contract.autoRenews'), name: 'autoRenews', checked: !!c.autoRenews }),
    cancelDay,
    field({ label: t('contract.cancelState'), name: 'cancelState', type: 'select', value: c.cancelState, options: ['none', 'planned', 'sent', 'confirmed'].map((s) => [s, t('contract.state.' + s)]), search: false }),
    h('div', { class: 'bk-two' }, field({ label: t('contract.sentOn'), name: 'cancelSentOn', type: 'date', value: c.cancelSentOn || '' }), field({ label: t('contract.confirmedOn'), name: 'cancelConfirmedOn', type: 'date', value: c.cancelConfirmedOn || '' })),
    field({ label: t('contract.customer'), name: 'customerNumber', value: c.customerNumber || '', maxlength: 100, autocomplete: 'off' }),
    field({ label: t('contract.contact'), name: 'contact', value: c.contact || '', maxlength: 300, autocomplete: 'off' }),
    field({ label: t('contract.note'), name: 'note', type: 'textarea', rows: 3, value: c.note || '', maxlength: 2000 }));
  const payments = h('div', { class: 'stack s' });
  if (contract) {
    // the payments: a skeleton of three lines holds the room, a failure says why and can be tried again
    loadInto(payments, { lines: 3, load: () => api('GET', `/api/bookings?contractId=${contract.id}&limit=12`), render: ({ items }) => {
      if (!items.length) return null;
      const values = [...items].reverse().map((b) => Math.abs(Number(b.amount)));
      return [h('h3', { class: 'section-title', text: t('contract.payments') }), h('div', { class: 'contract-spark' }, spark(values, { label: t('contract.sparkLabel') }).el),
        h('ul', { class: 'list' }, items.slice(0, 6).map((b) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: fmtDay(b.day) }), h('span', { class: 'row-sub', text: b.counterparty })), h('span', { class: 'row-end' }, moneyNode(b.amount, b.currency))))))];
    } });
  }
  const body = (extra) => ({ name: extra.name, matchText: extra.matchText || '', direction: state.direction, amount: readAmount(extra.amount), currency: (extra.currency || '').toUpperCase(), cycle: extra.cycle, interval: Number(extra.interval) || 1, anchorOn: extra.anchorOn,
    endsOn: extra.endsOn || null, accountId: extra.accountId || null, categoryId: state.categoryId, countsAsFixedCost: extra.countsAsFixedCost, minTermEndsOn: extra.minTermEndsOn || null,
    noticeValue: extra.noticeValue === '' || extra.noticeValue === undefined ? null : Number(extra.noticeValue), noticeUnit: extra.noticeValue === '' ? null : extra.noticeUnit, autoRenews: extra.autoRenews,
    cancelState: extra.cancelState, cancelSentOn: extra.cancelSentOn || null, cancelConfirmedOn: extra.cancelConfirmedOn || null, customerNumber: extra.customerNumber, contact: extra.contact, note: extra.note, isActive: c.isActive });
  const save = async (override = {}) => {
    const v = formValues(form);
    if (!await send(form, () => api(contract ? 'PUT' : 'POST', '/api/contracts' + (contract ? '/' + contract.id : ''), { ...body(v), ...override }))) return false;
    toast(t(contract ? 'contract.saved' : 'contract.added'), { kind: 'ok' });
    onDone();
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('contract.deleteTitle'), text: t('contract.deleteText', { name: contract.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/contracts/' + contract.id);
    toast(t('contract.deleted'), { kind: 'ok' });
    location.hash = '#/contracts';
    onDone();
  };
  const dialog = openDialog({ title: contract ? contract.name : t('contract.new'), body: h('div', { class: 'stack' }, form, payments), onClose: () => { if (location.hash.startsWith('#/contracts/')) location.hash = '#/contracts'; },
    actions: [
      ...(contract ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove },
        { label: t(c.isActive ? 'contract.end' : 'contract.reactivate'), icon: c.isActive ? 'pause' : 'play', kind: 'ghost', side: 'start', run: () => save({ isActive: !c.isActive }) }] : []),
      { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: () => save() }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/** Zusammenführen: one survivor and the contracts that are the same one; a preview says how many payments move, then the merge. */
function mergeDialog({ contracts, onDone }) {
  const state = { survivor: null, absorbed: new Set() };
  const preview = h('p', { class: 'muted' });
  const rows = h('ul', { class: 'list' });
  function paint() {
    const radio = (c) => h('label', { class: 'check' }, h('input', { type: 'radio', name: 'survivor', checked: state.survivor === c.id, 'aria-label': t('contract.keepThis', { name: c.name }), onchange: () => { state.survivor = c.id; state.absorbed.delete(c.id); refresh(); } }));
    const tick = (c) => h('label', { class: 'check' }, h('input', { type: 'checkbox', disabled: state.survivor === c.id, checked: state.absorbed.has(c.id), 'aria-label': t('contract.absorbThis', { name: c.name }),
      onchange: (e) => { if (e.target.checked) state.absorbed.add(c.id); else state.absorbed.delete(c.id); refresh(); } }));
    rows.replaceChildren(...contracts.map((c) => h('li', null, h('div', { class: 'row' },
      h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.name }), h('span', { class: 'row-sub', text: `${cycleText(c.cycle, c.interval)} · ${fmtMoney(c.amount, c.currency)}` })),
      h('span', { class: 'row-end' }, radio(c), tick(c))))));
  }
  async function refresh() {
    paint();
    if (!state.survivor || !state.absorbed.size) { preview.textContent = t('contract.mergeHint'); return; }
    try { const p = await api('POST', '/api/contracts/merge', { survivorId: state.survivor, absorbedIds: [...state.absorbed], preview: true }); preview.textContent = tp('contract.mergeMoves', p.bookings); }
    catch (e) { preview.textContent = errorText(e); }
  }
  refresh();
  openDialog({ title: t('contract.merge'), size: 'm', body: h('div', { class: 'stack s' }, h('p', { class: 'muted', text: t('contract.mergeText') }), rows, preview),
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('contract.mergeDo'), kind: 'primary', run: async () => {
      if (!state.survivor || !state.absorbed.size) return false;
      await api('POST', '/api/contracts/merge', { survivorId: state.survivor, absorbedIds: [...state.absorbed], preview: false });
      toast(t('contract.merged'), { kind: 'ok' });
      onDone();
    } }] });
}

export async function contractsPage(app, { id } = {}) {
  const [contracts, proposals, changes, summary, cats, merchants, accounts] = await Promise.all([api('GET', '/api/contracts'), api('GET', '/api/contracts/proposals'), api('GET', '/api/contracts/price-changes'),
    api('GET', '/api/contracts/summary'), loadCategories(), loadMerchants(), loadAll('/api/accounts')]);
  const data = { cats, merchants };
  let state = 'active', query = '';
  // a button of a tile: busy while it works, a toast with the result or the reason (and a retry), then the page is drawn again
  const guard = (button, fn, ok) => attempt(button, async () => { await fn(); app.refresh(); }, ok);

  const boxes = summary.items.flatMap((s) => [
    numberBox({ icon: 'coins', value: fmtMoney(s.perMonth, s.currency), label: t('contract.perMonth') + (summary.items.length > 1 ? ' · ' + s.currency : '') }),
    numberBox({ icon: 'chart', value: fmtMoney(s.perYear, s.currency), label: t('contract.perYear') + (summary.items.length > 1 ? ' · ' + s.currency : '') }),
  ]);

  const proposalTile = (p) => h('li', null, h('div', { class: 'row proposal-row' }, avatar({ name: p.name }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: p.name }),
      h('span', { class: 'row-sub', text: [cycleText(p.cycle, p.interval), fmtMoney(p.amount, p.currency), tp('contract.proposalPayments', p.payments), t(p.sure ? 'contract.sure' : 'contract.likely')].join(' · ') })),
    h('span', { class: 'row-end' },
      h('button', { class: 'btn mini primary', type: 'button', onclick: (e) => guard(e.currentTarget, async () => { await api('POST', '/api/contracts/proposals/accept', { providerKey: p.providerKey, currency: p.currency, direction: p.direction, cycle: p.cycle, interval: p.interval, amount: Number(p.amount) }); }, t('contract.added')) }, t('contract.proposalYes')),
      h('button', { class: 'btn mini', type: 'button', onclick: (e) => guard(e.currentTarget, () => api('POST', '/api/contracts/proposals/dismiss', { providerKey: p.providerKey, currency: p.currency }), t('contract.proposalDismissed')) }, t('contract.proposalNo')))));
  const proposalCard = proposals.items.length ? foldCard({ title: t('contract.proposals'), sub: tp('contract.proposalCount', proposals.items.length), body: () => h('ul', { class: 'list pad-x' }, proposals.items.map(proposalTile)), open: true }).el : null;

  const changeTile = (c) => h('li', null, h('div', { class: 'row proposal-row' }, h('span', { class: 'row-lead' }, icon('refresh')),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.contractName }), h('span', { class: 'row-sub', text: t('contract.priceChange', { from: fmtMoney(c.oldAmount, c.currency), to: fmtMoney(c.newAmount, c.currency), percent: (c.percent > 0 ? '+' : '') + String(c.percent).replace('.', ',') }) })),
    h('span', { class: 'row-end' },
      h('button', { class: 'btn mini primary', type: 'button', onclick: (e) => guard(e.currentTarget, () => api('POST', `/api/contracts/price-changes/${c.id}/confirm`), t('contract.priceConfirmed')) }, t('contract.priceYes')),
      h('button', { class: 'btn mini', type: 'button', onclick: (e) => guard(e.currentTarget, () => api('POST', `/api/contracts/price-changes/${c.id}/ignore`), t('contract.priceIgnored')) }, t('contract.priceNo')))));
  const changeCard = changes.items.length ? h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('contract.priceChanges') }), h('ul', { class: 'list pad-x pad-b' }, changes.items.map(changeTile))) : null;

  const open = (c) => contractDialog({ contract: c, data, accounts, onDone: app.refresh });
  const tile = (c) => h('li', null, h('button', { class: 'row row-button' + (c.ended ? ' archived' : ''), type: 'button', onclick: () => open(c) }, contractMark(c, data),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.name }),
      h('span', { class: 'row-sub bk-sub contract-sub' }, h('span', { class: 'bk-sub-text', text: [cycleText(c.cycle, c.interval), c.nextDay ? t('contract.next', { day: fmtDay(c.nextDay) }) : null].filter(Boolean).join(' · ') }), marks(c))),
    h('span', { class: 'row-end' }, moneyNode(c.direction === 'income' ? c.amount : -c.amount, c.currency))));
  const list = h('div', { class: 'stack l' });
  const paint = () => {
    const shown = contracts.items.filter((c) => (state === 'ended' ? c.ended : state === 'income' ? !c.ended && c.direction === 'income' : !c.ended && c.direction === 'expense') && (!query || c.name.toLowerCase().includes(query.toLowerCase())));
    list.replaceChildren(shown.length ? h('section', { class: 'panel' }, h('ul', { class: 'list pad-x pad-b pad-t' }, shown.map(tile)))
      : contracts.items.length ? h('p', { class: 'muted foot-note', text: t('contract.noneHere') })
        : emptyState({ icon: 'receipt', title: t('contracts.empty.title'), text: t('contracts.empty.text'), action: { label: t('contract.newShort'), icon: 'plus', run: () => contractDialog({ data, accounts, onDone: app.refresh }) } }));
  };
  const bar = toolbar({ label: t('plan.contracts'), search: { label: t('common.search'), placeholder: t('contracts.search'), onInput: (v) => { query = v.trim(); paint(); } }, filters: [] });
  const filter = chips({ label: t('contracts.filter'), value: state, items: ['active', 'ended', 'income'].map((s) => ({ value: s, label: t('contracts.state.' + s) })), onchange: (v) => { state = v; paint(); } });
  paint();
  app.bar([
    ...(contracts.items.length > 1 ? [{ label: t('contract.merge'), icon: 'arrows', kind: 'ghost', run: () => { mergeDialog({ contracts: contracts.items, onDone: app.refresh }); return false; } }] : []),
    { label: t('contract.newShort'), icon: 'plus', kind: 'primary', run: () => { contractDialog({ data, accounts, onDone: app.refresh }); return false; } },
  ]);
  const wanted = id ? contracts.items.find((c) => c.id === id) : null;
  if (wanted) setTimeout(() => open(wanted), 0);
  // contracts of other people paid from accounts shared with the person: full with amount and dates, or "Teilzugriff" with the name and the cycle only; read-only (ARCHITECTURE 17.4)
  const sharedTile = (c) => h('div', { class: 'row' }, avatar({ name: c.name }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.name }),
      h('span', { class: 'row-sub', text: [t('share.sharedBy', { owner: c.owner }), cycleText(c.cycle, c.interval), c.visibility === 'full' && c.nextDay ? t('contract.next', { day: fmtDay(c.nextDay) }) : null, c.visibility === 'partial' ? t('share.partial') : null].filter(Boolean).join(' · ') })),
    c.visibility === 'full' ? h('span', { class: 'row-end' }, moneyNode(c.direction === 'income' ? c.amount : -c.amount, c.currency)) : null);
  return { title: '', body: h('div', { class: 'page narrow stack l' }, planCapsule('contracts'), boxes.length ? numberStrip(boxes, t('contract.numbers')) : null, proposalCard, changeCard, bar.el, filter, list, sharedPlanCard(contracts.shared || [], sharedTile)) };
}
