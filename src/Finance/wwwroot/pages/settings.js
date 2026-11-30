/* Einstellungen: the cards of Finanzen (Import aus Datei; what comes in later milestones is named, not faked), then the base's own settings. */
import { t } from '/base/i18n.js';
import { h, icon } from '/base/base.js';
import { appearanceCard, securityCard, devicesCard, historyCard, installationCard, aboutCard } from '/base/account.js';
import { peopleCard } from '/base/people.js';
import { hubCard } from '/base/hub.js';

export function settingsPage(app, me) {
  const admin = me.roles.includes('admin');
  return {
    title: t('settings.title'),
    body: h('div', { class: 'page narrow stack l' },
      h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('settings.sort') }),
        h('div', { class: 'card flush' }, h('ul', { class: 'list' }, [['tag', 'categories'], ['sliders', 'rules'], ['bag', 'merchants'], ['folder', 'collections']].map(([symbol, key]) =>
          h('li', null, h('a', { class: 'row link', href: '#/' + key }, h('span', { class: 'row-lead' }, icon(symbol)),
            h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('settings.' + key) }), h('span', { class: 'row-sub', text: t('settings.' + key + 'Sub') })),
            h('span', { class: 'row-end' }, icon('right')))))))),
      h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('settings.finance') }),
        h('div', { class: 'card flush' }, h('ul', { class: 'list' },
          h('li', null, h('a', { class: 'row link', href: '#/settings/import', onclick: () => { app.importFrom = '#/settings'; } }, h('span', { class: 'row-lead' }, icon('download')),
            h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('settings.import') }), h('span', { class: 'row-sub', text: t('settings.importSub') })),
            h('span', { class: 'row-end' }, icon('right')))),
          h('li', null, h('a', { class: 'row link', href: '#/settings/banks' }, h('span', { class: 'row-lead' }, icon('bank')),
            h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('settings.banks') }), h('span', { class: 'row-sub', text: t('settings.banksSub') })),
            h('span', { class: 'row-end' }, icon('right')))),
          h('li', null, h('a', { class: 'row link', href: '#/settings/data' }, h('span', { class: 'row-lead' }, icon('folder')),
            h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('settings.data') }), h('span', { class: 'row-sub', text: t('settings.dataSub') })),
            h('span', { class: 'row-end' }, icon('right')))),
          h('li', null, h('a', { class: 'row link', href: '#/settings/tax' }, h('span', { class: 'row-lead' }, icon('receipt')),
            h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('settings.tax') }), h('span', { class: 'row-sub', text: t('settings.taxSub') })),
            h('span', { class: 'row-end' }, icon('right')))),
          h('li', null, h('a', { class: 'row link', href: '#/settings/sharing' }, h('span', { class: 'row-lead' }, icon('user')),
            h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('settings.sharing') }), h('span', { class: 'row-sub', text: t('settings.sharingSub') })),
            h('span', { class: 'row-end' }, icon('right'))))))),
      h('section', { class: 'stack' }, h('h2', { class: 'section-title', text: t('settings.general') }),
        appearanceCard(), securityCard(me), devicesCard(), historyCard(),
        admin ? peopleCard(me) : null, admin ? hubCard(me) : null, admin ? installationCard() : null, aboutCard(me))),
  };
}
