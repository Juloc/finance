/* Vermögen (PAGES.md "Vermögen", ARCHITECTURE 15): the net worth as one figure with what it leaves out said in words, its history (gaps are gaps), what it is made of, the things owned that are
 * no account (Sachwerte), the depots with their positions, trades and returns, and the loans with their plan. One column of white cards; no title; every figure is a derived one beside its facts. */
import { t, tp, fmtDay, fmtNumber, hasKey } from '/base/i18n.js';
import { h, icon, api, prefs, emptyState, toast, errorText, confirmDialog, skeleton } from '/base/base.js';
import { openActions, attempt, failure, progress, withJob, openAfterLoad } from '/feedback.js';
import { chips, numberBox, numberStrip, foldCard, avatar, meter, table } from '/base/parts.js';
import { fmtMoney, totalNote, missingWords, loadAll } from '/lib.js';
import { lineChart } from '/wealth-chart.js';
import { assetDialog, loanDialog, figureDialog, tradeDialog, priceDialog, ratesDialog, KIND_MARKS } from '/wealth-dialogs.js';

const RANGES = [['3m', 3], ['6m', 6], ['1y', 12], ['5y', 60], ['all', null]];
const GROUPS = { accounts: ['wallet', 4], depots: ['chart', 6], assets: ['safe', 8], debts: ['debt', 5] };
const WINDOWS = ['1m', '3m', 'ytd', '1y', 'all'];

