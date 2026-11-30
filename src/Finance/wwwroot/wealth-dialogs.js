/* The dialogs of Vermögen (PAGES.md): a value (asset), a loan with its figures, a trade of a depot, a price, and the rates the figure used. Base parts only. */
import { t, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, switchField, formValues, toast } from '/base/base.js';
import { spark } from '/base/parts.js';
import { fmtMoney, readAmount, today, send } from '/lib.js';
import { attempt } from '/feedback.js';

const KINDS = ['real_estate', 'vehicle', 'precious_metal', 'collectible', 'receivable', 'business_interest', 'insurance_pension', 'other'];
export const KIND_MARKS = { real_estate: ['home', 4], vehicle: ['car', 0], precious_metal: ['coins', 1], collectible: ['star', 3], receivable: ['receipt', 5], business_interest: ['briefcase', 6], insurance_pension: ['shield', 2], other: ['safe', 8] };
// what only a kind has (ARCHITECTURE 15.4): the same fixed list as the server's AssetFacts
const FACTS = {
  real_estate: [['areaM2', 'number'], ['builtYear', 'number'], ['usage', 'text']], vehicle: [['make', 'text'], ['year', 'number'], ['plate', 'text']], precious_metal: [['metal', 'text'], ['weightGrams', 'number']],
  collectible: [['item', 'text'], ['year', 'number']], receivable: [['debtor', 'text'], ['dueOn', 'date']], business_interest: [['company', 'text']], insurance_pension: [['provider', 'text'], ['payoutOn', 'date']], other: [],
};
const METHODS = ['manual', 'purchase_price', 'estimate', 'appraisal'];
const finish = (dialog, form) => form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
const optionalNumber = (v) => (v === '' || v === undefined ? undefined : readAmount(v));

