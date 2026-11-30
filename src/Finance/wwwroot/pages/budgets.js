/* Planung › Budgets (PAGES.md "Planung › Budgets"): what a person means to spend. The list is grouped by period (budgets of different periods are never added up); a budget is a
 * tile with its meter, its words ("noch 120,00 € · 12 Tage", "überzogen um 20,00 €", "inkl. 25,00 € Übertrag") and, if bookings in another currency were left out, that. A tap opens
 * its dialog: the figures with the last six periods, the bookings it counts, and the fields (amount with a suggestion, period, scope, carry-over). */
import { t, tp, locale, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, switchField, formValues, emptyState, toast } from '/base/base.js';
import { openActions, attempt, loadInto, openAfterLoad } from '/feedback.js';
import { toolbar, meter, spark, avatar } from '/base/parts.js';
import { fmtMoney, moneyNode, readAmount, loadAll, send } from '/lib.js';
import { askCategory, loadCategories, loadMerchants, categoryMark } from '/assign.js';
import { planCapsule } from '/plan.js';
import { sharedPlanCard } from '/share-ui.js';

const PERIODS = ['weekly', 'biweekly', 'monthly', 'quarterly', 'yearly', 'pay_cycle', 'custom'];
const CARRY = ['off', 'positive', 'full'], STARTS = ['first', 'this_period', 'from_date'];

/** "Dezember 2026", "2026", "4. Quartal 2026", else the days: the period of a budget in words. */
function periodWords(b) {
  const start = new Date(b.periodStart + 'T00:00:00');
  if (b.period === 'monthly') return start.toLocaleDateString(locale(), { month: 'long', year: 'numeric' });
  if (b.period === 'yearly') return String(start.getFullYear());
  if (b.period === 'quarterly') return t('budget.quarter', { q: Math.floor(start.getMonth() / 3) + 1, year: start.getFullYear() });
  return `${fmtDay(b.periodStart)} – ${fmtDay(b.periodEnd)}`;
}

/** The words under a budget's meter. */
function line(b) {
  const left = Number(b.left);
  const main = left >= 0 ? t('budget.left', { left: fmtMoney(b.left, b.currency), days: b.daysLeft }) : t('budget.over', { over: fmtMoney(Math.abs(left), b.currency) });
  return [main, Number(b.carriedIn) !== 0 ? t('budget.carryIn', { amount: fmtMoney(b.carriedIn, b.currency) }) : null,
    b.state === 'unknown' ? t('budget.unknown') : null,
    ...b.otherCurrencies.map((o) => tp('budget.other', o.bookings, { currency: o.currency }))].filter(Boolean).join(' · ');
}

const toneOf = (b) => (b.percent >= 100 ? 'danger' : b.percent >= 80 ? 'warn' : undefined);
const meterOf = (b) => meter({ value: Number(b.spent), max: Number(b.effective) > 0 ? Number(b.effective) : 1, label: b.name, text: `${fmtMoney(b.spent, b.currency)} / ${fmtMoney(b.effective, b.currency)}`, tone: toneOf(b), bare: true });

