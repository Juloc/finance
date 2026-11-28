/* Konten (PAGES.md): no title, the groups as white cards that fold, every account a row with its round mark, its balance and its ⋯; the actions are in the bar. */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, openMenu, openDialog, confirmDialog, field, formValues, emptyState, prefs, toast, errorText } from '/base/base.js';
import { foldCard } from '/base/parts.js';
import { fmtMoney, moneyNode, accountMark, accountLine, accountDialog, balanceDialog, accountMenu, groupName, loadAll } from '/lib.js';

export async function accountsPage(app) {
  const [groups, accounts] = await Promise.all([loadAll('/api/groups'), loadAll('/api/accounts')]);
  const ctx = { groups, accounts, refresh: app.refresh, openImport: app.openImport };
  const fallback = groups.find((g) => g.isDefault) || groups[0];
  // an account whose group is gone is in the default group (the server clears the group of an account when its group is deleted)
  const groupOf = (a) => (groups.some((g) => g.id === a.groupId) ? a.groupId : fallback.id);
  const folded = new Set(prefs.get('accounts.folded', ['hidden']));

  app.bar([
    { label: t('accounts.import'), icon: 'download', kind: 'ghost', run: () => { app.openImport(); return false; } },
    { label: t('accounts.new'), icon: 'plus', kind: 'primary', run: () => { accountDialog({ groups, onDone: app.refresh }); return false; } },
  ]);

  // a sum per currency: without rates nothing is added across currencies, and an account without a figure adds nothing
  const sums = (list) => {
    const byCurrency = new Map();
    for (const a of list) for (const b of a.balances) byCurrency.set(b.currency, (byCurrency.get(b.currency) || 0) + Number(b.amount));
    return [...byCurrency].map(([currency, sum]) => fmtMoney(sum, currency)).join(' · ');
  };

  const row = (a) => {
    const [head, ...others] = a.balances;
    return h('li', null, h('div', { class: 'row' },
      h('a', { class: 'row-link', href: '#/bookings/' + a.id },
        accountMark(a),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: a.name }), h('span', { class: 'row-sub', text: accountLine(a) }))),
      h('span', { class: 'row-end' },
        head ? [moneyNode(head.amount, head.currency, { sign: false }), ...others.map((o) => h('span', { class: 'muted', text: fmtMoney(o.amount, o.currency) }))]
          : h('button', { class: 'btn mini', type: 'button', text: t('accounts.enterBalance'), onclick: () => balanceDialog({ account: a, onDone: app.refresh }) }),
        h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('accounts.more', { name: a.name }), 'aria-haspopup': 'menu', onclick: (e) => openMenu(e.currentTarget, accountMenu(a, ctx)) }, icon('more')))));
  };

  const groupCard = (id, title, list, { menu } = {}) => {
    const total = id === 'hidden' ? '' : sums(list);
    const card = foldCard({
      title, sub: tp('accounts.count', list.length),
      actions: [total ? h('b', { class: 'group-sum', text: total }) : null,
        menu ? h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('accounts.groupMore', { name: title }), 'aria-haspopup': 'menu', onclick: (e) => openMenu(e.currentTarget, menu) }, icon('more')) : null].filter(Boolean),
      body: h('ul', { class: 'list lines' }, list.map(row)),
      open: !folded.has(id),
      onToggle: (open) => {
        if (open) folded.delete(id); else folded.add(id);
        prefs.set('accounts.folded', [...folded]).catch((e) => toast(errorText(e), { kind: 'danger' }));
      },
    });
    if (id === 'hidden') card.el.classList.add('acct-hidden');
    return card.el;
  };

  const groupMenu = (g) => [
    { label: t('group.rename'), icon: 'edit', run: () => groupDialog(g) },
    ...(g.isDefault ? [] : [{ label: t('common.delete'), icon: 'trash', danger: true, run: () => removeGroup(g) }]),
  ];
  function groupDialog(g) {
    const form = h('form', { class: 'form' }, field({ label: t('group.name'), name: 'name', value: g ? g.name : '', maxlength: 60, required: true, autocomplete: 'off' }));
    const dialog = openDialog({
      title: g ? t('group.rename') : t('group.new'), body: form, size: 's',
      actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: async () => { await api(g ? 'PUT' : 'POST', '/api/groups' + (g ? '/' + g.id : ''), formValues(form)); app.refresh(); } }],
    });
    form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  }
  async function removeGroup(g) {
    if (!await confirmDialog({ title: t('group.deleteTitle'), text: t('group.deleteText', { name: groupName(g) }), confirmLabel: t('common.delete'), danger: true })) return;
    try { await api('DELETE', '/api/groups/' + g.id); app.refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  }

  const visible = accounts.filter((a) => a.isActive);
  const hidden = accounts.filter((a) => !a.isActive);
  if (!accounts.length) {
    return { title: '', body: h('div', { class: 'page narrow' }, emptyState({ icon: 'wallet', title: t('accounts.empty.title'), text: t('accounts.empty.text') })) };
  }
  return {
    title: '',
    body: h('div', { class: 'page narrow stack l' },
      groups.map((g) => ({ g, list: visible.filter((a) => groupOf(a) === g.id) })).filter(({ g, list }) => list.length || !g.isDefault)
        .map(({ g, list }) => groupCard(g.id, groupName(g), list, { menu: groupMenu(g) })),
      hidden.length ? groupCard('hidden', t('accounts.hidden'), hidden) : null,
      h('div', null, h('button', { class: 'btn ghost', type: 'button', onclick: () => groupDialog(null) }, icon('plus'), t('group.new')))),
  };
}