const dayAgo = (months) => { const d = new Date(); d.setMonth(d.getMonth() - months); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
const reasonText = (code) => (code && hasKey('err.' + code) ? t('err.' + code) : '');
const percent = (fraction) => `${fmtNumber(Number(fraction) * 100, 1)} %`;

export async function wealthPage(app) {
  const [wealth, assets, depots, loans, accounts, status] = await Promise.all([api('GET', '/api/wealth'), api('GET', '/api/assets'), api('GET', '/api/depots'), api('GET', '/api/loans'), loadAll('/api/accounts'), api('GET', '/api/rates/status')]);
  const currency = wealth.currency;
  const nothing = !wealth.parts.length && !assets.items.length && !loans.items.length && !depots.items.length;
  const openAsset = (a) => assetDialog({ asset: a, loans: loans.items, onDone: app.refresh });
  const newValue = () => assetDialog({ loans: loans.items, onDone: app.refresh });
  const newLoan = () => loanDialog({ accounts, onDone: app.refresh });
  let openDepot = null;
  const bar = () => app.bar([
    ...(openDepot ? [{ label: t('trade.new'), icon: 'plus', kind: 'primary', run: () => { tradeDialog({ depot: openDepot, securities: openDepot.securities || [], onDone: app.refresh }); return false; } }] : []),
    { label: t('wealth.addValue'), icon: 'plus', kind: openDepot ? 'ghost' : 'primary', run: () => { newValue(); return false; } },
    { label: t('wealth.addLoan'), icon: 'plus', kind: 'ghost', run: () => { newLoan(); return false; } },
  ]);
  bar();
  if (nothing) return { title: '', body: h('div', { class: 'page narrow stack l' }, emptyState({ icon: 'chart', title: t('wealth.empty.title'), text: t('wealth.empty.text'), action: { label: t('nav.accounts'), icon: 'wallet', run: () => { location.hash = '#/accounts'; } } })) };

  // ---- the headline and the history
  let range = prefs.get('wealth.range', '1y');
  const chart = lineChart({ label: t('wealth.history') });
  const change = h('span', { class: 'wealth-change' });
  const slot = h('div', { class: 'chart-slot' });
  const loadHistory = async () => {
    const months = RANGES.find(([k]) => k === range)[1];
    const from = months === null ? '2000-01-01' : dayAgo(months);
    slot.classList.add('loading');
    let history;
    try { history = await api('GET', `/api/wealth/history?from=${from}&currency=${currency}`); }
    catch (e) { gap.replaceChildren(failure(e, loadHistory)); return; }
    finally { slot.classList.remove('loading'); }
    chart.update(history.points, history.starts, currency);
    const figures = history.points.filter((p) => p.total !== undefined);
    // a change is shown only when both ends are figures and the whole of today's figure is complete: never computed from an incomplete total
    const first = figures[0], last = history.points[history.points.length - 1];
    if (first && last && last.total !== undefined && wealth.total.complete && first.day !== last.day) {
      const diff = Number(last.total) - Number(first.total);
      change.replaceChildren(icon(diff >= 0 ? 'up' : 'down'), t('wealth.change', { amount: fmtMoney(Math.abs(diff), currency), range: t('wealth.range.' + range) }));
    } else change.replaceChildren();
    // what is left out of every day: days without a rate or a price, and accounts that have booked rows but no balance figure to walk from
    gap.textContent = [history.gaps.days ? tp('wealth.gaps', history.gaps.days, { what: missingWords(history.gaps.missing) }) : null,
      ...(history.gaps.noBalance || []).map((name) => t('wealth.noBalance', { name }))].filter(Boolean).join(' · ');
  };
  const gap = h('p', { class: 'wealth-sub' });
  const note = totalNote(wealth.total);
  const headline = h('section', { class: 'panel wealth-head' },
    h('b', { class: 'wealth-figure', text: fmtMoney(wealth.total.amount, currency) }), change,
    h('div', { class: 'wealth-note' }, note ? h('span', { text: note }) : null, wealth.total.fixings.length || note ? h('button', { class: 'btn ghost mini', type: 'button', onclick: () => ratesDialog({ total: wealth.total, status }) }, t('wealth.rates')) : null),
    wealth.holdings.length > 1 || (wealth.holdings.length === 1 && wealth.holdings[0].currency !== currency)
      ? h('details', null, h('summary', { text: t('wealth.holdings') }), h('ul', { class: 'list' }, wealth.holdings.map((x) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: fmtMoney(x.amount, x.currency) }))))))) : null);
  const historyCard = h('section', { class: 'panel pad stack s' }, h('b', { text: t('wealth.history') }),
    // chips, not tabs: in the narrow half of the two columns the tabs were a row to swipe with its last ones cut; chips wrap
    chips({ label: t('wealth.rangeLabel'), value: range, items: RANGES.map(([k]) => ({ value: k, label: t('wealth.range.' + k) })), onchange: (v) => { range = v; prefs.set('wealth.range', v).catch(() => {}); loadHistory(); } }),
    slot, gap);
  slot.append(chart.el);
  loadHistory();

  // ---- what it is made of
  const positive = wealth.parts.filter((p) => Number(p.total.amount) > 0).reduce((s, p) => s + Number(p.total.amount), 0) || 1;
  const composition = wealth.parts.length ? h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('wealth.composition') }),
    h('section', { class: 'panel' }, h('ul', { class: 'list pad-x pad-b pad-t' }, wealth.parts.map((p) => {
      const [symbol, cat] = GROUPS[p.group];
      return h('li', null, h('div', { class: 'row wealth-part' }, avatar({ name: t('wealth.group.' + p.group), icon: symbol, cat }),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('wealth.group.' + p.group) }), h('span', { class: 'row-sub', text: [tp('wealth.count', p.count), totalNote(p.total)].filter(Boolean).join(' · ') }),
          meter({ value: Math.abs(Number(p.total.amount)), max: Math.max(positive, Math.abs(Number(p.total.amount))), label: t('wealth.group.' + p.group), bare: true, cat }).el),
        h('span', { class: 'row-end money', text: fmtMoney(p.total.amount, currency) })));
    })))) : null;

  // ---- Sachwerte
  const kinds = [...Map.groupBy(assets.items, (a) => a.kind)];
  const assetCard = h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('wealth.assets') }),
    assets.items.length ? table({
      label: t('wealth.assets'), shape: 'round',
      columns: [{ key: 'name', label: t('asset.name'), render: (a) => h('span', { class: 'row-main' }, avatar({ name: a.name, icon: KIND_MARKS[a.kind][0], cat: KIND_MARKS[a.kind][1], size: 's' }), ' ', a.name, h('span', { class: 'row-sub', text: a.value ? t('asset.valuedAt', { day: fmtDay(a.value.valuedOn) }) + (a.value.stale ? ' · ' + t('asset.stale') : '') : t('asset.noValueShort') })) },
        { key: 'value', label: t('asset.value'), align: 'end', render: (a) => (a.value ? fmtMoney(a.value.counted, a.currency) : '–') }],
      groups: kinds.map(([kind, list]) => ({ id: kind, title: t('asset.kind.' + kind), count: list.length, rows: list })),
      onRowClick: (a) => openAfterLoad({ title: a.name, load: () => api('GET', '/api/assets/' + a.id), open: openAsset }),
    }).el : h('p', { class: 'wealth-sub', text: t('wealth.assetsEmpty') }));

  // ---- Depots
  const depotCards = depots.items.map((d) => {
    const card = foldCard({
      title: d.name, sub: [d.institution, d.fromBalance ? t('depot.byHand') : tp('depot.positions', d.positions), totalNote(d.total), d.lastReport ? t('depot.report', { day: fmtDay(d.lastReport) }) : null].filter(Boolean).join(' · '),
      lead: avatar({ name: d.name, icon: 'chart', cat: 6, size: 's' }), actions: [h('b', { class: 'money', text: fmtMoney(d.value.amount, currency) })],
      body: () => depotBody(d, app, () => card), onToggle: (open) => { openDepot = open ? d : openDepot === d ? null : openDepot; bar(); },
    });
    return card.el;
  });
  const depotsSection = depotCards.length ? h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('wealth.depots') }), ...depotCards) : null;

  // ---- Kredite
  const loanCards = loans.items.map((l) => foldCard({
    title: l.name, sub: l.debt ? t('loan.source.' + l.debt.source, { day: l.debt.asOf ? fmtDay(l.debt.asOf) : '' }) : t('loan.noDebt'), lead: avatar({ name: l.name, icon: 'house-loan', cat: 5, size: 's' }),
    actions: l.debt ? [h('b', { class: 'money', text: fmtMoney(l.debt.amount, l.currency) })] : [],
    body: () => loanBody(l, accounts, app),
  }).el);
  const loansSection = loanCards.length ? h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('wealth.loans') }), ...loanCards) : null;

  return { title: '', body: h('div', { class: 'page narrow stack l' }, headline, h('div', { class: 'wealth-grid two' }, historyCard, composition), assetCard, depotsSection, loansSection) };
}

