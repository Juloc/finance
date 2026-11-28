/* Finanzen. The pages of milestone 1 (Konten, Buchungen, Import) come with slice 1e, on the parts of base 0.4.5 (docs/PAGES.md);
 * until then the start page says so, and the settings are the cards of the base. The API under /api is there already. */
import { addMessages, t } from '/base/i18n.js';
import { h, api, pwa, shell, router, emptyState } from '/base/base.js';
import { start } from '/base/auth.js';
import { appearanceCard, securityCard, devicesCard, historyCard, installationCard, aboutCard } from '/base/account.js';
import { peopleCard } from '/base/people.js';
import { hubCard } from '/base/hub.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';

addMessages('de', de);
addMessages('en', en);
pwa();                                  // installable: the service worker, the quiet offline line, "new version"

start({ icon: 'wallet', onSignedIn: run });

function run(me) {
  const frame = shell({
    app: { name: me.app.name, icon: 'wallet' },
    nav: [
      { label: t('nav.start'), icon: 'wallet', href: '#/' },
      { label: t('shell.settings'), icon: 'sliders', href: '#/settings', foot: true },
    ],
    person: { name: me.user },
    menu: [{ label: t('shell.settings'), icon: 'sliders', href: '#/settings' }],
    // somebody who came through the central sign-in is sent on to its sign-out, which ends its own session and tells the other apps
    onSignOut: async () => { const r = await api('POST', '/api/auth/logout'); if (r && r.hubLogoutUrl) location.assign(r.hubLogoutUrl); else location.reload(); },
  });
  document.body.append(frame.el);
  router({ '/': startPage, '/settings': () => settingsPage(me) }, frame);

  function startPage() {
    return {
      title: t('start.title'),
      body: h('div', { class: 'page narrow stack' }, emptyState({ icon: 'wallet', title: t('start.soon.title'), text: t('start.soon.text') })),
    };
  }

  function settingsPage(me) {
    return {
      title: t('settings.title'),
      body: h('div', { class: 'page columns' }, appearanceCard(), securityCard(me), devicesCard(), historyCard(),
        me.roles.includes('admin') ? peopleCard(me) : null, me.roles.includes('admin') ? hubCard(me) : null,
        me.roles.includes('admin') ? installationCard() : null, aboutCard(me)),
    };
  }
}
