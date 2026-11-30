/* Planung › Prognose (PAGES.md, ARCHITECTURE 16.3): the balance of the liquid accounts as a plan from what is known (contracts, income, what is pending, the rest of every budget), with a band
 * between "budgets used up" and "only the fixed payments". Solid for 90 days, dashed beyond; every figure says "voraussichtlich". The scenario (a contract left out, a one-off payment) and the
 * horizon are in the address (#/forecast/h=90&skip=…&extra=2027-02-03:-800), so it can be linked and nothing is left behind. Every move names where it comes from. */
import { t, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, field, switchField, formValues, emptyState, skeleton } from '/base/base.js';
import { failure } from '/feedback.js';
import { chips, numberBox, numberStrip, avatar } from '/base/parts.js';
import { fmtMoney, readAmount, loadAll, missingWords, today } from '/lib.js';
import { lineChart } from '/wealth-chart.js';
import { planCapsule } from '/plan.js';

const HORIZONS = [[30, 'forecast.h30'], [90, 'forecast.h90'], [365, 'forecast.h365']];
const MAX_DAYS = 3650, SOLID = 90;
const keep = ['h', 'acc', 'skip', 'extra', 'day'];
const MARKS = { contract: ['arrows', 4], budget: ['piggy', 2], pending: ['clock', 6], extra: ['plus', 1] };

const link = (state, patch) => {
  const next = { ...state, ...patch }, q = new URLSearchParams();
  for (const k of keep) if (next[k]) q.set(k, next[k]);
  return '#/forecast/' + q;
};
const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const addDays = (day, n) => { const d = new Date(day + 'T00:00:00'); d.setDate(d.getDate() + n); return iso(d); };

