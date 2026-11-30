/* Einstellungen › Bankverbindungen (PAGES.md "Bankverbindungen"): the connected banks with what is wrong with each, the person's own Enable Banking application,
 * and the switch for reading in the background. The floating bar connects a bank (Enable Banking) or a FinTS bank. Everything a person must do is a button
 * on the row it belongs to; a warning is one line that does it when pressed. */
import { t, tp, getLang, fmtAgo } from '/base/i18n.js';
import { h, icon, api, confirmDialog, emptyState, switchField, badge, prefs, toast, errorText, busy, ApiError } from '/base/base.js';
import { openActions, progress, withJob } from '/feedback.js';
import { avatar } from '/base/parts.js';
import { loadAll } from '/lib.js';
import { concern, stateWord, lastRead, resting, validUntil, loadBanks, refreshConnection, summaryText, unchosen } from '/bank/state.js';
import { profileDialog, verifyProfile, removeProfile, pickBankDialog, chooseDialog, fintsDialog, pinDialog, tanDialog } from '/bank/dialogs.js';

/** `chooseId`: the callback sends the person here with the connection that was just made, so its accounts are chosen on the page of the app (not on the callback). */
export async function banksPage(app, { chooseId } = {}) {
  const [profile, connections, accounts] = await Promise.all([api('GET', '/api/bank/profile'), loadBanks(), loadAll('/api/accounts')]);
  const refresh = () => app.refresh();
  const hasApp = !!profile.appId;
  const later = (fn) => setTimeout(fn, 0);        // a dialog that follows a dialog starts after the first one has closed

  /* ---------- the actions ---------- */
  const fail = (e) => { if (!(e instanceof ApiError)) throw e; toast(errorText(e), { kind: 'danger' }); };
  const choose = (c) => chooseDialog({ connection: c, accounts, onDone: refresh });
  async function askTan(c) {
    try { tanDialog({ id: c.id, challenge: await api('GET', `/api/bank/connections/${c.id}/challenge`), onDone: (answer) => later(() => (answer && answer.connection && unchosen(answer.connection).length ? choose(answer.connection) : refresh())) }); }
    catch (e) { if (e instanceof ApiError && e.status === 404) return read(c); fail(e); }   // nothing parked: a refresh makes the bank ask anew
  }
  async function read(c) {
    // the row says it is being read, and its line of facts becomes the progress of the read (connecting, then account k of n)
    const row = rows.get(c.id);
    const bar = progress({ label: t('banks.reading') });
    const [facts, word] = [row.facts.cloneNode(true), row.word.textContent];
    row.facts.replaceChildren(bar.el); row.word.textContent = t('banks.reading');
    try {
      const summary = await withJob((job) => refreshConnection(c.id, job), bar);
      const { text, kind } = summaryText(summary);
      toast(text, { kind });
      refresh();
      if (summary.errorCode === 'bank.tan_needed') later(() => askTan(c));
    } catch (e) { row.facts.replaceChildren(...facts.childNodes); row.word.textContent = word; fail(e); if (e instanceof ApiError && e.code === 'bank.tan_pending') later(() => askTan(c)); }
  }
  async function renew(c) {
    try {
      const { url } = await api('POST', '/api/bank/connect', { renews: c.id });
      toast(t('banks.going', { bank: c.institution }));
      location.assign(url);
    } catch (e) { fail(e); }
  }
  async function remove(c) {
    if (!await confirmDialog({ title: t('banks.removeTitle'), text: t('banks.removeText', { bank: c.institution }), confirmLabel: t('banks.action.remove'), danger: true, icon: 'trash' })) return;
    try { await api('DELETE', '/api/bank/connections/' + c.id); toast(t('banks.removed'), { kind: 'ok' }); refresh(); } catch (e) { fail(e); }
  }
  const ACTIONS = {
    refresh: { label: t('banks.action.refresh'), icon: 'refresh', run: read },
    renew: { label: t('banks.action.renew'), icon: 'external', run: renew },
    choose: { label: t('banks.action.choose'), icon: 'list', run: choose },
    tan: { label: t('banks.action.tan'), icon: 'lock', run: askTan },
    pin: { label: t('banks.action.pin'), icon: 'lock', run: (c) => pinDialog({ connection: c, onDone: refresh }) },
  };
  const menuOf = (c) => [
    ACTIONS.refresh,
    ...(unchosen(c).length ? [ACTIONS.choose] : []),
    ...(c.state === 'tan_needed' ? [ACTIONS.tan] : []),
    ...(c.provider === 'fints' ? [ACTIONS.pin] : [ACTIONS.renew]),
    '-',
    { label: t('banks.action.remove'), icon: 'trash', danger: true, run: remove },
  ].map((item) => (item === '-' ? item : { ...item, run: () => item.run(c) }));

  /* ---------- the connected banks ---------- */
  const rows = new Map();           // connection id -> the parts of its row that a read changes
  function connectionRow(c) {
    const problem = concern(c);
    const word = stateWord(c);
    const facts = [t('banks.provider.' + c.provider), tp('accounts.count', c.accounts.length), lastRead(c), validUntil(c), resting(c), c.failures ? tp('banks.failures', c.failures) : null].filter(Boolean);
    const act = problem && problem.action ? ACTIONS[problem.action] : null;
    const wordEl = badge(word.text, word.kind), factsEl = h('span', { class: 'row-sub', text: facts.join(' · ') });
    rows.set(c.id, { word: wordEl, facts: factsEl });
    return h('li', null, h('div', { class: 'row wrap' },
      avatar({ name: c.institution, icon: 'bank', cat: 4 }),
      h('span', { class: 'row-main' },
        h('span', { class: 'row-title' }, c.institution, ' ', wordEl),
        factsEl,
        problem ? h('span', { class: 'row-sub bank-concern ' + problem.tone, text: problem.long }) : null),
      h('span', { class: 'row-end' },
        act ? h('button', { class: 'btn mini', type: 'button', onclick: (e) => busy(e.currentTarget, Promise.resolve(act.run(c))) }, act.label) : null,
        h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('banks.more', { name: c.institution }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, menuOf(c)) }, icon('more')))));
  }

  /* ---------- the application at Enable Banking ---------- */
  const profileDone = () => refresh();
  const appRow = () => h('li', null, h('div', { class: 'row wrap' }, h('span', { class: 'row-lead' }, icon('key')),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: hasApp ? profile.appId : t('banks.app.none') }),
      h('span', { class: 'row-sub', text: hasApp ? t('banks.env.' + profile.environment) + (profile.verifiedAt ? ' · ' + t('banks.app.checked', { ago: fmtAgo(profile.verifiedAt) }) : '') : t('banks.app.intro') }),
      profile.active === false ? h('span', { class: 'row-sub bank-concern warn', text: t('banks.app.inactive') }) : null),
    h('span', { class: 'row-end' },
      h('button', { class: 'btn mini', type: 'button', onclick: () => profileDialog({ profile, onDone: profileDone }) }, hasApp ? t('banks.app.change') : t('banks.app.enter')),
      hasApp ? h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('banks.more', { name: t('banks.app.title') }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, [
        { label: t('banks.app.verify'), icon: 'refresh', run: () => verifyProfile(profileDone) },
        { label: t('banks.app.remove'), icon: 'trash', danger: true, run: () => removeProfile(profileDone) }]) }, icon('more')) : null)));

  /* ---------- the bar: connect a bank ---------- */
  const connect = () => { if (!hasApp) { profileDialog({ profile, onDone: profileDone }); return false; } pickBankDialog({ lang: getLang() }); return false; };
  app.bar([
    { label: t('banks.fintsShort'), icon: 'lock', kind: 'ghost', run: () => {
      fintsDialog({ onAnswer: (answer) => later(() => (answer.challenge ? tanDialog({ id: answer.id, challenge: answer.challenge, onDone: (a) => later(() => (a && a.connection ? choose(a.connection) : refresh())) }) : answer.connection ? choose(answer.connection) : refresh())) });
      return false;
    } },
    { label: t('banks.connect'), icon: 'plus', kind: 'primary', run: connect },
  ]);

  // the callback leads here with the new connection: its accounts are chosen now (a renewal has its accounts already and only says so)
  if (chooseId) {
    const made = connections.find((c) => c.id === chooseId);
    history.replaceState(null, '', '#/settings/banks');
    if (made && unchosen(made).length) later(() => choose(made));
    else if (made) later(() => toast(made.accounts.length ? t('banks.choose.renewed') : t('bank.callback.noAccounts'), { kind: 'ok' }));
  }

  const auto = switchField({ label: t('banks.auto.label'), hint: t('banks.auto.hint'), name: 'autoSync', checked: prefs.get('bank.auto_sync', true) !== false,
    onchange: (e) => prefs.set('bank.auto_sync', e.target.checked).catch((err) => { e.target.checked = !e.target.checked; fail(err); }) });

  return {
    title: t('banks.title'), back: '#/settings',
    body: h('div', { class: 'page narrow stack l' },
      h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('banks.list') }),
        connections.length
          ? h('div', { class: 'card flush' }, h('ul', { class: 'list' }, connections.map(connectionRow)))
          : h('div', { class: 'card' }, emptyState({ icon: 'bank', title: t('banks.empty.title'), text: t(hasApp ? 'banks.empty.text' : 'banks.empty.noApp') }))),
      h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('banks.app.title') }), h('div', { class: 'card flush' }, h('ul', { class: 'list' }, appRow()))),
      h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('banks.auto.title') }), h('div', { class: 'card' }, auto))),
  };
}
