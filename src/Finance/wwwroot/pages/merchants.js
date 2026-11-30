/* Händler (PAGES.md "Händler", Einstellungen › Ordnen): a white card of tiles, each with the round picture (the person's own or the fetched logo, else the category's symbol on
 * its colour, else the initial), the name, "3 Schreibweisen · Lebensmittel" and the number of bookings. A folded card "Häufige Empfänger ohne Händler" starts a new person. */
import { t, tp, fmtNumber } from '/base/i18n.js';
import { h, icon, api, emptyState } from '/base/base.js';
import { foldCard, toolbar } from '/base/parts.js';
import { loadCategories, merchantMark } from '/assign.js';
import { merchantDialog } from '/merchant-dialog.js';

export async function merchantsPage(app) {
  const [cats, { items }, common] = await Promise.all([loadCategories(), api('GET', '/api/merchants'), api('GET', '/api/merchants/proposals')]);
  let query = '';
  const open = (m) => merchantDialog({ cats, merchantId: m.id, title: m.name, onDone: app.refresh });
  const tile = (m) => h('li', null, h('button', { class: 'row row-button', type: 'button', onclick: () => open(m) },
    merchantMark(m, cats, m.categoryId),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: m.name }), h('span', { class: 'row-sub', text: [tp('merchants.spellings', m.spellings), m.categoryId ? cats.name(m.categoryId) : null].filter(Boolean).join(' · ') })),
    h('span', { class: 'row-end', text: fmtNumber(m.bookings) })));
  const list = h('div', { class: 'stack l' });
  function paint() {
    const q = query.trim().toLowerCase();
    const shown = items.filter((m) => !q || m.name.toLowerCase().includes(q));
    list.replaceChildren(shown.length
      ? h('section', { class: 'panel' }, h('ul', { class: 'list pad-x pad-b pad-t' }, shown.map(tile)))
      : emptyState({ icon: 'bag', title: t('merchants.empty.title'), text: t('merchants.empty.text'), action: { label: t('merchants.newShort'), icon: 'plus', run: () => merchantDialog({ cats, merchantId: null, onDone: app.refresh }) } }));
  }
  const bar = toolbar({ label: t('merchants.title'), search: { label: t('common.search'), placeholder: t('merchants.search'), onInput: (v) => { query = v; paint(); } }, filters: [] });
  paint();
  app.bar([{ label: t('merchants.newShort'), icon: 'plus', kind: 'primary', run: () => { merchantDialog({ cats, merchantId: null, onDone: app.refresh }); return false; } }]);
  const commonCard = common.items.length ? foldCard({
    title: t('merchants.common'), sub: tp('merchants.commonCount', common.items.length),
    body: () => h('ul', { class: 'list pad-x pad-b' }, common.items.map((c) => h('li', null, h('div', { class: 'row wrap' }, merchantMark({ name: c.example }, cats, null),
      h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.example }), h('span', { class: 'row-sub', text: tp('merchants.bookings', c.count) })),
      h('span', { class: 'row-end' }, h('button', { class: 'btn mini', type: 'button', onclick: () => merchantDialog({ cats, merchantId: null, spelling: c.example, onDone: app.refresh }) }, t('merchants.create'))))))),
  }).el : null;
  return { title: t('merchants.title'), back: '#/settings', body: h('div', { class: 'page narrow stack l' }, bar.el, commonCard, list) };
}