export async function forecastPage(app, params) {
  const q = new URLSearchParams(params.q || '');
  const state = Object.fromEntries(keep.map((k) => [k, q.get(k) || '']));
  const days = Math.min(MAX_DAYS, Math.max(30, Number(state.h) || 90));
  const go = (patch) => { location.hash = link(state, patch); };
  const query = new URLSearchParams({ to: addDays(today(), days) });
  for (const [k, name] of [['acc', 'accounts'], ['skip', 'skip'], ['extra', 'extra']]) if (state[k]) query.set(name, state[k]);
  const [a, accounts, contracts] = await Promise.all([api('GET', '/api/forecast?' + query), loadAll('/api/accounts'), api('GET', '/api/contracts?state=active')]);
  const currency = a.currency;
  const contractName = (id) => (contracts.items.find((c) => c.id === id) || { name: '?' }).name;
  const accountName = (id) => (accounts.find((x) => x.id === id) || { name: '?' }).name;
  const scenarioOn = !!(state.skip || state.extra);

  const bar = () => app.bar([{ label: t('forecast.whatIf'), icon: 'spark', kind: 'primary', run: () => { whatIf(); return false; } }]);
  bar();
  if (!a.start.length && !a.points.some((p) => Number(p.plan) !== 0)) {
    return { title: '', body: h('div', { class: 'page narrow stack l' }, planCapsule('forecast'), emptyState({ icon: 'chart', title: t('forecast.empty.title'), text: t('forecast.empty.text'), action: { label: t('nav.accounts'), icon: 'wallet', run: () => { location.hash = '#/accounts'; } } })) };
  }

  // ---- the toolbar: the horizon, "+ 1 Jahr", the accounts, and the scenario in use
  const horizon = chips({ label: t('forecast.horizon'), items: HORIZONS.map(([d, k]) => ({ value: String(d), label: t(k) })), value: HORIZONS.some(([d]) => d === days) ? String(days) : '', onchange: (v) => go({ h: v, day: '' }) });
  const more = days < MAX_DAYS ? h('button', { class: 'chip', type: 'button', onclick: () => go({ h: String(Math.min(MAX_DAYS, Math.max(365, days) + 365)), day: '' }) }, icon('plus'), t('forecast.plusYear')) : null;
  const extras = state.extra ? state.extra.split(',').map((x) => x.split(':')) : [];
  const removable = (label, onRemove) => h('span', { class: 'chip on list-bar-chip' }, h('span', { text: label }), h('button', { class: 'chip-x', type: 'button', 'aria-label': t('toolbar.remove', { name: label }), onclick: onRemove }, icon('x')));
  const scenarioChips = [
    ...(state.skip ? state.skip.split(',') : []).map((id) => removable(t('forecast.without', { name: contractName(id) }), () => go({ skip: state.skip.split(',').filter((x) => x !== id).join(',') }))),
    ...extras.map(([day, amount], i) => removable(t('forecast.once', { amount: fmtMoney(amount, currency, { sign: true }), day: fmtDay(day) }), () => go({ extra: extras.filter((_, k) => k !== i).map((e) => e.join(':')).join(',') }))),
  ];
  const accountsChip = h('button', { class: 'chip' + (state.acc ? ' on' : ''), type: 'button', onclick: accountsDialog }, icon('wallet'), t('forecast.accounts'), state.acc ? ` · ${state.acc.split(',').length}` : '');
  const toolbar = h('div', { class: 'an-bar' }, horizon, h('div', { class: 'an-bar-row' }, accountsChip, more, ...scenarioChips));

  // ---- the chart: the plan is the line, the band reaches up to "only the fixed payments"
  const points = a.points.map((p) => ({ day: p.day, total: p.plan, upper: p.fixed, measured: true }));
  const selectedDay = state.day;
  const detail = h('section', { class: 'panel pad stack s' });
  const chart = lineChart({ label: t('forecast.title'), height: 220, tip: (p, c) => [fmtMoney(p.total, c), `${fmtDay(p.day)} · ${t('forecast.expected')}`], onSelect: (p) => { go({ day: p.day }); } });
  chart.update(points, [], currency, { dashedFrom: addDays(a.from, SOLID), selected: selectedDay ? points.findIndex((p) => p.day >= selectedDay) : -1 });
  const assumptionWords = a.assumptions.map((x) => t('forecast.assume.' + x.code, { name: x.code.startsWith('account') ? accountName(x.ref) : x.name || contractName(x.ref) }));
  const missing = a.missing.length ? t('forecast.missing', { what: missingWords(a.missing) }) : null;
  const legend = h('div', { class: 'stack s' },
    h('p', { class: 'wealth-sub' }, h('span', { text: `${t('forecast.edgeLow')} · ${t('forecast.edgeHigh')}` })),
    h('p', { class: 'wealth-sub', text: t('forecast.expectedNote') }),
    ...[missing, ...assumptionWords, days > SOLID ? t('forecast.dashed', { days: SOLID }) : null].filter(Boolean).map((x) => h('p', { class: 'wealth-sub', text: x })));
  const chartCard = h('section', { class: 'panel pad stack s' }, h('b', { text: t('forecast.title') }), chart.el, legend);

  // ---- the two figures and the warning
  const last = a.points[a.points.length - 1];
  const strip = numberStrip([
    numberBox({ icon: 'down', value: fmtMoney(a.lowest.plan, currency), label: `${t('forecast.lowest')} · ${fmtDay(a.lowest.day)}` }),
    numberBox({ icon: 'chart', value: fmtMoney(last.plan, currency), label: `${t('forecast.end')} · ${fmtDay(last.day)}` }),
  ], t('forecast.numbers'));
  const warning = a.firstNegative ? h('section', { class: 'panel pad stack s' }, h('div', { class: 'row' }, h('span', { class: 'row-lead' }, avatar({ icon: 'alert', cat: 3 })),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('forecast.negative', { day: fmtDay(a.firstNegative.day), amount: fmtMoney(Math.abs(Number(a.lowest.plan)), currency) }) }),
      h('button', { class: 'btn ghost mini', type: 'button', onclick: () => go({ day: a.firstNegative.day }) }, t('forecast.whatMoves'))))) : null;

  // ---- the moves of the day chosen (or of the next one that has any)
  const loadMoves = async () => {
    detail.replaceChildren(skeleton(3));
    try { await readMoves(); } catch (e) { detail.replaceChildren(failure(e, loadMoves)); }
  };
  async function readMoves() {
    // without a day the server names the first one with a move, under the same scenario and accounts as the chart
    const dq = new URLSearchParams({ to: query.get('to') });
    if (selectedDay) dq.set('day', selectedDay);
    for (const [k, name] of [['acc', 'accounts'], ['skip', 'skip'], ['extra', 'extra']]) if (state[k]) dq.set(name, state[k]);
    const { day, items } = await api('GET', '/api/forecast/day?' + dq);
    if (!day) { detail.replaceChildren(h('b', { text: t('forecast.moves') }), h('p', { class: 'wealth-sub', text: t('forecast.noMoves') })); return; }
    detail.replaceChildren(h('b', { text: `${t('forecast.moves')} · ${fmtDay(day)}` }),
      items.length ? h('ul', { class: 'list' }, items.map((m) => moveRow(m))) : h('p', { class: 'wealth-sub', text: t('forecast.noMoves') }));
  }
  const hrefOf = (m) => (m.source === 'contract' ? `#/contracts/${m.refId}` : m.source === 'budget' ? `#/budgets/${m.refId}` : m.source === 'pending' ? '#/bookings' : null);
  function moveRow(m) {
    const [symbol, cat] = MARKS[m.source] || MARKS.pending;
    const title = m.source === 'budget' ? t('forecast.budgetShare', { name: m.label, amount: fmtMoney(Math.abs(Number(m.amount)), m.currency) }) : m.source === 'extra' ? t('forecast.source.extra') : m.label;
    const inner = [h('span', { class: 'row-lead' }, avatar({ icon: symbol, cat })), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: title }), h('span', { class: 'row-sub', text: [t('forecast.source.' + m.source), m.late ? t('booking.late') : null, m.inPlan ? null : t('forecast.onlyUpper')].filter(Boolean).join(' · ') })),
      h('span', { class: 'row-end' }, h('span', { class: 'money' + (Number(m.amount) > 0 ? ' income' : ''), text: fmtMoney(m.amount, m.currency, { sign: true }) }))];
    const href = hrefOf(m);
    return h('li', { class: 'forecast-move' }, href ? h('a', { class: 'row link', href }, inner) : h('div', { class: 'row' }, inner));
  }
  loadMoves();

  function accountsDialog() {
    const picker = chips({ label: t('forecast.accounts'), items: accounts.filter((x) => x.isActive).map((x) => ({ value: x.id, label: x.name })), value: state.acc ? state.acc.split(',') : [], multiple: true });
    openDialog({ title: t('forecast.accounts'), size: 's', body: h('div', { class: 'stack s' }, h('p', { class: 'wealth-sub', text: t('forecast.accountsHint') }), picker), actions: [
      { label: t('filter.reset'), kind: 'ghost', side: 'start', run: () => go({ acc: '' }) }, { label: t('common.cancel'), kind: 'ghost' }, { label: t('filter.apply'), kind: 'primary', run: () => go({ acc: picker.get().join(',') }) }] });
  }
  function whatIf() {
    openDialog({ title: t('forecast.whatIf'), size: 's', body: h('div', { class: 'stack s' }, h('p', { class: 'wealth-sub', text: t('forecast.whatIfHint') }),
      h('button', { class: 'btn', type: 'button', onclick: skipDialog }, icon('arrows'), t('forecast.skipContract')), h('button', { class: 'btn', type: 'button', onclick: onceDialog }, icon('plus'), t('forecast.oncePayment'))), actions: [{ label: t('common.close'), kind: 'ghost' }] });
  }
  function skipDialog() {
    const picker = chips({ label: t('forecast.skipContract'), items: contracts.items.filter((c) => c.direction === 'expense' || c.direction === 'income').map((c) => ({ value: c.id, label: c.name })), value: state.skip ? state.skip.split(',') : [], multiple: true });
    openDialog({ title: t('forecast.skipContract'), size: 's', body: contracts.items.length ? picker : h('p', { class: 'wealth-sub', text: t('forecast.noContracts') }), actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('filter.apply'), kind: 'primary', run: () => go({ skip: picker.get().join(',') }) }] });
  }
  function onceDialog() {
    const form = h('form', { class: 'form' }, field({ label: t('filter.from'), name: 'day', type: 'date', value: addDays(today(), 7), required: true }),
      field({ label: t('forecast.amount'), name: 'amount', inputmode: 'decimal', required: true, autocomplete: 'off' }),
      switchField({ label: t('forecast.incoming'), name: 'incoming', checked: false }));
    openDialog({ title: t('forecast.oncePayment'), size: 's', body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('filter.apply'), kind: 'primary', run: () => {
      const v = formValues(form), amount = readAmount(v.amount);
      if (!v.day || v.day < today() || !amount) return false;      // a payment in the past is no forecast
      const signed = (v.incoming ? 1 : -1) * Math.abs(amount);
      go({ extra: [...extras.map((e) => e.join(':')), `${v.day}:${signed}`].join(',') });
    } }] });
  }

  return { title: '', body: h('div', { class: 'page narrow stack l' }, planCapsule('forecast'), toolbar, chartCard, strip, warning, detail) };
}
