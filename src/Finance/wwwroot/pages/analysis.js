/* Analyse › Auswertung (PAGES.md, ARCHITECTURE 16.1): what came in and went out in a period, by month, by category and by merchant. No title (the capsule is the head), no floating bar (the page only
 * reads). The period, the accounts and the collection are in the address (#/analysis/period=month&at=2026-11-15&acc=…&col=…), so a drilldown, a back and a link keep them. Every figure opens
 * Buchungen with exactly the filter that makes it. No figure is coloured good or bad: a change is an arrow and a number. */
import { t, tp, locale, fmtDay, fmtNumber } from '/base/i18n.js';
import { h, icon, api, openDialog, field, formValues, emptyState } from '/base/base.js';
import { chips, numberBox, numberStrip, meter, avatar } from '/base/parts.js';
import { fmtMoney, totalNote, missingWords, loadAll } from '/lib.js';
import { loadCategories, loadMerchants, categoryMark, merchantMark } from '/assign.js';
import { analysisCapsule } from '/plan.js';

const PERIODS = ['month', 'quarter', 'year', 'last12', 'pay_cycle', 'custom'];
const keep = ['period', 'at', 'from', 'to', 'acc', 'col'];

const link = (state, patch) => {
  const next = { ...state, ...patch }, q = new URLSearchParams();
  for (const k of keep) if (next[k]) q.set(k, next[k]);
  return '#/analysis/' + q;
};

/** "Dezember 2026", "4. Quartal 2026", "2026", else the days; a period that has not ended says so. */
function periodWords(p) {
  const from = new Date(p.from + 'T00:00:00');
  if (p.kind === 'month') return from.toLocaleDateString(locale(), { month: 'long', year: 'numeric' }) + (p.partial ? ' ' + t('analysis.untilToday') : '');
  if (p.kind === 'quarter') return t('budget.quarter', { q: Math.floor(from.getMonth() / 3) + 1, year: from.getFullYear() }) + (p.partial ? ' ' + t('analysis.untilToday') : '');
  if (p.kind === 'year') return String(from.getFullYear()) + (p.partial ? ' ' + t('analysis.untilToday') : '');
  return `${fmtDay(p.from)} – ${fmtDay(p.through)}` + (p.partial ? ' ' + t('analysis.untilToday') : '');
}

