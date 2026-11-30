/* The dialogs of the bank connections (PAGES.md "Bankverbindungen"): the person's Enable Banking application, choosing a bank, choosing what happens to its
 * accounts, a FinTS bank with its TAN and its PIN. Every secret goes from a field to the server and nowhere else: it is not kept in a variable longer than
 * the request, not logged and not shown again. What changes a key or a login is confirmed first (AUTH-15, withStepUp). */
import { t } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, passwordField, segmented, notice, emptyState, loading, skeleton, formValues, clearErrors, showErrors, copyText, toast, errorText, ApiError } from '/base/base.js';
import { withStepUp } from '/base/account.js';
import { avatar } from '/base/parts.js';
import { send } from '/lib.js';
import { failure, progress } from '/feedback.js';

/** A request that changes what lets the app into a bank: the person confirms first (AUTH-15). Resolves to the answer, or to nothing when it failed (the form shows why) or the person did not confirm. */
async function stepped(form, request, text) {
  clearErrors(form);
  try { return await withStepUp(request, { purpose: 'bank.key', text }); }
  catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return undefined; }
}

const submitOnEnter = (form, dialog) => form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });

/* ---------- the application at Enable Banking ---------- */

/** The address the person enters at Enable Banking, in a box they can copy from. */
function redirectBox(url) {
  if (!url) return notice(t('banks.app.redirectMissing'), 'warn');
  return h('div', { class: 'secret redirect-box' }, h('code', { class: 'mono', text: url }),
    h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('common.copy'), onclick: () => copyText(url) }, icon('copy')));
}

/** Enter or change the application: its id, its key and its environment. The key is sealed by the server and never comes back. */
export function profileDialog({ profile, onDone }) {
  const key = field({ label: t('banks.app.key'), name: 'privateKey', type: 'textarea', rows: 5, hint: t('banks.app.keyHint'), autocomplete: 'off', spellcheck: 'false', class: 'textarea mono' });
  const file = h('input', { type: 'file', accept: '.pem,.key,.txt,text/plain', hidden: true,
    onchange: async (e) => { const f = e.target.files[0]; if (f) key.querySelector('textarea').value = await f.text(); e.target.value = ''; } });
  const form = h('form', { class: 'form', autocomplete: 'off' },
    h('div', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('banks.app.stepsTitle') }),
      h('ol', { class: 'steps-text' }, h('li', { text: t('banks.app.step1') }), h('li', null, t('banks.app.step2'), redirectBox(profile.redirectUrl)), h('li', { text: t('banks.app.step3') }))),
    field({ label: t('banks.app.id'), name: 'appId', value: profile.appId || '', maxlength: 100, required: true, autocomplete: 'off', spellcheck: 'false' }),
    key,
    h('div', null, file, h('button', { class: 'btn outline', type: 'button', onclick: () => file.click() }, icon('upload'), t('banks.app.keyFile'))),
    field({ label: t('banks.app.env'), name: 'environment', type: 'select', value: profile.environment || 'sandbox', search: false,
      options: [['sandbox', t('banks.env.sandbox')], ['production', t('banks.env.production')]] }));
  const save = async () => {
    const v = formValues(form);
    const body = { appId: v.appId, privateKey: v.privateKey, environment: v.environment };
    const saved = await stepped(form, () => api('PUT', '/api/bank/profile', body), t('banks.app.confirm'));
    if (!saved) return false;
    form.querySelector('textarea').value = '';
    toast(t('banks.app.saved'), { kind: 'ok' });
    onDone(saved);
  };
  const dialog = openDialog({
    title: t('banks.app.title'), body: form,
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }],
  });
}

/** Check the stored application against the provider again, and say what is wrong when something is. */
export async function verifyProfile(onDone) {
  const profile = await api('POST', '/api/bank/profile/verify');
  toast(t('banks.app.verified'), { kind: 'ok' });
  onDone(profile);
}

/** Remove the application and its key; refused while a bank is still connected through it. */
export async function removeProfile(onDone) {
  if (!await confirmDialog({ title: t('banks.app.removeTitle'), text: t('banks.app.removeText'), confirmLabel: t('banks.app.remove'), danger: true, icon: 'trash' })) return;
  await api('DELETE', '/api/bank/profile');
  toast(t('banks.app.removed'), { kind: 'ok' });
  onDone();
}

/* ---------- choosing a bank ---------- */

const COUNTRIES = ['DE', 'AT', 'CH', 'NL', 'BE', 'LU', 'FR', 'ES', 'PT', 'IT', 'IE', 'DK', 'SE', 'FI', 'NO', 'PL', 'CZ', 'GB'];

