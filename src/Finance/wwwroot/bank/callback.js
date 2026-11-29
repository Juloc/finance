/* The page the bank sends the browser back to (ARCHITECTURE 6.1). It is a page of the app itself, so the session cookie arrives. Opening it changes nothing by
 * itself: it reads what the bank sent, removes it from the address bar, and posts it to /api/bank/connect/finish. Then it hands the person to the app's own
 * page, where the accounts of the bank are chosen. The state is not kept in the browser: a session that ended meanwhile means "sign in and connect again". */
import { addMessages, t } from '/base/i18n.js';
import { api, errorText, ApiError } from '/base/base.js';
import { mountAuth, stateCard } from '/base/gate.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';

addMessages('de', de);
addMessages('en', en);

const query = new URLSearchParams(location.search);
const [state, code, error] = [query.get('state'), query.get('code'), query.get('error')];
history.replaceState(null, '', location.pathname);      // the code and the state work once; they do not stay in the history

const home = { label: t('bank.callback.back'), href: '/#/settings/banks' };
const failed = (text) => mountAuth(stateCard({ icon: 'alert', tone: 'danger', title: t('bank.callback.failedTitle'), text, actions: [home] }));

if (!state || !(code || error)) failed(t('err.bank.state_invalid'));
else {
  mountAuth(stateCard({ icon: 'bank', tone: 'run', title: t('bank.callback.working') }));
  api('POST', '/api/bank/connect/finish', code ? { state, code } : { state, error }).then(
    (connection) => location.replace('/#/settings/banks/choose/' + connection.id),
    (e) => failed(e instanceof ApiError && e.code === 'auth.none' ? t('bank.callback.signIn') : errorText(e)));
}
