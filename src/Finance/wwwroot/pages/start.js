/* Start (PAGES.md, "The menu of the whole app"): the overview. Until the overview of milestone 6 exists it says what waits for the person: the categories to check and the
 * transfers that are offered, each a line that leads to it; when nothing waits it says so. */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, emptyState } from '/base/base.js';

export async function startPage() {
  const [unchecked, offers] = await Promise.all([api('GET', '/api/bookings?unconfirmed=true&limit=200'), api('GET', '/api/transfers/candidates')]);
  const more = unchecked.next ? '+' : '';
  const row = (symbol, title, sub, href) => h('li', null, h('a', { class: 'row link', href }, h('span', { class: 'row-lead' }, icon(symbol)), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: title }), h('span', { class: 'row-sub', text: sub })), h('span', { class: 'row-end' }, icon('right'))));
  const waiting = [
    unchecked.items.length ? row('tag', t('start.check'), `${unchecked.items.length}${more} · ${t('start.checkSub')}`, '#/bookings/review') : null,
    offers.items.length ? row('arrows', t('start.offers'), tp('offers.card', offers.items.length), '#/bookings/transfers') : null,
  ].filter(Boolean);
  return {
    title: '', body: h('div', { class: 'page narrow stack l' },
      waiting.length ? h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('start.waiting') }), h('div', { class: 'card flush' }, h('ul', { class: 'list' }, waiting)))
        : emptyState({ icon: 'check-circle', title: t('start.allDone.title'), text: t('start.allDone.text') }),
      h('section', { class: 'stack s' }, h('div', { class: 'card flush' }, h('ul', { class: 'list' },
        row('wallet', t('nav.accounts'), t('start.accountsSub'), '#/accounts'), row('list', t('nav.bookings'), t('start.bookingsSub'), '#/bookings'))))),
  };
}