/** Choose a bank from the provider's list (search, country, kind of account); the choice sends the browser to the bank's own page. */
export function pickBankDialog({ lang }) {
  const names = new Intl.DisplayNames([lang], { type: 'region' });
  let country = 'DE', psu = 'personal', list = [], query = '';
  const results = h('div', { class: 'stack s' });
  const search = field({ label: t('banks.pick.search'), name: 'q', type: 'search', autocomplete: 'off', labelHidden: true, placeholder: t('banks.pick.search'), oninput: (e) => { query = e.target.value.trim().toLowerCase(); paint(); } });
  const body = h('div', { class: 'stack' },
    h('div', { class: 'cluster' },
      field({ label: t('banks.pick.country'), name: 'country', type: 'select', value: country, search: true, options: COUNTRIES.map((c) => [c, names.of(c) || c]), onchange: (v) => { country = v; load(); } }),
      segmented({ name: 'psu', label: t('banks.pick.type'), value: psu, options: [['personal', t('banks.psu.personal')], ['business', t('banks.psu.business')]], onchange: (v) => { psu = v; paint(); } })),
    search, results, h('p', { class: 'muted small', text: t('banks.pick.hint') }));

  async function go(bank) {
    results.replaceChildren(loading(), h('p', { class: 'muted center', text: t('banks.going', { bank: bank.name }) }));
    try {
      const { url } = await api('POST', '/api/bank/connect', { institution: bank.name, country, psuType: psu });
      location.assign(url);
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      toast(errorText(e), { kind: 'danger' });
      paint();
    }
  }
  function paint(reason) {
    const shown = list.filter((b) => b.psuTypes.includes(psu) && b.name.toLowerCase().includes(query));
    if (!shown.length) {
      results.replaceChildren(emptyState({ icon: 'bank', title: t(query ? 'banks.pick.none' : 'err.' + (reason || 'bank.empty_list'), { q: query }), text: '' }));
      return;
    }
    results.replaceChildren(h('ul', { class: 'list lines bank-pick' }, shown.map((b) => h('li', null,
      h('button', { class: 'row link', type: 'button', onclick: () => go(b) }, avatar({ name: b.name, icon: 'bank', cat: 4, size: 's' }),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: b.name })), h('span', { class: 'row-end' }, icon('right')))))));
  }
  let reason = null;
  async function load() {
    results.replaceChildren(skeleton(6));
    try {
      const answer = await api('GET', '/api/bank/institutions?country=' + country);
      list = answer.items; reason = answer.emptyReason; paint(reason);
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      list = [];
      results.replaceChildren(failure(e, load));
    }
  }
  openDialog({ title: t('banks.pick.title'), body, actions: [{ label: t('common.cancel'), kind: 'ghost' }] });
  load();
}

/* ---------- what happens to the accounts of a bank ---------- */

/** One choice per account of the connection: a new account here, one of the person's own that is still empty, or not this one. Applies at once, all or nothing. */
export function chooseDialog({ connection, accounts, onDone }) {
  const open = accounts.filter((a) => a.source === 'manual' && a.isActive);
  const form = h('form', { class: 'form' }, h('p', { class: 'muted', text: t('banks.choose.text') }),
    ...connection.accounts.map((a) => field({
      label: a.displayName + (a.ibanLast4 ? ' …' + a.ibanLast4 : '') + (a.currency ? ' · ' + a.currency : ''), name: a.id, type: 'select', search: false,
      value: a.accountId ? 'link' : a.sync && a.currency ? 'new' : 'skip',
      options: [
        ...(a.accountId ? [['link', t('banks.choose.into', { name: (accounts.find((x) => x.id === a.accountId) || {}).name || a.displayName })]] : []),
        ...(a.accountId ? [] : [['new', t('banks.choose.new')]]),
        ...(a.accountId ? [] : open.filter((x) => !a.currency || x.currency === a.currency).map((x) => ['existing:' + x.id, t('banks.choose.into', { name: x.name })])),
        ['skip', t('banks.choose.skip')]],
    })));
  const save = async () => {
    const v = formValues(form);
    const picks = connection.accounts.filter((a) => !a.accountId).map((a) => {
      const [choice, accountId] = v[a.id].split(':');
      return { bankAccountId: a.id, choice, accountId: accountId || null };
    });
    if (!await send(form, () => api('PUT', `/api/bank/connections/${connection.id}/accounts`, { accounts: picks }))) return false;
    toast(t('banks.choose.done'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({
    title: t('banks.choose.title', { bank: connection.institution }), body: form, size: 's',
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('banks.choose.save'), kind: 'primary', run: save }],
  });
  submitOnEnter(form, dialog);
}

/* ---------- FinTS ---------- */

/** Connect the FinTS bank with a login and a PIN; the answer says whether the bank wants a TAN before it lets us in. */
export function fintsDialog({ onAnswer }) {
  const form = h('form', { class: 'form', autocomplete: 'off' }, h('p', { class: 'muted', text: t('banks.fints.text') }),
    field({ label: t('banks.fints.login'), name: 'login', required: true, maxlength: 100, autocomplete: 'off', spellcheck: 'false' }),
    passwordField({ label: t('banks.fints.pin'), name: 'pin', required: true, maxlength: 100, autocomplete: 'off' }),
    field({ label: t('banks.fints.medium'), name: 'tanMedium', maxlength: 100, autocomplete: 'off', hint: t('banks.fints.mediumHint') }),
    // the bank is asked and may take a while: the sentence holds its room from the start (hidden until the request runs)
    h('div', { class: 'job-slot' }, notice(t('banks.fints.asking'))));
  const connect = async () => {
    const v = formValues(form);
    const slot = form.querySelector('.job-slot');
    slot.classList.add('on');
    let answer;
    try { answer = await stepped(form, () => api('POST', '/api/bank/fints/connect', { login: v.login, pin: v.pin, tanMedium: v.tanMedium || null }), t('banks.fints.confirm')); }
    finally { slot.classList.remove('on'); }
    if (!answer) return false;
    onAnswer(answer);
  };
  const dialog = openDialog({ title: t('banks.fints.title'), body: form, size: 's',
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('banks.fints.connect'), icon: 'lock', kind: 'primary', run: connect }] });
  submitOnEnter(form, dialog);
}

