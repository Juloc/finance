/* What the pages of Finanzen share: how money is written, the marks of the account kinds, and the dialogs that more than one page opens
 * (an account, a balance, a booking by hand). Parts of the look come from the base (CODE-07); nothing here draws a part of its own. */
import { t, locale, fmtDay } from '/base/i18n.js';
import { h, api, openDialog, confirmDialog, field, switchField, showErrors, clearErrors, formValues, toast, ApiError } from '/base/base.js';
import { avatar } from '/base/parts.js';

/* ---------- money ---------- */

/** What a total of the server leaves out, in words ("ohne 2 JPY: Kurs fehlt"), or null when it is complete: a figure that leaves something out says so next to the number. */
// what a total leaves out is a currency (a rate is missing) or "kind:name" (a price, a balance of a loan, the pieces of a security, a depot statement that could not be used)
const missingWord = (k) => { const [kind, ...name] = k.split(':'); return name.length && ['price', 'loan', 'quantity', 'report'].includes(kind) ? t(`total.${kind}`, { name: name.join(':') }) : k; };
export const missingWords = (keys) => keys.map(missingWord).join(', ');
export const totalNote = (total) => (!total || total.complete ? null : t('total.missing', { what: Object.entries(total.missing).map(([k, n]) => `${n} ${missingWord(k)}`).join(', ') }));

const formats = new Map();
/** An amount of the API (a string such as "-54.23") in its currency, in the person's language; incoming money has a "+". Display only: the figure stays a string everywhere else. */
export function fmtMoney(amount, currency, { sign = false } = {}) {
  const key = currency + (sign ? '+' : '') + locale();
  if (!formats.has(key)) formats.set(key, new Intl.NumberFormat(locale(), { style: 'currency', currency, ...(sign ? { signDisplay: 'exceptZero' } : {}) }));
  return formats.get(key).format(Number(amount));
}
/** The amount of a booking: with its sign, and the class that says incoming money. */
export const moneyNode = (amount, currency, { sign = true } = {}) =>
  h('span', { class: 'money' + (Number(amount) > 0 && sign ? ' income' : '') }, fmtMoney(amount, currency, { sign }));
/** The amount a person typed ("1.234,56" or "1234.56") as a number for the API, or null when it is none. */
export function readAmount(text) {
  const plain = String(text).trim().replace(/\s/g, '');
  const normal = plain.includes(',') ? plain.replace(/\./g, '').replace(',', '.') : plain;
  return /^[+-]?\d+(\.\d+)?$/.test(normal) ? Number(normal) : null;
}
export const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };

/**
 * A POST whose answer is a file (the tax export): the browser saves it under the name the server gave it. STOPGAP (PAGES.md: a save-file helper of the base): the answer is held as a Blob, which is fine for the size of a person's year.
 * The same headers as api() (SEC-04); an error answer is an ApiError with the server's code.
 */
