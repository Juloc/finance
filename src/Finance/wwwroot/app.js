/* Finanzen: the frame, the routes and what the pages share. The pages are in pages/ (PAGES.md); the parts they are made of come from the base (CODE-07). */
import { addMessages, t } from '/base/i18n.js';
import { api, pwa, shell, router, actionBar } from '/base/base.js';
import { start } from '/base/auth.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';
import { accountsPage } from '/pages/accounts.js';
import { bookingsPage } from '/pages/bookings.js';
import { importPage } from '/pages/import.js';
import { settingsPage } from '/pages/settings.js';
import { banksPage } from '/pages/banks.js';
import { startPage } from '/pages/start.js';
import { categoriesPage } from '/pages/categories.js';
import { rulesPage } from '/pages/rules.js';
import { merchantsPage } from '/pages/merchants.js';
import { collectionsPage, collectionPage } from '/pages/collections.js';
import { contractsPage } from '/pages/contracts.js';
import { budgetsPage } from '/pages/budgets.js';
import { wealthPage } from '/pages/wealth.js';
import { analysisPage } from '/pages/analysis.js';
import { forecastPage } from '/pages/forecast.js';
import { sharingPage } from '/share-ui.js';
import { dataPage } from '/pages/data.js';
import { taxPage, taxPrintPage } from '/pages/tax.js';
import { taxSettingsPage } from '/pages/taxsettings.js';
import { taxState } from '/plan.js';
import { sayUnhandled } from '/feedback.js';

addMessages('de', de);
addMessages('en', en);
sayUnhandled();                         // a promise nobody caught is said aloud (STOPGAP for base 0.5.2)
pwa();                                  // installable: the service worker, the quiet offline line, "new version"

start({ icon: 'wallet', onSignedIn: run });

async function run(me) {
  // the tax assistant's switch decides whether Analyse has a third place (a failure is the same as off: the rest of the app does not wait for it)
  Object.assign(taxState, await api('GET', '/api/tax/settings').catch(() => ({ enabled: false, years: [] })));
  const frame = shell({
    app: { name: me.app.name, icon: 'wallet' },
    nav: [
      { label: t('nav.start'), icon: 'home', href: '#/' },
      { label: t('nav.accounts'), icon: 'wallet', href: '#/accounts' },
      { label: t('nav.bookings'), icon: 'list', href: '#/bookings' },
      { label: t('nav.plan'), icon: 'chart', href: '#/contracts' },
      { label: t('nav.wealth'), icon: 'coins', href: '#/wealth' },
      { label: t('nav.analysis'), icon: 'activity', href: '#/analysis' },
      { label: t('shell.settings'), icon: 'sliders', href: '#/settings', foot: true },
    ],
    person: { name: me.user },
    menu: [{ label: t('shell.settings'), icon: 'sliders', href: '#/settings' }],
    // somebody who came through the central sign-in is sent on to its sign-out, which ends its own session and tells the other apps
    onSignOut: async () => { const r = await api('POST', '/api/auth/logout'); if (r && r.hubLogoutUrl) location.assign(r.hubLogoutUrl); else location.reload(); },
  });
  document.body.append(frame.el);
  // Kategorien, Regeln, Händler and Sammlungen are reached from Einstellungen (PAGES.md); the shell marks the place whose address starts the path, which for them would be Start
  const showInShell = frame.show;
  frame.show = (view, path) => {
    showInShell(view, path);
    // the pages of Planung are one place whose address is the first of them
    const place = ['/categories', '/rules', '/merchants', '/collections'].some((p) => path === p || path.startsWith(p + '/')) ? '#/settings' : path === '/budgets' || path.startsWith('/budgets/') || path === '/forecast' || path.startsWith('/forecast/') ? '#/contracts' : path === '/tax' || path.startsWith('/tax/') ? '#/analysis' : null;
    if (place) for (const a of frame.el.querySelectorAll('[data-nav]')) { if (a.dataset.nav === place) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); }
  };

  // what every page gets: the bar at the bottom (a page makes it anew each time it is drawn, and it goes when the page changes), a way to draw the page again,
  // and the way into the import, which remembers where the person came from so "übernehmen" leads back there
  let bar = null;
  const app = {
    importFrom: null,
    refresh: () => pages.refresh(),
    bar(actions) { bar?.close(); bar = actions.length ? actionBar({ actions }) : null; },
    openImport(accountId) { app.importFrom = location.hash || '#/'; location.hash = '#/settings/import' + (accountId ? '/' + accountId : ''); },
  };
  addEventListener('hashchange', () => { bar?.close(); bar = null; });
  const pages = router({
    '/': () => startPage(app),
    '/accounts': () => accountsPage(app),
    '/bookings': () => bookingsPage(app, {}),
    '/bookings/review': () => bookingsPage(app, { review: true }),
    '/bookings/transfers': () => bookingsPage(app, { offers: true }),
    '/bookings/f/:filter': (p) => bookingsPage(app, p),
    '/bookings/:accountId': (p) => bookingsPage(app, p),
    '/categories': () => categoriesPage(app),
    '/rules': () => rulesPage(app),
    '/merchants': () => merchantsPage(app),
    '/collections': () => collectionsPage(app),
    '/collections/:id': (p) => collectionPage(app, p),
    '/contracts': () => contractsPage(app),
    '/contracts/:id': (p) => contractsPage(app, p),
    '/wealth': () => wealthPage(app),
    '/forecast': () => forecastPage(app, {}),
    '/forecast/:q': (p) => forecastPage(app, p),
    '/tax': () => taxPage(app, {}),
    '/tax/:year': (p) => taxPage(app, p),
    '/tax/:year/print': (p) => taxPrintPage(app, p),
    '/analysis': () => analysisPage(app, {}),
    '/analysis/:q': (p) => analysisPage(app, p),
    '/budgets': () => budgetsPage(app),
    '/budgets/:id': (p) => budgetsPage(app, p),
    '/settings': () => settingsPage(app, me),
    '/settings/sharing': () => sharingPage(app),
    '/settings/banks': () => banksPage(app),
    '/settings/banks/choose/:chooseId': (p) => banksPage(app, p),
    '/settings/data': () => dataPage(app),
    '/settings/tax': () => taxSettingsPage(app),
    '/settings/import': () => importPage(app, {}),
    '/settings/import/:accountId': (p) => importPage(app, p),
  }, frame);
}