export async function analysisPage(app, params) {
  app.bar([]);
  const q = new URLSearchParams(params.q || '');
  const state = Object.fromEntries(keep.map((k) => [k, q.get(k) || '']));
  if (!state.period) state.period = 'month';
  const query = new URLSearchParams({ period: state.period });
  if (state.at) query.set('at', state.at);
  if (state.from) query.set('from', state.from);
  if (state.to) query.set('to', state.to);
  if (state.acc) query.set('accounts', state.acc);
  if (state.col) query.set('collection', state.col);
  const [a, accounts, cats, merchants, income, collections] = await Promise.all([api('GET', '/api/analysis?' + query), loadAll('/api/accounts'), loadCategories(), loadMerchants(), api('GET', '/api/contracts?state=income'), api('GET', '/api/collections')]);
  const currency = a.currency, go = (patch) => { location.hash = link(state, patch); };
  const drill = (extra) => {
    const d = new URLSearchParams({ from: a.period.from, to: a.period.through, ...extra });
    if (state.acc) d.set('accountIds', state.acc);
    if (state.col) d.set('collectionId', state.col);
    return '#/bookings/f/' + d;
  };

  // ---- the period: chips, the arrows with the period in words, and the filter
  const items = PERIODS.filter((p) => p !== 'pay_cycle' || income.items.length).map((p) => ({ value: p, label: t('analysis.period.' + p) }));
  const periodChips = chips({ label: t('analysis.periodLabel'), items, value: state.period, onchange: (v) => { if (v === 'custom') customDialog(); else go({ period: v, at: '', from: '', to: '' }); } });
  const day = (iso, delta) => { const d = new Date(iso + 'T00:00:00'); d.setDate(d.getDate() + delta); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
  const steps = ['month', 'quarter', 'year', 'pay_cycle'].includes(state.period);
  const arrow = (name, label, at, disabled) => h('button', { class: 'btn ghost icon-btn', type: 'button', 'aria-label': label, disabled, onclick: () => go({ at }) }, icon(name));
  const stepper = h('div', { class: 'an-stepper' }, steps ? arrow('left', t('analysis.previous'), day(a.period.from, -1)) : null, h('b', { class: 'an-period', text: periodWords(a.period) }),
    steps ? arrow('right', t('analysis.next'), day(a.period.to, 1), a.period.partial) : null);
  const filterOn = [state.acc ? tp('analysis.accounts', state.acc.split(',').length) : null, state.col ? (collections.items.find((c) => c.id === state.col) || { name: '?' }).name : null].filter(Boolean);
  const filterButton = h('button', { class: 'chip' + (filterOn.length ? ' on' : ''), type: 'button', onclick: filterDialog }, icon('filter'), t('filter.title'), ...filterOn.map((x) => h('span', { class: 'an-filter-on', text: ' · ' + x })));
  function customDialog() {
    const form = h('form', { class: 'form' }, field({ label: t('filter.from'), name: 'from', type: 'date', value: state.from || a.period.from, required: true }), field({ label: t('filter.to'), name: 'to', type: 'date', value: state.to || a.period.through, required: true }));
    openDialog({ title: t('analysis.period.custom'), body: form, size: 's', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('filter.apply'), kind: 'primary', run: () => { const v = formValues(form); if (!v.from || !v.to || v.to < v.from) return false; go({ period: 'custom', from: v.from, to: v.to, at: '' }); } }] });
  }
  function filterDialog() {
    const picker = chips({ label: t('booking.account'), items: accounts.filter((x) => x.isActive).map((x) => ({ value: x.id, label: x.name })), value: state.acc ? state.acc.split(',') : [], multiple: true });
    const form = h('form', { class: 'form' }, h('div', { class: 'field' }, h('span', { class: 'label', text: t('analysis.accountsFilter') }), picker),
      collections.items.length ? field({ label: t('filter.collection'), name: 'col', type: 'select', value: state.col, options: [['', t('filter.anyCollection')], ...collections.items.map((c) => [c.id, c.name])], search: collections.items.length > 10 }) : null);
    openDialog({ title: t('filter.title'), body: form, size: 's', actions: [
      { label: t('filter.reset'), kind: 'ghost', side: 'start', run: () => go({ acc: '', col: '' }) }, { label: t('common.cancel'), kind: 'ghost' },
      { label: t('filter.apply'), kind: 'primary', run: () => { const v = formValues(form); go({ acc: picker.get().join(','), col: v.col || '' }); } }] });
  }
  const bar = h('div', { class: 'an-bar' }, periodChips, h('div', { class: 'an-bar-row' }, stepper, filterButton));

  // ---- the numbers
  const f = a.figures, c = a.change;
  const diff = (v, money) => (v === undefined || v === null ? undefined : { text: money ? fmtMoney(Math.abs(Number(v)), currency) : `${fmtNumber(Math.abs(Number(v)) * 100, 1)} %`, dir: Number(v) > 0 ? 'up' : Number(v) < 0 ? 'down' : 'flat' });
  const strip = numberStrip([
    numberBox({ icon: 'down', value: fmtMoney(f.income.amount, currency), label: t('analysis.income'), change: diff(c && c.income, true) }),
    numberBox({ icon: 'up', value: fmtMoney(f.spending.amount, currency), label: t('analysis.spending'), change: diff(c && c.spending, true) }),
    numberBox({ icon: 'piggy', value: fmtMoney(f.setAside.amount, currency), label: t('analysis.setAside'), change: diff(c && c.setAside, true) }),
    numberBox({ icon: 'chart', value: f.savingsRate === undefined || f.savingsRate === null ? '–' : `${fmtNumber(Number(f.savingsRate) * 100, 0)} %`, label: t('analysis.rate'), change: diff(c && c.savingsRate, false) }),
  ], t('analysis.numbers'));
  const notes = [
    a.incomplete.missing.length ? h('p', { class: 'wealth-sub' }, t('analysis.incomplete', { what: missingWords(a.incomplete.missing) }), ' ', h('a', { href: '#/wealth', text: t('wealth.rates') })) : null,
    a.pendingNotCounted ? h('p', { class: 'wealth-sub', text: tp('analysis.pending', a.pendingNotCounted) }) : null,
    a.previousPeriod && a.period.partial ? h('p', { class: 'wealth-sub', text: t('analysis.sameDays', { from: fmtDay(a.previousPeriod.from), to: fmtDay(a.previousPeriod.through) }) }) : null,
  ].filter(Boolean);

  const empty = !a.byMonth.length && !a.categories.length;
  if (empty) return { title: '', body: h('div', { class: 'page narrow stack l' }, analysisCapsule('analysis'), bar, emptyState({ icon: 'chart', title: t('analysis.empty.title'), text: t('analysis.empty.text') })) };

  // ---- the months (or days) of the period: until the base has a bar chart, a row of two meters each; a tap opens Buchungen with that bucket
  const top = Math.max(1, ...a.byMonth.map((b) => Math.max(Number(b.income.amount), Number(b.spending.amount))));
  // a bucket can reach beyond the period (the month of a period that starts on the 16th): its label and its links are cut to the days the figures count
  const span = (b) => {
    const first = new Date(b.bucket + 'T00:00:00'), last = a.bucketUnit === 'month' ? new Date(first.getFullYear(), first.getMonth() + 1, 0) : first;
    return [first < new Date(a.period.from + 'T00:00:00') ? new Date(a.period.from + 'T00:00:00') : first, last > new Date(a.period.through + 'T00:00:00') ? new Date(a.period.through + 'T00:00:00') : last, first, last];
  };
  const bucketLabel = (b) => {
    if (a.bucketUnit !== 'month') return fmtDay(b.bucket);
    const [from, through, first, last] = span(b);
    return from.getTime() === first.getTime() && through.getTime() === last.getTime() ? first.toLocaleDateString(locale(), { month: 'long', year: 'numeric' })
      : new Intl.DateTimeFormat(locale(), { day: 'numeric', month: 'short', year: 'numeric' }).formatRange(from, through);
  };
  const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
  // two lists, so each sums to a figure that is shown: the income, and the spending without what is set aside
  const bucketLink = (b, extra) => {
    const [from, through] = span(b);
    const d = new URLSearchParams({ from: iso(from), to: iso(through), ...extra });
    if (state.acc) d.set('accountIds', state.acc);
    if (state.col) d.set('collectionId', state.col);
    return '#/bookings/f/' + d;
  };
  const months = h('section', { class: 'panel pad stack s' }, h('b', { text: t('analysis.byMonth') }), h('ul', { class: 'list' }, a.byMonth.map((b) => h('li', null, h('div', { class: 'row an-bucket' },
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: bucketLabel(b) }),
      meter({ value: Number(b.income.amount), max: top, bare: true, label: t('analysis.income'), cat: 1 }).el, meter({ value: Number(b.spending.amount), max: top, bare: true, label: t('analysis.spending') }).el,
      h('span', { class: 'row-sub' }, h('a', { href: bucketLink(b, { direction: 'in' }), text: `${t('analysis.income')} ${fmtMoney(b.income.amount, currency)}` }), ' · ',
        h('a', { href: bucketLink(b, { direction: 'out', notSavings: '1' }), text: `${t('analysis.spending')} ${fmtMoney(b.spending.amount, currency)}` }))))))));

  // ---- the categories as a tree
  const catRow = (n, depth) => {
    const total = Number(n.total.amount);
    const spent = Number(f.spending.amount);
    const mark = n.id ? categoryMark(cats, n.id, depth ? 's' : 'row') : avatar({ name: '?', icon: 'tag', size: depth ? 's' : 'row' });
    const extra = n.id ? { direction: 'out', categoryIds: n.id } : { direction: 'out', uncategorised: '1' };
    const kids = n.children.map((k) => catRow(k, depth + 1));
    return [h('li', { class: depth ? 'an-child' : null }, h('a', { class: 'row link', href: drill(extra) }, h('span', { class: 'row-lead' }, mark),
      h('span', { class: 'row-main' }, h('span', { class: depth ? 'row-title' : 'row-title an-root', text: n.id ? cats.name(n.id) : t('analysis.noCategory') }), meter({ value: total, max: spent > 0 ? spent : 1, bare: true, label: n.id ? cats.name(n.id) : t('analysis.noCategory'), cat: n.id ? cats.color(n.id) : undefined }).el,
        h('span', { class: 'row-sub', text: [n.share === undefined || n.share === null ? null : `${fmtNumber(Number(n.share) * 100, 0)} %`, tp('analysis.bookings', n.n), totalNote(n.total)].filter(Boolean).join(' · ') })),
      h('span', { class: 'row-end' }, h('span', { class: 'money', text: fmtMoney(n.total.amount, currency) })))), ...kids.flat()];
  };
  const categories = a.categories.length ? h('section', { class: 'panel pad stack s' }, h('b', { text: t('analysis.byCategory') }), h('ul', { class: 'list' }, a.categories.flatMap((n) => catRow(n, 0)))) : null;

  // ---- the merchants: the ten with the most spending, then "Weitere" and "Ohne Händler"
  const merchantRow = (m) => {
    const known = m.id ? merchants.get(m.id) : null;
    const name = m.id ? (known ? known.name : '?') : m.other ? t('analysis.otherMerchants') : t('analysis.noMerchant');
    const mark = known ? merchantMark(known, cats, null, 'row') : avatar({ name: m.other ? '…' : '–', icon: m.other ? 'more' : undefined });
    const inner = [h('span', { class: 'row-lead' }, mark), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: name }), h('span', { class: 'row-sub', text: [tp('analysis.bookings', m.n), totalNote(m.total)].filter(Boolean).join(' · ') })),
      h('span', { class: 'row-end' }, h('span', { class: 'money', text: fmtMoney(m.total.amount, currency) }))];
    return h('li', null, m.id ? h('a', { class: 'row link', href: drill({ direction: 'out', merchantId: m.id, notSavings: '1' }) }, inner) : h('div', { class: 'row' }, inner));
  };
  const merchantsCard = a.merchants.length ? h('section', { class: 'panel pad stack s' }, h('b', { text: t('analysis.byMerchant') }), h('ul', { class: 'list' }, a.merchants.map(merchantRow))) : null;

  return { title: '', body: h('div', { class: 'page narrow stack l' }, analysisCapsule('analysis'), bar, strip, ...notes, months, categories, merchantsCard) };
}