/** A new PIN for a FinTS bank (after a wrong one, or one changed at the bank). */
export function pinDialog({ connection, onDone }) {
  const form = h('form', { class: 'form', autocomplete: 'off' }, h('p', { class: 'muted', text: t('banks.fints.pinText') }),
    passwordField({ label: t('banks.fints.pin'), name: 'pin', required: true, maxlength: 100, autocomplete: 'off' }));
  const save = async () => {
    const v = formValues(form);
    if (!await stepped(form, () => api('PUT', `/api/bank/connections/${connection.id}/pin`, { pin: v.pin }), t('banks.fints.confirm'))) return false;
    toast(t('banks.fints.pinSaved'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: t('banks.fints.pinTitle'), body: form, size: 's',
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  submitOnEnter(form, dialog);
}

/**
 * The bank wants a TAN. It is the text the bank sent, and either a field for a code, or (an approval in the bank's app) a wait that asks the server on its
 * own, one round trip each time, as often as the bank said. The parked challenge lives on the server, so this works from another device too.
 * `challenge` is { text, medium, decoupled, pollSeconds }; onDone gets the server's last answer when the bank accepted.
 */
export function tanDialog({ id, challenge, onDone }) {
  let current = challenge, timer = 0, closed = false;
  const text = h('p', { class: 'pre', text: '' });
  // the approval in the bank's app: a moving bar and how often the bank was asked
  let tries = 0;
  const wait = progress({ label: t('banks.tan.waiting') });
  wait.set({ note: t('banks.tan.tries', { n: 0 }) });
  const form = h('form', { class: 'form', autocomplete: 'off' }, text,
    field({ label: t('banks.tan.field'), name: 'tan', class: 'input code', inputmode: 'numeric', autocomplete: 'one-time-code', maxlength: 40 }));
  const body = h('div', { class: 'stack' }, form, wait.el);
  const paint = () => {
    text.textContent = current.text + (current.medium ? '\n' + t('banks.tan.medium', { medium: current.medium }) : '');
    form.querySelector('[data-field="tan"]').hidden = current.decoupled;
    wait.el.hidden = !current.decoupled;
  };

  // an answer either ends the dialog (the bank accepted) or carries the bank's next challenge
  function took(answer) {
    if (answer.challenge) { current = answer.challenge; paint(); schedule(); return false; }
    toast(t('banks.tan.done'), { kind: 'ok' });
    onDone(answer);
    return true;
  }
  async function poll() {
    if (closed) return;
    wait.set({ note: t('banks.tan.tries', { n: ++tries }) });
    try { if (took(await api('POST', `/api/bank/connections/${id}/poll`))) dialog.close(); }
    catch (e) {
      if (!(e instanceof ApiError)) throw e;
      toast(errorText(e), { kind: 'danger' });
      dialog.close();
    }
  }
  const schedule = () => { clearTimeout(timer); if (current.decoupled && !closed) timer = setTimeout(poll, Math.max(2, current.pollSeconds || 5) * 1000); };
  const submit = async () => {
    if (current.decoupled) { await poll(); return false; }
    clearErrors(form);
    try { return took(await api('POST', `/api/bank/connections/${id}/tan`, { tan: formValues(form).tan })) ? undefined : false; }
    catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
  };
  const drop = async () => { await api('POST', `/api/bank/connections/${id}/cancel`); onDone(null); };
  const dialog = openDialog({
    title: t('banks.tan.title'), body, size: 's', onClose: () => { closed = true; clearTimeout(timer); },
    actions: [
      { label: t('banks.tan.drop'), kind: 'ghost', side: 'start', run: drop },
      { label: t('common.cancel'), kind: 'ghost' },
      { label: current.decoupled ? t('banks.tan.check') : t('banks.tan.send'), kind: 'primary', run: submit },
    ],
  });
  paint();
  schedule();
  submitOnEnter(form, dialog);
}