// ---- a depot's body, made when the card is first opened

function depotBody(d, app, cardOf) {
  const box = h('div', { class: 'fold-pad' });
  const fillBody = async () => {
    box.replaceChildren(skeleton(4));
    const [detail, securitiesAll, proposals, trades] = await Promise.all([api('GET', `/api/depots/${d.accountId}`), api('GET', '/api/securities'), api('GET', `/api/depots/${d.accountId}/proposals`), api('GET', `/api/depots/${d.accountId}/trades?limit=25`)]);
    const securities = securitiesAll.items;
    const byId = new Map(securities.map((s) => [s.id, s]));
    d.securities = securities;
    // the performance: a window and two figures, or "nicht verfügbar" with the reason as a line (never a percentage from half the data)
    const perf = h('div', { class: 'stack s' });
    const loadPerf = async (window) => {
      perf.replaceChildren(skeleton(1));
      try { await showPerf(window); } catch (e) { perf.replaceChildren(failure(e, () => loadPerf(window))); }
    };
    const showPerf = async (window) => {
      const to = new Date().toISOString().slice(0, 10);
      const from = window === 'all' ? '2000-01-01' : window === 'ytd' ? `${to.slice(0, 4)}-01-01` : dayAgo(window === '1m' ? 1 : window === '3m' ? 3 : 12);
      const r = await api('GET', `/api/depots/${d.accountId}/performance?from=${from}&to=${to}`);
      const shown = (v) => (v === undefined ? t('depot.unavailable') : percent(v));
      perf.replaceChildren(...[numberStrip([numberBox({ icon: 'chart', value: shown(r.twr), label: t('depot.twr') }), numberBox({ icon: 'coins', value: shown(r.mwr), label: t('depot.mwr') })], t('depot.performance')),
        r.reason && r.twr === undefined && r.mwr === undefined ? h('p', { class: 'wealth-sub', text: reasonText(r.reason) }) : null].filter(Boolean));
    };
    const windows = chips({ label: t('depot.window'), items: WINDOWS.map((w) => ({ value: w, label: t('depot.window.' + w) })), value: '1y', onchange: loadPerf });
    loadPerf('1y');
    const positions = detail.positions.length ? table({
      label: t('depot.positions.label'),
      columns: [
        { key: 'name', label: t('trade.security'), render: (p) => h('span', { class: 'row-main' }, avatar({ name: p.name, size: 's' }), ' ', p.name, p.unexplained !== '0' ? h('span', { class: 'row-sub', text: t('depot.unexplained', { n: p.unexplained }) }) : null, p.overexplained ? h('span', { class: 'row-sub', text: t('depot.overexplained') }) : null) },
        { key: 'quantity', label: t('trade.quantity'), align: 'end', render: (p) => (p.quantity === undefined ? '–' : fmtNumber(p.quantity, 0 + (String(p.quantity).includes('.') ? Math.min(6, String(p.quantity).split('.')[1].length) : 0))) },
        { key: 'price', label: t('trade.price'), align: 'end', render: (p) => (p.price ? h('span', null, fmtMoney(p.price.price, p.price.currency), p.price.stale ? h('span', { class: 'row-sub', text: ' ' + t('depot.stale') }) : null) : h('span', { class: 'muted', text: t('depot.noPrice') })) },
        { key: 'value', label: t('asset.value'), align: 'end', render: (p) => (p.value ? fmtMoney(p.value, p.valueCurrency) : p.priceError && hasKey('err.' + p.priceError) ? t('err.' + p.priceError) : '–') },
        { key: 'gain', label: t('depot.gain'), align: 'end', from: 'm', render: (p) => (p.gain ? fmtMoney(p.gain, p.valueCurrency, { sign: true }) : '') },
      ],
      rows: detail.positions.map((p) => ({ id: p.securityId, ...p })),
      actions: (p) => [
        ...(!p.price ? [{ label: t('depot.enterPrice'), icon: 'edit', run: () => priceDialog({ security: byId.get(p.securityId), currency: d.currency, onDone: app.refresh }) }] : []),
        ...(p.unexplained !== '0' ? [{ label: t('depot.explain'), icon: 'plus', run: () => tradeDialog({ depot: d, securities, preset: { type: 'buy', security: byId.get(p.securityId), quantity: p.unexplained }, onDone: app.refresh }) }] : []),
      ],
    }).el : h('p', { class: 'wealth-sub', text: t('depot.noPositions') });
    const proposalCard = proposals.items.length ? foldCard({ title: t('depot.proposals'), sub: tp('depot.proposalCount', proposals.items.length), body: () => proposalList(d, proposals.items, app) }).el : null;
    const tradeRows = trades.items.map((x) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: `${t('trade.type.' + x.type)}${x.securityId && byId.get(x.securityId) ? ' · ' + byId.get(x.securityId).name : ''}` }),
      h('span', { class: 'row-sub', text: [fmtDay(x.day), x.quantity ? t('depot.pieces', { n: x.quantity }) : null, x.price ? t('depot.at', { price: fmtMoney(x.price, x.currency) }) : null, x.source === 'booking' ? t('depot.fromBooking') : null].filter(Boolean).join(' · ') })),
      h('span', { class: 'row-end' }, x.amount || (x.price && x.quantity) ? h('span', { class: 'money', text: fmtMoney(x.amount || Math.round(Number(x.price) * Number(x.quantity) * 100) / 100, x.currency) }) : null,
        h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-haspopup': 'menu', 'aria-label': t('wealth.more'), onclick: (e) => openActions(e.currentTarget, [
          { label: t('common.edit'), icon: 'edit', run: () => tradeDialog({ depot: d, trade: x, securities, onDone: app.refresh }) },
          { label: t('common.delete'), icon: 'trash', run: async () => { if (!await confirmDialog({ title: t('trade.deleteTitle'), text: t('trade.deleteText'), confirmLabel: t('common.delete'), danger: true })) return; await api('DELETE', `/api/depots/${d.accountId}/trades/${x.id}`); toast(t('trade.deleted'), { kind: 'ok' }); app.refresh(); } },
        ]) }, icon('more'))))));
    box.replaceChildren(...[windows, perf, h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('depot.positions.title') }), positions), proposalCard,
      h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('depot.trades') }), tradeRows.length ? h('ul', { class: 'list' }, tradeRows) : h('p', { class: 'wealth-sub', text: t('depot.noTrades') }),
        h('div', { class: 'stack s' }, h('div', null, h('button', { class: 'btn ghost', type: 'button', onclick: (e) => attempt(e.currentTarget, async () => {
          // "Kurse aktualisieren": the bar says which security it is on (k of n); its room is held from the start
          pslot.classList.add('on');
          try { await withJob((job) => api('POST', '/api/depots/prices/refresh?job=' + job), pbar); } finally { pslot.classList.remove('on'); }
          app.refresh();
        }, t('depot.refreshed')) }, icon('refresh'), t('depot.refresh'))), pslot))].filter(Boolean));
  };
  const pbar = progress({ label: t('depot.refresh') });
  const pslot = h('div', { class: 'job-slot' }, pbar.el);
  fillBody().catch((e) => box.replaceChildren(failure(e, fillBody)));
  return box;
}