/** Make or change an asset. A new one may start with its first value (the day is a field with today as its value, never set silently); a changed one shows its history and takes a new value. */
export function assetDialog({ asset, loans, onDone }) {
  let kind = asset ? asset.kind : 'real_estate';
  const factsBox = h('div', { class: 'stack s' });
  const paintFacts = () => factsBox.replaceChildren(...FACTS[kind].map(([key, type]) => field({ label: t('asset.fact.' + key), name: 'fact.' + key, type: type === 'date' ? 'date' : 'text', inputmode: type === 'number' ? 'decimal' : undefined, value: asset && asset.facts[key] !== undefined ? String(asset.facts[key]) : '', maxlength: 100, autocomplete: 'off' })));
  paintFacts();
  const links = new Map((asset ? asset.debts : []).map((d) => [d.loanId, d.allocationPercent]));
  const form = h('form', { class: 'form' },
    field({ label: t('asset.name'), name: 'name', value: asset ? asset.name : '', maxlength: 100, required: true, autocomplete: 'off' }),
    field({ label: t('asset.kind'), name: 'kind', type: 'select', value: kind, options: KINDS.map((k) => [k, t('asset.kind.' + k)]), search: false, onchange: (v) => { kind = v; paintFacts(); } }),
    asset ? null : field({ label: t('asset.currency'), name: 'currency', value: 'EUR', maxlength: 3, autocomplete: 'off' }),
    field({ label: t('asset.share'), name: 'sharePercent', inputmode: 'decimal', value: asset ? asset.sharePercent : '100', hint: t('asset.shareHint'), autocomplete: 'off' }),
    asset ? null : field({ label: t('asset.firstValue'), name: 'amount', inputmode: 'decimal', autocomplete: 'off', hint: t('asset.firstValueHint') }),
    asset ? null : field({ label: t('asset.valuedOn'), name: 'valuedOn', type: 'date', value: today(), max: today() }),
    factsBox,
    switchField({ label: t('asset.inNetWorth'), name: 'inNetWorth', checked: asset ? asset.inNetWorth : true }),
    field({ label: t('asset.note'), name: 'note', type: 'textarea', rows: 2, maxlength: 2000, value: asset ? asset.note : '' }));
  const body = h('div', { class: 'stack l' }, form);
  if (asset) body.append(valuesPart(asset, onDone), loans.length ? linksPart(asset, loans, links) : null);
  const save = async () => {
    const v = formValues(form);
    const facts = {};
    for (const [key, type] of FACTS[kind]) { const raw = v['fact.' + key]; if (raw) facts[key] = type === 'number' ? readAmount(raw) : raw; }
    const request = { name: v.name, kind, sharePercent: readAmount(v.sharePercent), inNetWorth: v.inNetWorth, note: v.note, facts, currency: asset ? asset.currency : (v.currency || '').toUpperCase() };
    if (!asset && v.amount) { request.amount = readAmount(v.amount); request.valuedOn = v.valuedOn; }
    if (!await send(form, async () => {
      const saved = await api(asset ? 'PUT' : 'POST', '/api/assets' + (asset ? '/' + asset.id : ''), request);
      if (asset && loans.length) await api('PUT', `/api/assets/${asset.id}/debts`, { debts: [...links].map(([loanId, allocationPercent]) => ({ loanId, allocationPercent: Number(allocationPercent) })) });
      return saved;
    })) return false;
    toast(t(asset ? 'asset.saved' : 'asset.added'), { kind: 'ok' });
    onDone();
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('asset.deleteTitle'), text: t('asset.deleteText', { name: asset.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/assets/' + asset.id);
    toast(t('asset.deleted'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: asset ? asset.name : t('asset.new'), body, actions: [...(asset ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  finish(dialog, form);
}

/** The history of an asset's values (a line and a list: the value, the day it is true for, how it was found and when it was recorded) and "Neuer Wert". */
function valuesPart(asset, onDone) {
  const list = asset.valuations || [];
  const form = h('form', { class: 'form' },
    field({ label: t('asset.newValue'), name: 'amount', inputmode: 'decimal', autocomplete: 'off', required: true }),
    field({ label: t('asset.valuedOn'), name: 'valuedOn', type: 'date', value: today(), max: today(), required: true, hint: t('asset.valuedOnHint') }),
    field({ label: t('asset.method'), name: 'method', type: 'select', value: 'manual', options: METHODS.map((m) => [m, t('asset.method.' + m)]), search: false }),
    h('div', null, h('button', { class: 'btn secondary', type: 'submit' }, icon('plus'), t('asset.addValue'))));
  form.addEventListener('submit', async (e) => {
    e.preventDefault();
    const v = formValues(form);
    if (!await send(form, () => api('POST', `/api/assets/${asset.id}/valuations`, { amount: readAmount(v.amount), valuedOn: v.valuedOn, method: v.method }))) return;
    toast(t('asset.valueSaved'), { kind: 'ok' });
    onDone();
  });
  return h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('asset.history') }),
    list.length > 1 ? spark([...list].reverse().map((v) => Number(v.amount)), { label: t('asset.historyLabel'), min: null }).el : null,
    list.length ? h('ul', { class: 'list' }, list.map((v) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' },
      h('span', { class: 'row-title', text: fmtMoney(v.amount, asset.currency) }), h('span', { class: 'row-sub', text: `${fmtDay(v.valuedOn)} · ${t('asset.method.' + v.method)} · ${t('asset.recorded', { day: fmtDay(v.recordedAt) })}` }),
      v.note ? h('span', { class: 'row-sub', text: v.note }) : null),
      h('span', { class: 'row-end' }, h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('common.delete'), onclick: (e) => attempt(e.currentTarget, async () => {
        if (!await confirmDialog({ title: t('asset.valueDeleteTitle'), text: t('asset.valueDeleteText'), confirmLabel: t('common.delete'), danger: true })) return;
        await api('DELETE', `/api/assets/${asset.id}/valuations/${v.id}`);
        toast(t('asset.valueDeleted'), { kind: 'ok' });
        onDone();
      }) }, icon('trash')))))))
      : h('p', { class: 'wealth-sub', text: t('asset.noValue') }), form,
    asset.equity !== null && asset.equity !== undefined ? h('p', { class: 'wealth-sub', text: t('asset.equity', { equity: fmtMoney(asset.equity, asset.currency) }) }) : null);
}