export async function budgetDialog({ budget, data, accounts, collections, onDone }) {
  const b = budget || { period: 'monthly', carry: 'off', carryStart: 'first', isActive: true, currency: accounts[0] ? accounts[0].currency : 'EUR', scope: { categories: [], accounts: [], merchants: [], collections: [] } };
  const scope = { categories: b.scope.categories.map((c) => c.id), accounts: [...b.scope.accounts], merchants: [...b.scope.merchants], collections: [...b.scope.collections] };
  const kinds = {
    categories: { label: t('budget.scope.categories'), name: (id) => data.cats.name(id) || '?', options: () => [] },
    accounts: { label: t('budget.scope.accounts'), name: (id) => (accounts.find((a) => a.id === id) || { name: '?' }).name, options: () => accounts.map((a) => [a.id, a.name]) },
    merchants: { label: t('budget.scope.merchants'), name: (id) => (data.merchants.get(id) || { name: '?' }).name, options: () => [...data.merchants.values()].sort((x, y) => x.name.localeCompare(y.name)).map((m) => [m.id, m.name]) },
    collections: { label: t('budget.scope.collections'), name: (id) => (collections.find((c) => c.id === id) || { name: '?' }).name, options: () => collections.map((c) => [c.id, c.name]) },
  };
  const scopeBox = h('div', { class: 'stack s' });
  function paintScope() {
    scopeBox.replaceChildren(...Object.entries(kinds).map(([kind, k]) => {
      const free = k.options().filter(([id]) => !scope[kind].includes(id));
      const add = kind === 'categories'
        ? async () => { const chosen = await askCategory({ cats: data.cats, multiple: true, selected: scope.categories, title: k.label, reload: async () => (data.cats = await loadCategories()) }); if (chosen !== undefined) { scope.categories = chosen.value; paintScope(); } }
        : (e) => openActions(e.currentTarget, free.map(([id, label]) => ({ label, run: () => { scope[kind].push(id); paintScope(); } })));
      return h('div', { class: 'bk-field' }, h('span', { class: 'label', text: k.label }), h('div', { class: 'chips bk-field-body' },
        scope[kind].map((id) => h('span', { class: 'chip on list-bar-chip' }, h('span', { text: k.name(id) }),
          h('button', { class: 'chip-x', type: 'button', 'aria-label': t('toolbar.remove', { name: k.name(id) }), onclick: () => { scope[kind] = scope[kind].filter((x) => x !== id); paintScope(); } }, icon('x')))),
        kind === 'categories' || free.length ? h('button', { class: 'chip', type: 'button', 'aria-label': t('budget.scope.add', { kind: k.label }), onclick: add }, icon('plus')) : null));
    }), scope.categories.length + scope.accounts.length + scope.merchants.length + scope.collections.length ? null : h('p', { class: 'muted', text: t('budget.scope.all') }));
  }
  paintScope();
  const hint = h('p', { class: 'field-hint', hidden: true });
  const form = h('form', { class: 'form' },
    field({ label: t('budget.name'), name: 'name', value: b.name || '', maxlength: 100, required: true, autocomplete: 'off' }),
    h('div', { class: 'bk-two' }, field({ label: t('budget.amount'), name: 'amount', inputmode: 'decimal', value: b.amount || '', required: true, autocomplete: 'off' }),
      field({ label: t('budget.currency'), name: 'currency', value: b.currency, maxlength: 3, autocomplete: 'off' })),
    h('div', null, h('button', { class: 'btn mini', type: 'button', onclick: (e) => attempt(e.currentTarget, async () => {
      const v = formValues(form);
      {
        const s = await api('POST', '/api/budgets/suggest', { currency: (v.currency || '').toUpperCase(), period: v.period, anchorOn: v.anchorOn || null, lengthDays: Number(v.lengthDays) || null, categories: scope.categories.map((id) => ({ id, includeChildren: true })), accounts: scope.accounts, merchants: scope.merchants, collections: scope.collections });
        if (!s.periodsUsed) { hint.textContent = t('budget.suggestNone'); hint.hidden = false; return; }
        form.elements.amount.value = s.suggested;
        hint.textContent = t('budget.suggestUsed', { n: s.periodsUsed }); hint.hidden = false;
      }
    }) }, icon('spark'), t('budget.suggest')), hint),
    field({ label: t('budget.period'), name: 'period', type: 'select', value: b.period, options: PERIODS.map((p) => [p, t('budget.period.' + p)]), search: false, onchange: () => showFields() }),
    field({ label: t('budget.payDay'), name: 'anchorOn', type: 'date', value: b.anchorOn || '', hint: t('budget.anchorHint') }),
    field({ label: t('budget.length'), name: 'lengthDays', type: 'number', min: 1, max: 3660, value: b.lengthDays || '' }),
    h('div', { class: 'stack s' }, h('span', { class: 'label', text: t('budget.scope') }), scopeBox),
    h('div', { class: 'bk-two' }, field({ label: t('budget.startsOn'), name: 'startsOn', type: 'date', value: b.startsOn || '' }), field({ label: t('budget.endsOn'), name: 'endsOn', type: 'date', value: b.endsOn || '' })),
    field({ label: t('budget.carry'), name: 'carry', type: 'select', value: b.carry, options: CARRY.map((c) => [c, t('budget.carry.' + c)]), search: false, onchange: () => showFields() }),
    field({ label: t('budget.carryStart'), name: 'carryStart', type: 'select', value: b.carryStart, options: STARTS.map((s) => [s, t('budget.carryStart.' + s)]), search: false, onchange: () => showFields() }),
    field({ label: t('budget.carryFrom'), name: 'carryFrom', type: 'date', value: b.carryFrom || '' }),
    switchField({ label: t('budget.active'), name: 'isActive', checked: b.isActive }));
  const wrap = (name) => form.querySelector(`[data-field="${name}"]`);
  function showFields() {
    const v = formValues(form);
    wrap('anchorOn').hidden = !['pay_cycle', 'custom'].includes(v.period);
    wrap('lengthDays').hidden = v.period !== 'custom';
    wrap('carryStart').hidden = v.carry === 'off';
    wrap('carryFrom').hidden = v.carry === 'off' || v.carryStart !== 'from_date';
    wrap('anchorOn').querySelector('label').textContent = v.period === 'custom' ? t('budget.firstDay') : t('budget.payDay');
  }
  showFields();
  const top = h('div', { class: 'stack s' });
  if (budget) {
    top.append(meterOf(b).el, h('p', { class: 'muted', text: `${periodWords(b)} · ${line(b)}` }));
    if (b.history) top.append(h('div', { class: 'contract-spark' }, spark(b.history.map((p) => Number(p.spent)), { label: t('budget.sparkLabel') }).el));
    // what counts toward the budget: a skeleton of three lines holds the room, a failure says why and can be tried again
    const counted = h('div', { class: 'stack s' });
    top.append(counted);
    loadInto(counted, { lines: 3, load: () => api('GET', `/api/budgets/${b.id}/bookings?limit=8`), render: ({ items }) => (items.length ? [h('h3', { class: 'section-title', text: t('budget.counted') }), h('ul', { class: 'list' }, items.map((x) => h('li', null, h('div', { class: 'row' },
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: x.counterparty || x.purpose || t('booking.noName') }), h('span', { class: 'row-sub', text: fmtDay(x.day) })), h('span', { class: 'row-end' }, moneyNode(x.amount, x.currency))))))] : null) });
  }
  const save = async () => {
    const v = formValues(form);
    const body = { name: v.name, amount: readAmount(v.amount), currency: (v.currency || '').toUpperCase(), period: v.period, anchorOn: v.anchorOn || null, lengthDays: v.period === 'custom' ? Number(v.lengthDays) || null : null,
      startsOn: v.startsOn || null, endsOn: v.endsOn || null, carry: v.carry, carryStart: v.carryStart, carryFrom: v.carryStart === 'from_date' ? v.carryFrom || null : null, isActive: v.isActive,
      categories: scope.categories.map((id) => ({ id, includeChildren: true })), accounts: scope.accounts, merchants: scope.merchants, collections: scope.collections };
    if (!await send(form, () => api(budget ? 'PUT' : 'POST', '/api/budgets' + (budget ? '/' + budget.id : ''), body))) return false;
    toast(t(budget ? 'budget.saved' : 'budget.added'), { kind: 'ok' });
    onDone();
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('budget.deleteTitle'), text: t('budget.deleteText', { name: budget.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/budgets/' + budget.id);
    toast(t('budget.deleted'), { kind: 'ok' });
    location.hash = '#/budgets';
    onDone();
  };
  const dialog = openDialog({ title: budget ? budget.name : t('budget.new'), body: h('div', { class: 'stack' }, top, form), size: 'm', onClose: () => { if (location.hash.startsWith('#/budgets/')) location.hash = '#/budgets'; },
    actions: [...(budget ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

export async function budgetsPage(app, { id } = {}) {
  const [budgets, cats, merchants, accounts, collections] = await Promise.all([api('GET', '/api/budgets'), loadCategories(), loadMerchants(), loadAll('/api/accounts'), api('GET', '/api/collections').then((r) => r.items)]);
  const data = { cats, merchants };
  let query = '';
  const open = (b) => openAfterLoad({ title: b.name, load: () => api('GET', '/api/budgets/' + b.id), open: (budget) => budgetDialog({ budget, data, accounts, collections, onDone: app.refresh }) });
  const mark = (b) => (b.scope.categories.length === 1 ? categoryMark(cats, b.scope.categories[0].id) : avatar({ name: b.name, icon: 'piggy', cat: 4 }));
  const tile = (b) => h('li', null, h('button', { class: 'row row-button budget-tile' + (b.isActive ? '' : ' archived'), type: 'button', onclick: () => open(b) }, mark(b),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: b.name }), h('span', { class: 'row-sub', text: periodWords(b) }), meterOf(b).el, h('span', { class: 'row-sub', text: line(b) })),
    h('span', { class: 'row-end' }, h('span', { class: 'muted', text: Math.round(b.percent) + ' %' }))));
  // a total only inside a group of one period and one currency, and not for a single budget
  const total = (items, currency) => {
    const sum = (key) => items.reduce((s, b) => s + Number(b[key]), 0);
    return h('li', null, h('div', { class: 'row budget-total' }, h('span', { class: 'row-main' }, h('span', { class: 'row-sub', text: t('budget.total', { budgeted: fmtMoney(sum('effective'), currency), spent: fmtMoney(sum('spent'), currency), left: fmtMoney(sum('left'), currency) }) }))));
  };
  const list = h('div', { class: 'stack l' });
  const paint = () => {
    const shown = budgets.items.filter((b) => !query || b.name.toLowerCase().includes(query.toLowerCase()));
    if (!shown.length) {
      list.replaceChildren(budgets.items.length ? h('p', { class: 'muted foot-note', text: t('budgets.noneHere') })
        : emptyState({ icon: 'piggy', title: t('budgets.empty.title'), text: t('budgets.empty.text'), action: { label: t('budget.newShort'), icon: 'plus', run: () => budgetDialog({ data, accounts, collections, onDone: app.refresh }) } }));
      return;
    }
    const groups = [...Map.groupBy(shown, (b) => b.period)];
    list.replaceChildren(...groups.map(([period, items]) => h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('budget.group.' + period) }),
      h('section', { class: 'panel' }, h('ul', { class: 'list pad-x pad-b pad-t' }, [...items.map(tile), items.length > 1 && new Set(items.map((b) => b.currency)).size === 1 ? total(items, items[0].currency) : null])))),
    h('p', { class: 'muted foot-note', text: t('budgets.overlap') }));
  };
  const bar = toolbar({ label: t('plan.budgets'), search: { label: t('common.search'), placeholder: t('budgets.search'), onInput: (v) => { query = v.trim(); paint(); } }, filters: [] });
  paint();
  app.bar([{ label: t('budget.newShort'), icon: 'plus', kind: 'primary', run: () => { budgetDialog({ data, accounts, collections, onDone: app.refresh }); return false; } }]);
  const wanted = id ? budgets.items.find((b) => b.id === id) : null;
  if (wanted) setTimeout(() => open(wanted), 0);
  // other people's budgets that count only accounts shared with the person: full with the owner's figures, or "Teilzugriff" without any; read-only (ARCHITECTURE 17.4)
  const sharedTile = (b) => h('div', { class: 'row budget-tile' }, avatar({ name: b.name, icon: 'piggy', cat: 4 }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: b.name }), h('span', { class: 'row-sub', text: [t('share.sharedBy', { owner: b.owner }), b.visibility === 'full' ? periodWords(b) : t('budget.group.' + b.period)].join(' · ') }),
      b.visibility === 'full' ? [meterOf(b).el, h('span', { class: 'row-sub', text: Number(b.left) >= 0 ? t('budget.left', { left: fmtMoney(b.left, b.currency), days: b.daysLeft }) : t('budget.over', { over: fmtMoney(Math.abs(Number(b.left)), b.currency) }) })]
        : h('span', { class: 'row-sub', text: t('share.partial') })));
  return { title: '', body: h('div', { class: 'page narrow stack l' }, planCapsule('budgets'), bar.el, list, sharedPlanCard(budgets.shared || [], sharedTile)) };
}