export async function saveFile(url, body) {
  let res;
  try { res = await fetch(url, { method: 'POST', headers: { 'X-Base': '1', 'Content-Type': 'application/json' }, body: JSON.stringify(body), credentials: 'same-origin' }); }
  catch { throw new ApiError(0, { error: 'network' }); }
  if (!res.ok) throw new ApiError(res.status, await res.json().catch(() => ({})));
  const link = h('a', { href: URL.createObjectURL(await res.blob()), download: (res.headers.get('Content-Disposition') || '').match(/filename[^;=\n]*=\s*"?([^";\n]+)"?/)?.[1] || 'steuern' });
  document.body.append(link); link.click(); link.remove();
  setTimeout(() => URL.revokeObjectURL(link.href), 60000);
}

/* ---------- the kinds of account and their marks ---------- */

export const KINDS = ['current', 'savings', 'credit_card', 'wallet', 'cash', 'depot', 'loan', 'other'];
const MARKS = { current: ['bank', 4], savings: ['piggy', 2], credit_card: ['card', 3], wallet: ['wallet', 1], cash: ['coins', 9], depot: ['chart', 6], loan: ['house-loan', 5], other: ['safe', 8] };
/** The round mark of an account: the symbol of its kind on the colour of its kind. */
export const accountMark = (account, size) => avatar({ name: account.name, icon: MARKS[account.kind][0], cat: MARKS[account.kind][1], size });

/** The default group has no name of its own until the person gives it one. */
export const groupName = (g) => g.name || t('group.default');

/** Every page of a list of the server, one after the other (the lists of accounts and groups are short, LIST-01). */
export async function loadAll(url) {
  const items = [];
  let cursor = null;
  do {
    const page = await api('GET', url + (cursor ? `?cursor=${encodeURIComponent(cursor)}` : ''));
    items.push(...page.items);
    cursor = page.next || null;
  } while (cursor);
  return items;
}

/** The accounts of the person and, beside them, those other people shared with them: the first page carries both, the rest of the own ones follows (the lists are short, LIST-01). */
export async function loadAccounts() {
  const first = await api('GET', '/api/accounts');
  const items = [...first.items];
  for (let cursor = first.next; cursor;) { const page = await api('GET', `/api/accounts?cursor=${encodeURIComponent(cursor)}`); items.push(...page.items); cursor = page.next || null; }
  return { items, shared: first.shared || [] };
}

/** The second line of an account: bank, kind, and what its balance is with the day it is true for. */
export function accountLine(a) {
  const meaning = a.balance ? t('balance.' + a.balance.meaning, { day: fmtDay(a.balance.asOf) }) : null;
  return [a.institution, t('kind.' + a.kind), meaning].filter(Boolean).join(' · ');
}

/* ---------- the dialogs ---------- */

/** One try of a request in a form: the fields show the errors of the server, nothing else happens. Returns whether it worked. */
export async function send(form, request) {
  clearErrors(form);
  try { await request(); return true; }
  catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
}

/** Make or change an account. A file or a bank fills kind and institution of its accounts, so those are fixed there; the person's name, group and counting stay theirs. */
export function accountDialog({ account, groups, onDone }) {
  const manual = !account || account.source === 'manual';
  const form = h('form', { class: 'form' },
    field({ label: t('account.name'), name: 'name', value: account ? account.name : '', maxlength: 100, required: true, autocomplete: 'off' }),
    field({ label: t('account.kind'), name: 'kind', type: 'select', value: account ? account.kind : 'current', options: KINDS.map((k) => [k, t('kind.' + k)]), search: false, disabled: !manual }),
    field({ label: t('account.institution'), name: 'institution', value: account ? account.institution : '', maxlength: 100, autocomplete: 'off', disabled: !manual }),
    // a bank's account has its reference from the bank; the others may be given one, so a transfer between two of them is found (the server keeps only a token and the last four characters)
    !account || account.source === 'manual' || account.source === 'file' ? field({ label: t('account.iban'), name: 'iban', value: '', autocomplete: 'off', placeholder: account && account.ibanLast4 ? t('account.ibanKept', { last4: account.ibanLast4 }) : '', hint: t('account.ibanHint') }) : null,
    account ? null : field({ label: t('account.currency'), name: 'currency', value: 'EUR', maxlength: 3, autocomplete: 'off', hint: t('account.currencyHint') }),
    groups.length ? field({ label: t('account.group'), name: 'groupId', type: 'select', value: account && account.groupId ? account.groupId : (groups.find((g) => g.isDefault) || groups[0]).id, options: groups.map((g) => [g.id, groupName(g)]) }) : null,
    switchField({ label: t('account.inNetWorth'), hint: t('account.inNetWorthHint'), name: 'inNetWorth', checked: account ? account.inNetWorth : true }));
  const save = async () => {
    const v = formValues(form);
    const body = { name: v.name, kind: v.kind, institution: v.institution, groupId: v.groupId || null, inNetWorth: v.inNetWorth };
    if (v.iban) body.iban = v.iban;
    if (!account) body.currency = (v.currency || '').toUpperCase();
    if (!await send(form, () => (account ? api('PUT', '/api/accounts/' + account.id, body) : api('POST', '/api/accounts', body)))) return false;
    toast(account ? t('account.saved') : t('account.added'), { kind: 'ok' });
    onDone();
  };
  const hide = async () => { await api('POST', `/api/accounts/${account.id}/${account.isActive ? 'hide' : 'show'}`); toast(t(account.isActive ? 'account.hidden' : 'account.shown'), { kind: 'ok' }); onDone(); };
  const remove = async () => {
    if (!await confirmDialog({ title: t('account.deleteTitle'), text: t('account.deleteText', { name: account.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/accounts/' + account.id);
    toast(t('account.deleted'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({
    title: account ? t('account.edit') : t('account.new'), body: form, size: 's',
    actions: [
      ...(account ? [{ label: t(account.isActive ? 'account.hide' : 'account.show'), icon: account.isActive ? 'eye-off' : 'eye', kind: 'ghost', side: 'start', run: hide }] : []),
      ...(account && manual ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: remove }] : []),
      { label: t('common.cancel'), kind: 'ghost' },
      { label: t('common.save'), kind: 'primary', run: save },
    ],
  });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/** Enter a balance: the figure the person reads off their bank or their wallet, true for a day. */
export function balanceDialog({ account, onDone }) {
  const form = h('form', { class: 'form' },
    field({ label: t('balance.amount'), name: 'amount', inputmode: 'decimal', required: true, autocomplete: 'off', hint: t('balance.amountHint') }),
    field({ label: t('balance.currency'), name: 'currency', value: account.currency, maxlength: 3, autocomplete: 'off' }),
    field({ label: t('balance.day'), name: 'asOf', type: 'date', value: today(), max: today(), required: true }),
    field({ label: t('balance.note'), name: 'note', type: 'textarea', rows: 2, maxlength: 2000 }));
  const save = async () => {
    const v = formValues(form);
    if (!await send(form, () => api('POST', `/api/accounts/${account.id}/balances`, { amount: readAmount(v.amount), currency: v.currency.toUpperCase(), asOf: v.asOf, note: v.note }))) return false;
    toast(t('balance.saved'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: t('balance.title', { name: account.name }), body: form, size: 's', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/** A booking by hand: only on a manual account, only for a day that is not in the future. */
export function manualBookingDialog({ account, accounts, onDone }) {
  const manual = accounts.filter((a) => a.source === 'manual' && a.isActive);
  const chosen = account && account.source === 'manual' ? account : manual[0];
  const form = h('form', { class: 'form' },
    field({ label: t('booking.account'), name: 'accountId', type: 'select', value: chosen.id, options: manual.map((a) => [a.id, a.name]), search: false }),
    field({ label: t('booking.day'), name: 'day', type: 'date', value: today(), max: today(), required: true }),
    field({ label: t('booking.amount'), name: 'amount', inputmode: 'decimal', required: true, autocomplete: 'off', hint: t('booking.amountHint') }),
    field({ label: t('booking.counterparty'), name: 'counterparty', maxlength: 200, autocomplete: 'off' }),
    field({ label: t('booking.purpose'), name: 'purpose', type: 'textarea', rows: 2, maxlength: 500 }),
    field({ label: t('booking.note'), name: 'note', type: 'textarea', rows: 2, maxlength: 2000 }));
  const save = async () => {
    const v = formValues(form);
    const target = manual.find((a) => a.id === v.accountId);
    if (!await send(form, () => api('POST', '/api/bookings', { accountId: v.accountId, day: v.day, amount: readAmount(v.amount), currency: target.currency, counterparty: v.counterparty, purpose: v.purpose, note: v.note }))) return false;
    toast(t('booking.added'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: t('booking.new'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/** The menu of an account's ⋯: the same on Konten and on Buchungen. A bank's account can be refreshed from it (ctx.bankOf, ctx.bankRefresh); where the row has its own ↻ on a wide screen (ctx.rowRefresh) the entry is only for a phone. */
export function accountMenu(a, ctx) {
  const refresh = ctx.bankOf && ctx.bankOf(a) && !(ctx.rowRefresh && matchMedia('(min-width: 600px)').matches);
  return [
    ...(refresh ? [{ label: t('banks.refreshAccount'), icon: 'refresh', run: () => ctx.bankRefresh(a) }, '-'] : []),
    { label: t('menu.balance'), icon: 'edit', run: () => balanceDialog({ account: a, onDone: ctx.refresh }) },
    ...(a.source === 'manual' ? [{ label: t('menu.booking'), icon: 'plus', run: () => manualBookingDialog({ account: a, accounts: ctx.accounts, onDone: ctx.refresh }) }] : []),
    { label: t('menu.import'), icon: 'download', run: () => ctx.openImport(a.id) },
    { label: t('menu.bookings'), icon: 'list', href: '#/bookings/' + a.id },
    ...(ctx.share ? [{ label: t('menu.share'), icon: 'user', run: () => ctx.share(a) }] : []),
    '-',
    { label: t('menu.edit'), icon: 'sliders', run: () => accountDialog({ account: a, groups: ctx.groups, onDone: ctx.refresh }) },
  ];
}