/** "Dieser Kredit ist die Hypothek dieses Objekts": the loans against an asset with the share of each that belongs to it. */
function linksPart(asset, loans, links) {
  return h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('asset.loans') }), h('p', { class: 'wealth-sub', text: t('asset.loansHint') }),
    ...loans.map((l) => {
      const percent = field({ label: t('asset.allocation', { name: l.name }), name: 'alloc-' + l.id, inputmode: 'decimal', value: links.has(l.id) ? String(links.get(l.id)) : '100', autocomplete: 'off' });
      percent.querySelector('input').addEventListener('input', (e) => { if (links.has(l.id)) links.set(l.id, readAmount(e.target.value) || 100); });
      return h('div', { class: 'stack s' }, switchField({ label: l.name, name: 'link-' + l.id, checked: links.has(l.id), onchange: (on) => { if (on) links.set(l.id, readAmount(percent.querySelector('input').value) || 100); else links.delete(l.id); } }), percent);
    }));
}

/** Make or change a loan. A new one needs the remaining debt on a day (or a loan account whose balance is the debt); the plan is all four fields or none. */
export function loanDialog({ loan, accounts, onDone }) {
  const loanAccounts = accounts.filter((a) => a.kind === 'loan');
  const form = h('form', { class: 'form' },
    field({ label: t('loan.name'), name: 'name', value: loan ? loan.name : '', maxlength: 100, required: true, autocomplete: 'off' }),
    field({ label: t('loan.kind'), name: 'kind', type: 'select', value: loan ? loan.kind : 'installment', options: ['installment', 'mortgage', 'private', 'other'].map((k) => [k, t('loan.kind.' + k)]), search: false }),
    loan ? null : field({ label: t('loan.currency'), name: 'currency', value: 'EUR', maxlength: 3, autocomplete: 'off' }),
    loan ? null : field({ label: t('loan.debt'), name: 'amount', inputmode: 'decimal', autocomplete: 'off', hint: t('loan.debtHint') }),
    loan ? null : field({ label: t('loan.debtOn'), name: 'asOf', type: 'date', value: today(), max: today() }),
    loanAccounts.length ? field({ label: t('loan.account'), name: 'accountId', type: 'select', value: loan && loan.accountId ? loan.accountId : '', options: [['', t('loan.noAccount')], ...loanAccounts.map((a) => [a.id, a.name])], search: false, hint: t('loan.accountHint') }) : null,
    h('p', { class: 'wealth-sub', text: t('loan.planHint') }),
    field({ label: t('loan.rate'), name: 'interestRate', inputmode: 'decimal', value: loan && loan.rate ? loan.rate : '', autocomplete: 'off' }),
    field({ label: t('loan.payment'), name: 'payment', inputmode: 'decimal', value: loan && loan.payment ? loan.payment : '', autocomplete: 'off' }),
    field({ label: t('loan.cycle'), name: 'cycle', type: 'select', value: loan && loan.cycle ? loan.cycle : 'monthly', options: ['weekly', 'monthly', 'quarterly', 'yearly'].map((c) => [c, t('loan.cycle.' + c)]), search: false }),
    field({ label: t('loan.firstPayment'), name: 'firstPaymentOn', type: 'date', value: loan && loan.firstPaymentOn ? loan.firstPaymentOn : '' }),
    field({ label: t('loan.endsOn'), name: 'endsOn', type: 'date', value: loan && loan.endsOn ? loan.endsOn : '', hint: t('loan.endsHint') }),
    switchField({ label: t('loan.inNetWorth'), name: 'inNetWorth', checked: loan ? loan.inNetWorth : true }),
    field({ label: t('loan.note'), name: 'note', type: 'textarea', rows: 2, maxlength: 2000, value: loan ? loan.note : '' }));
  const save = async () => {
    const v = formValues(form);
    const planned = v.interestRate !== '' || v.payment !== '' || v.firstPaymentOn !== '';
    const request = { name: v.name, kind: v.kind, currency: loan ? loan.currency : (v.currency || '').toUpperCase(), accountId: v.accountId || null, contractId: loan ? loan.contractId : undefined, inNetWorth: v.inNetWorth, endsOn: v.endsOn || null, note: v.note, isActive: true,
      ...(planned ? { interestRate: optionalNumber(v.interestRate), payment: optionalNumber(v.payment), cycle: v.cycle, firstPaymentOn: v.firstPaymentOn || null } : {}) };
    if (!loan && (v.amount || !request.accountId)) { request.amount = readAmount(v.amount); request.asOf = v.asOf; }
    if (!await send(form, () => api(loan ? 'PUT' : 'POST', '/api/loans' + (loan ? '/' + loan.id : ''), request))) return false;
    toast(t(loan ? 'loan.saved' : 'loan.added'), { kind: 'ok' });
    onDone();
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('loan.deleteTitle'), text: t('loan.deleteText', { name: loan.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/loans/' + loan.id);
    toast(t('loan.deleted'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: loan ? loan.name : t('loan.new'), body: form, actions: [...(loan ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  finish(dialog, form);
}

/** "Neue Restschuld eintragen": a stated figure after a special repayment or a rate change; it re-bases the plan. */
export function figureDialog({ loan, onDone }) {
  const form = h('form', { class: 'form' },
    field({ label: t('loan.debt'), name: 'amount', inputmode: 'decimal', required: true, autocomplete: 'off', hint: t('loan.figureHint') }),
    field({ label: t('loan.debtOn'), name: 'asOf', type: 'date', value: today(), max: today(), required: true }),
    field({ label: t('loan.figureNote'), name: 'note', maxlength: 500, autocomplete: 'off' }));
  const save = async () => {
    const v = formValues(form);
    if (!await send(form, () => api('POST', `/api/loans/${loan.id}/balances`, { amount: readAmount(v.amount), asOf: v.asOf, note: v.note }))) return false;
    toast(t('loan.figureSaved'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: t('loan.newFigure'), body: form, size: 's', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  finish(dialog, form);
}

const TRADE_TYPES = ['buy', 'sell', 'dividend', 'interest', 'fee', 'tax', 'deposit', 'withdrawal', 'transfer_in', 'transfer_out', 'split'];
const WITH_SECURITY = ['buy', 'sell', 'transfer_in', 'transfer_out', 'dividend', 'split'], WITH_QUANTITY = ['buy', 'sell', 'transfer_in', 'transfer_out', 'split'];

/** A trade of a depot: the type, the security (by its ISIN, which is checked), the pieces, the price or the value, fees and taxes. A sale that would take a position below zero is refused with its reason. */
export function tradeDialog({ depot, trade, securities, preset = {}, onDone }) {
  let type = trade ? trade.type : preset.type || 'buy';
  const security = trade ? securities.find((s) => s.id === trade.securityId) : preset.security;
  const known = securities.map((s) => [s.id, s.name + (s.isin ? ' · ' + s.isin : '')]);
  const securityBox = h('div', { class: 'stack s' });
  const paint = () => securityBox.replaceChildren(...(WITH_SECURITY.includes(type) ? [
    known.length ? field({ label: t('trade.security'), name: 'securityId', type: 'select', value: security ? security.id : '', options: [['', t('trade.newSecurity')], ...known], search: known.length > 8 }) : null,
    field({ label: t('trade.isin'), name: 'isin', value: '', maxlength: 12, autocomplete: 'off', hint: t('trade.isinHint') }),
    field({ label: t('trade.name'), name: 'name', value: '', maxlength: 200, autocomplete: 'off' }),
    field({ label: t('trade.quantity'), name: 'quantity', inputmode: 'decimal', value: trade && trade.quantity ? trade.quantity : preset.quantity || '', autocomplete: 'off', hint: type === 'split' ? t('trade.splitHint') : undefined }),
  ].filter(Boolean) : []));
  paint();
  const form = h('form', { class: 'form' },
    field({ label: t('trade.type'), name: 'type', type: 'select', value: type, options: TRADE_TYPES.map((x) => [x, t('trade.type.' + x)]), search: false, onchange: (v) => { type = v; paint(); } }),
    field({ label: t('trade.day'), name: 'day', type: 'date', value: trade ? trade.day : preset.day || today(), max: today(), required: true }),
    securityBox,
    field({ label: t('trade.price'), name: 'price', inputmode: 'decimal', value: trade && trade.price ? trade.price : '', autocomplete: 'off' }),
    field({ label: t('trade.amount'), name: 'amount', inputmode: 'decimal', value: trade && trade.amount ? trade.amount : preset.amount || '', autocomplete: 'off', hint: t('trade.amountHint') }),
    field({ label: t('trade.fees'), name: 'fees', inputmode: 'decimal', value: trade ? trade.fees : '0', autocomplete: 'off' }),
    field({ label: t('trade.taxes'), name: 'taxes', inputmode: 'decimal', value: trade ? trade.taxes : '0', autocomplete: 'off' }),
    field({ label: t('trade.currency'), name: 'currency', value: trade ? trade.currency : depot.currency, maxlength: 3, autocomplete: 'off' }),
    field({ label: t('trade.note'), name: 'note', maxlength: 500, value: trade ? trade.note : '', autocomplete: 'off' }));
  const save = async () => {
    const v = formValues(form);
    const request = { type, day: v.day, currency: (v.currency || '').toUpperCase(), price: optionalNumber(v.price), amount: optionalNumber(v.amount), fees: optionalNumber(v.fees) ?? 0, taxes: optionalNumber(v.taxes) ?? 0, note: v.note };
    if (WITH_SECURITY.includes(type)) { request.securityId = v.securityId || undefined; request.isin = v.isin || undefined; request.name = v.name || undefined; }
    if (WITH_QUANTITY.includes(type)) request.quantity = optionalNumber(v.quantity);
    if (!await send(form, () => api(trade ? 'PUT' : 'POST', `/api/depots/${depot.accountId}/trades` + (trade ? '/' + trade.id : ''), request))) return false;
    toast(t(trade ? 'trade.saved' : 'trade.added'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: trade ? t('trade.edit') : t('trade.new'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  finish(dialog, form);
}

/** "Kurs eintragen": a price of a day, typed (it beats the bank's and the source's on that day). */
export function priceDialog({ security, currency, onDone }) {
  const form = h('form', { class: 'form' },
    field({ label: t('price.price'), name: 'price', inputmode: 'decimal', required: true, autocomplete: 'off' }),
    field({ label: t('price.currency'), name: 'currency', value: currency, maxlength: 3, autocomplete: 'off' }),
    field({ label: t('price.day'), name: 'day', type: 'date', value: today(), max: today(), required: true }));
  const save = async () => {
    const v = formValues(form);
    if (!await send(form, () => api('POST', `/api/securities/${security.id}/prices`, { price: readAmount(v.price), currency: (v.currency || '').toUpperCase(), day: v.day }))) return false;
    toast(t('price.saved'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: t('price.title', { name: security.name }), body: form, size: 's', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  finish(dialog, form);
}

/** "Kurse": the rates the figure used ("1 USD = 0,9091 € · EZB · 2. März", an old one marked) and the state of the fetch. */
export function ratesDialog({ total, status }) {
  const rows = total.fixings.map((f) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' },
    h('span', { class: 'row-title', text: t('rates.line', { currency: f.currency, rate: f.rate, base: total.currency === 'EUR' ? '€' : 'EUR' }) }),
    h('span', { class: 'row-sub', text: t('rates.source', { day: fmtDay(f.day) }) + (f.stale ? ' · ' + t('rates.stale') : '') })))));
  const state = h('p', { class: 'wealth-sub', text: !status.enabled ? t('rates.off') : status.failing ? t('rates.failing') : status.newest ? t('rates.state', { oldest: fmtDay(status.oldest), newest: fmtDay(status.newest) }) : t('rates.none') });
  const missing = status.missing.length ? h('p', { class: 'wealth-sub', text: t('rates.missing', { what: status.missing.join(', ') }) }) : null;
  openDialog({ title: t('rates.title'), size: 's', body: h('div', { class: 'stack s' }, rows.length ? h('ul', { class: 'list' }, rows) : h('p', { class: 'wealth-sub', text: t('rates.noneUsed' ) }), state, missing), actions: [{ label: t('common.close'), kind: 'primary' }] });
}

