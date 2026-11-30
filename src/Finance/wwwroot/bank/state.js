/* What a bank connection looks like in words: one place for Konten (the warning in an account's second line) and the Bankverbindungen page (ARCHITECTURE 6.8).
 * The server sends the facts (state, consent end, rest, failures, last read); what to say about them is decided here, once. */
import { t, tp, fmtDay, fmtDate, fmtAgo } from '/base/i18n.js';
import { h, icon, api, toast, errorText, ApiError } from '/base/base.js';
import { loadAll } from '/lib.js';

/** From this many days before the end of the consent the person is told (6.8); the server computes nothing, the page counts. */
const WARN_DAYS = 14;
const DAY = 86400000;

/** All connections of the person. A page whose subject is the banks asks with loadBanks(), which fails when the server cannot say (a failure must never read as "no bank yet"). */
export const loadBanks = () => loadAll('/api/bank/connections');
/** The same for the pages that only decorate their accounts with the bank: a server that cannot say leaves them as they were. */
export const loadConnections = () => loadBanks().catch(() => []);

/** The days left of the consent: 0 on the last day, negative when it has passed, null when the bank named no end. */
export function daysLeft(c, now = Date.now()) {
  if (!c.validUntil) return null;
  return Math.floor((new Date(c.validUntil).getTime() - now) / DAY);
}

/** Accounts that wait for the person's choice (new, existing, skip): the bank lists them, none of them is linked, none was declined. */
export const unchosen = (c) => c.accounts.filter((a) => !a.accountId && a.sync);

/**
 * The one thing a person should know about a connection, or null when all is well:
 * { tone: 'warn' | 'danger', short, long, action } where `short` fits an account's second line, `long` explains, and `action` names what helps
 * ('tan', 'renew', 'pin', 'choose', 'refresh'). The order is the order of 6.9: a TAN is looked at before the consent.
 */
export function concern(c, now = Date.now()) {
  if (c.state === 'removed') return { tone: 'warn', short: t('banks.state.removed'), long: t('banks.state.removed'), action: null };
  if (c.state === 'tan_needed') return { tone: 'warn', short: t('banks.state.tan_needed'), long: t('err.bank.tan_needed'), action: 'tan' };
  if (c.state === 'consent_ended') return { tone: 'danger', short: t('banks.state.consent_ended'), long: t('err.bank.consent_ended'), action: 'renew' };
  if (c.state === 'failing') {
    const pin = c.errorCode === 'bank.fints_pin_wrong' || c.errorCode === 'bank.fints_access_locked';
    return { tone: 'danger', short: t('banks.state.failing'), long: c.errorCode ? t('err.' + c.errorCode) : t('err.bank.sync_failed'), action: pin ? 'pin' : c.provider === 'fints' ? 'refresh' : 'renew' };
  }
  if (unchosen(c).length) return { tone: 'warn', short: t('banks.state.unchosen'), long: t('banks.state.unchosen'), action: 'choose' };
  const left = daysLeft(c, now);
  if (left !== null && left <= WARN_DAYS) {
    const text = left <= 0 ? t('banks.endsToday') : tp('banks.endsIn', left);
    return { tone: 'warn', short: text, long: text, action: 'renew' };
  }
  return null;
}

/** The state as one word for a badge: { text, kind } with the kind a badge understands. */
export function stateWord(c) {
  const kind = { active: 'ok', tan_needed: 'warn', consent_ended: 'danger', failing: 'danger', removed: '', connecting: '' }[c.state] ?? '';
  return { text: t('banks.state.' + c.state), kind };
}

/** "gelesen vor 5 Minuten", or that nothing was read yet. */
export const lastRead = (c) => (c.lastOkAt ? t('banks.lastRead', { ago: fmtAgo(c.lastOkAt) }) : t('banks.neverRead'));

/** When the bank rests (a rate limit), as a time of day; null when it does not. */
export const resting = (c, now = Date.now()) => (c.restUntil && new Date(c.restUntil).getTime() > now ? t('banks.rest', { time: fmtDate(c.restUntil) }) : null);

/** The end of the consent as a date, for the quiet line of a connection. */
export const validUntil = (c) => (c.validUntil ? t('banks.validUntil', { day: fmtDay(c.validUntil) }) : null);

/** The account (by its Finanzen id) -> { connection, bankAccount } of the bank that fills it, for the pages that show accounts. */
export function bankOfAccounts(connections) {
  const map = new Map();
  for (const connection of connections) for (const bankAccount of connection.accounts) if (bankAccount.accountId) map.set(bankAccount.accountId, { connection, bankAccount });
  return map;
}

/** "Jetzt aktualisieren" of one account; resolves to the summary of the read, the caller says what happened (errors are the caller's: they are ApiErrors). */
export const refreshAccount = (accountId, job) => api('POST', `/api/accounts/${accountId}/refresh` + (job ? '?job=' + job : ''));
export const refreshConnection = (id, job) => api('POST', `/api/bank/connections/${id}/sync` + (job ? '?job=' + job : ''));

/** "Jetzt aktualisieren" of one account with the answer as a toast, then onDone: the same on Konten and Buchungen. */
export async function refreshNow(account, onDone) {
  try { const { text, kind } = summaryText(await refreshAccount(account.id)); toast(text, { kind }); }
  catch (e) { if (!(e instanceof ApiError)) throw e; toast(errorText(e), { kind: 'danger' }); }
  onDone();
}

/** What a finished read says, as a sentence for a toast with its kind: how many new bookings, or why it failed or was only partial. */
export function summaryText(summary) {
  const counts = summary.counts || {};
  if (summary.result === 'failed') return { text: t('err.' + (summary.errorCode || 'bank.sync_failed')), kind: 'danger' };
  if (summary.result === 'partial') return { text: t('banks.refreshedPartial', { why: counts.flags && counts.flags.length ? t('bank.flag.' + counts.flags[0]) : '' }).trim(), kind: 'info' };
  return { text: counts.new ? tp('banks.refreshed', counts.new) : t('banks.refreshedNone'), kind: 'ok' };
}

/**
 * What a bank adds to an account's row: `updated` ("aktualisiert vor 5 Minuten") ends the second line; `warning` is what is wrong, a line of its own under it
 * (on a phone the second line ends in "…" and a warning must not be cut off). Both are null for an account without a bank.
 */
export function bankNote(link) {
  if (!link) return { updated: null, warning: null };
  const problem = concern(link.connection);
  return {
    updated: link.connection.lastOkAt ? t('banks.updated', { ago: fmtAgo(link.connection.lastOkAt) }) : null,
    warning: problem ? h('span', { class: 'row-sub bank-concern ' + problem.tone }, icon('alert'), problem.short) : null,
  };
}
