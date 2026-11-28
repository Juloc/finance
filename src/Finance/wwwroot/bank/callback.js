/* The page the bank sends the browser back to (ARCHITECTURE 6.1). PROVISIONAL: the bank parts of Einstellungen are designed with the owner later; this is the
 * smallest page that works, made of the base's own cards and fields only. It changes nothing by being opened: it reads what the bank sent, removes it from the
 * address bar, and posts it to /api/bank/connect/finish, where the session cookie arrives because the browser is on the app's own address. Then the person
 * chooses what happens to each account of the bank. The state is not kept in the browser: a session that ended meanwhile means "sign in and connect again". */
import { addMessages, t } from '/base/i18n.js';
import { api, errorText, field, h, submit, ApiError } from '/base/base.js';
import { mountAuth, stateCard } from '/base/gate.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';

addMessages('de', de);
addMessages('en', en);

const query = new URLSearchParams(location.search);
const [state, code, error] = [query.get('state'), query.get('code'), query.get('error')];
history.replaceState(null, '', location.pathname);      // the code and the state work once; they do not stay in the history

const show = (card) => mountAuth(card);
const home = { label: t('bank.callback.back'), href: '/' };
const failed = (text) => show(stateCard({ icon: 'alert', tone: 'danger', title: t('bank.callback.failedTitle'), text, actions: [home] }));

if (!state || !(code || error)) failed(t('err.bank.state_invalid'));
else {
  show(stateCard({ icon: 'bank', tone: 'run', title: t('bank.callback.working') }));
  api('POST', '/api/bank/connect/finish', code ? { state, code } : { state, error }).then(choose, (e) =>
    failed(e instanceof ApiError && e.code === 'auth.none' ? t('bank.callback.signIn') : errorText(e)));
}

/** One choice per account of the bank: a new account here, or not this one. (An account of one's own is chosen over the API for now.) */
function choose(connection) {
  const accounts = connection.accounts;
  if (!accounts.length) return show(stateCard({ icon: 'bank', tone: 'ok', title: t('bank.callback.noAccounts'), actions: [home] }));
  const form = h('form', { class: 'stack' },
    h('h1', { class: 'auth-title', text: t('bank.callback.chooseTitle', { bank: connection.institution }) }),
    ...accounts.map((a) => field({
      label: a.displayName + (a.ibanLast4 ? ' …' + a.ibanLast4 : ''), name: a.id, type: 'select',
      value: a.currency ? 'new' : 'skip',
      options: [['new', t('bank.callback.new')], ['skip', t('bank.callback.skip')]],
    })),
    h('button', { class: 'btn', type: 'submit', text: t('bank.callback.save') }));
  submit(form, async (values) => {
    await api('PUT', `/api/bank/connections/${connection.id}/accounts`, { accounts: accounts.map((a) => ({ bankAccountId: a.id, choice: values[a.id] })) });
    location.assign('/');
  });
  show(h('div', { class: 'auth-card' }, form));
}