function proposalList(d, items, app) {
  const act = (button, fn, done) => attempt(button, async () => { await fn(); app.refresh(); }, done);
  const tile = (p) => h('li', null, h('div', { class: 'row proposal-row' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: p.securityName }),
    h('span', { class: 'row-sub', text: [fmtDay(p.day), fmtMoney(p.gross, p.currency), p.quantity ? t('depot.pieces', { n: p.quantity }) : t('depot.quantityNeeded')].join(' · ') }), h('span', { class: 'row-sub', text: p.text })),
    h('span', { class: 'row-end' },
      h('button', { class: 'btn mini', type: 'button', onclick: (e) => (p.quantity ? act(e.currentTarget, () => api('POST', `/api/depots/${d.accountId}/proposals/accept`, { items: [{ bookingId: p.bookingId }] }), t('depot.accepted'))
        : tradeDialog({ depot: d, securities: d.securities || [], preset: { type: 'buy', day: p.day, amount: p.gross, security: (d.securities || []).find((x) => x.id === p.securityId) }, onDone: app.refresh })) }, t('depot.accept')),
      h('button', { class: 'btn ghost mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('POST', `/api/depots/${d.accountId}/proposals/dismiss`, { bookingIds: [p.bookingId] }), t('depot.dismissed')) }, t('depot.dismiss')))));
  const confident = items.filter((p) => p.confident);
  return h('div', { class: 'stack s pad-x pad-b' }, h('ul', { class: 'list' }, items.map(tile)),
    confident.length ? h('div', null, h('button', { class: 'btn secondary', type: 'button', onclick: (e) => act(e.currentTarget, () => api('POST', `/api/depots/${d.accountId}/proposals/accept`, { items: confident.map((p) => ({ bookingId: p.bookingId })) }), t('depot.accepted')) }, t('depot.acceptConfident'))) : null);
}

// ---- a loan's body

function loanBody(l, accounts, app) {
  const box = h('div', { class: 'fold-pad' });
  const cycle = l.cycle ? t('loan.cycle.' + l.cycle) : '';
  const boxes = [
    l.payment ? numberBox({ icon: 'coins', value: fmtMoney(l.payment, l.currency), label: t('loan.paymentOf', { cycle }) }) : null,
    l.rate ? numberBox({ icon: 'chart', value: `${fmtNumber(l.rate, 2)} %`, label: t('loan.rate') }) : null,
    l.debt ? numberBox({ icon: 'debt', value: fmtMoney(l.debt.amount, l.currency), label: t('loan.remaining') }) : null,
    l.payoffOn ? numberBox({ icon: 'clock', value: fmtDay(l.payoffOn, { month: 'short', year: 'numeric' }), label: t('loan.end') }) : null,
  ].filter(Boolean);
  const schedule = h('div', { class: 'stack s' });
  const actions = h('div', { class: 'row-actions' },
    h('button', { class: 'btn secondary', type: 'button', onclick: () => figureDialog({ loan: l, onDone: app.refresh }) }, icon('edit'), t('loan.newFigure')),
    l.payment && !l.contractId ? h('button', { class: 'btn ghost', type: 'button', onclick: (e) => attempt(e.currentTarget, async () => { await api('POST', `/api/loans/${l.id}/contract`); app.refresh(); }, t('loan.contractMade')) }, t('loan.makeContract')) : null,
    l.contractId ? h('a', { class: 'btn ghost', href: '#/contracts/' + l.contractId }, t('loan.openContract')) : null,
    h('button', { class: 'btn ghost', type: 'button', onclick: () => loanDialog({ loan: l, accounts, onDone: app.refresh }) }, icon('sliders'), t('common.edit')));
  box.append(boxes.length ? numberStrip(boxes, t('loan.numbers')) : null, l.interestLeft ? h('p', { class: 'wealth-sub', text: t('loan.interestLeft', { amount: fmtMoney(l.interestLeft, l.currency) }) }) : null, schedule, actions);
  if (l.payment) {
    schedule.append(foldCard({ title: t('loan.schedule'), body: () => {
      const inner = h('div', { class: 'stack s pad-x pad-b' }, skeleton(4));
      const loadPlan = () => api('GET', `/api/loans/${l.id}/schedule`).then((s) => {
        // the remaining debt along the plan (PAGES.md "Kredite"), the interest and principal of each year under it
        const chart = lineChart({ label: t('loan.chart'), height: 150 });
        chart.update(s.rows.map((r) => ({ day: r.day, total: r.remaining, measured: true })), [], l.currency);
        inner.replaceChildren(h('b', { text: t('loan.chart') }), chart.el, h('ul', { class: 'list' }, s.years.map((y) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: String(y.year) }),
          h('span', { class: 'row-sub', text: t('loan.yearLine', { interest: fmtMoney(y.interest, l.currency), principal: fmtMoney(y.principal, l.currency) }) })))))));
      }).catch((e) => inner.replaceChildren(failure(e, () => { inner.replaceChildren(skeleton(4)); return loadPlan(); })));
      loadPlan();
      return inner;
    } }).el);
  }
  return box;
}
