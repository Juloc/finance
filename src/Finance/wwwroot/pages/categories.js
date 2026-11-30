/* Kategorien (PAGES.md "Kategorien", Einstellungen › Ordnen): every root category is a white card that folds, its children soft tiles inside it. A page with its name and
 * the back arrow, a toolbar with search and "Archivierte zeigen", "+ Kategorie" in the bar. The seed is made as the page opens, in the person's language. */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, emptyState, prefs, toast, errorText, ApiError } from '/base/base.js';
import { openActions } from '/feedback.js';
import { foldCard, toolbar } from '/base/parts.js';
import { buildCategories, categoryMark, categoryDialog, askCategory } from '/assign.js';

export async function categoriesPage(app) {
  const cats = buildCategories((await api('GET', '/api/categories')).items);
  const folded = new Set(prefs.get('categories.folded', []));
  let query = '', archived = false;
  const fail = (e) => { if (!(e instanceof ApiError)) throw e; toast(errorText(e), { kind: 'danger' }); };
  const count = (c) => tp('categories.bookings', c.bookings);

  const menu = (c) => {
    const siblings = cats.children(c.parentId || '').length;
    return [
      { label: t('category.edit'), icon: 'edit', run: () => categoryDialog({ cats, category: c, onDone: app.refresh }) },
      ...(!c.parentId || cats.path(c.id).split(' › ').length < 4 ? [{ label: t('category.addChild'), icon: 'plus', run: () => categoryDialog({ cats, parentId: c.id, onDone: app.refresh }) }] : []),
      ...(siblings > 1 ? [{ label: t('category.up'), icon: 'up', run: () => move(c, 'up') }, { label: t('category.down'), icon: 'down', run: () => move(c, 'down') }] : []),
      { label: t('category.merge'), icon: 'arrows', run: () => mergeDialog(c) },
      { label: t(c.archivedAt ? 'category.unarchive' : 'category.archive'), icon: c.archivedAt ? 'eye' : 'eye-off', run: () => archive(c) },
      '-',
      { label: t('common.delete'), icon: 'trash', danger: true, run: () => remove(c) },
    ];
  };
  const move = async (c, direction) => { try { await api('POST', `/api/categories/${c.id}/move`, { direction }); app.refresh(); } catch (e) { fail(e); } };
  const archive = async (c) => {
    try { await api('PUT', '/api/categories/' + c.id, { name: c.name, parentId: c.parentId || null, color: c.color ?? null, icon: c.icon || null, archived: !c.archivedAt }); toast(t(c.archivedAt ? 'category.unarchived' : 'category.archivedDone'), { kind: 'ok' }); app.refresh(); } catch (e) { fail(e); }
  };
  const remove = async (c) => {
    if (c.bookings || c.rules || cats.children(c.id).length) { toast(t('category.inUse', { bookings: c.bookings, rules: c.rules, children: cats.children(c.id).length }), { kind: 'danger' }); return; }
    if (!await confirmDialog({ title: t('category.deleteTitle'), text: t('category.deleteText', { name: c.name }), confirmLabel: t('common.delete'), danger: true })) return;
    try { await api('DELETE', '/api/categories/' + c.id); toast(t('category.deleted'), { kind: 'ok' }); app.refresh(); } catch (e) { fail(e); }
  };
  async function mergeDialog(c) {
    const picked = await askCategory({ cats, allowNone: false, allowNew: false, title: t('category.mergeInto', { name: c.name }) });
    const chosen = picked && picked.value;
    if (!chosen || chosen === c.id) return;
    const target = cats.get(chosen);
    if (!await confirmDialog({ title: t('category.mergeTitle'), text: t('category.mergeText', { from: c.name, to: target.name, bookings: c.bookings, rules: c.rules }), confirmLabel: t('category.merge') })) return;
    try { await api('POST', `/api/categories/${c.id}/merge`, { targetId: chosen }); toast(t('category.merged'), { kind: 'ok' }); app.refresh(); } catch (e) { fail(e); }
  }

  const tile = (c) => h('li', null, h('div', { class: 'row' + (c.archivedAt ? ' archived' : '') },
    categoryMark(cats, c.id), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.name }), h('span', { class: 'row-sub', text: [count(c), c.archivedAt ? t('category.archivedMark') : null].filter(Boolean).join(' · ') })),
    h('span', { class: 'row-end' }, h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('category.more', { name: c.name }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, menu(c)) }, icon('more')))));

  const list = h('div', { class: 'stack l' });
  function paint() {
    const q = query.trim().toLowerCase();
    const visible = (c) => (archived || !c.archivedAt) && (!q || cats.path(c.id).toLowerCase().includes(q));
    const cards = [];
    for (const root of cats.roots) {
      const kids = cats.children(root.id).filter(visible);
      if (!visible(root) && !kids.length) continue;
      const total = cats.subtree(root.id).map((id) => cats.get(id)).reduce((s, c) => s + c.bookings, 0);
      const card = foldCard({
        title: root.name, sub: tp('categories.bookings', total), lead: categoryMark(cats, root.id),
        actions: [h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('category.more', { name: root.name }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, menu(root)) }, icon('more'))],
        body: () => h('ul', { class: 'list pad-x' }, kids.length ? kids.map(tile) : [h('li', null, h('p', { class: 'muted pad', text: t('categories.noChildren') }))]),
        open: !!q || !folded.has(root.id),
        // the base's card calls onToggle once when it is made open: only a real change is written (it was 22 writes on every load)
        onToggle: (open) => { if (open === !folded.has(root.id)) return; if (open) folded.delete(root.id); else folded.add(root.id); prefs.set('categories.folded', [...folded]).catch((e) => toast(errorText(e), { kind: 'danger' })); },
      });
      if (root.archivedAt) card.el.classList.add('acct-hidden');
      cards.push(card.el);
    }
    list.replaceChildren(...(cards.length ? cards : [emptyState({ icon: 'tag', title: t('categories.empty.title'), text: t('categories.empty.text') })]));
  }
  const bar = toolbar({
    label: t('categories.title'),
    search: { label: t('common.search'), placeholder: t('categories.search'), onInput: (v) => { query = v; paint(); } },
    filters: [], menu: () => [{ label: t(archived ? 'categories.hideArchived' : 'categories.showArchived'), icon: archived ? 'eye-off' : 'eye', run: () => { archived = !archived; paint(); } }], menuLabel: t('categories.more'),
  });
  paint();
  app.bar([{ label: t('category.newShort'), icon: 'plus', kind: 'primary', run: () => { categoryDialog({ cats, onDone: app.refresh }); return false; } }]);
  return { title: t('categories.title'), back: '#/settings', body: h('div', { class: 'page narrow stack l' }, bar.el, list) };
}
