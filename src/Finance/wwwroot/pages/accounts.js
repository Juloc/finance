/* Konten (PAGES.md): no title, the groups as white cards that fold, every account a row with its round mark, its balance and its ⋯; the actions are in the bar. */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, busy, openDialog, confirmDialog, field, formValues, emptyState, prefs, toast, errorText } from '/base/base.js';
import { openActions } from '/feedback.js';
import { foldCard } from '/base/parts.js';
import { loadConnections, bankOfAccounts, bankNote, refreshNow } from '/bank/state.js';
import { fmtMoney, totalNote, moneyNode, accountMark, accountLine, accountDialog, balanceDialog, accountMenu, groupName, loadAll, loadAccounts } from '/lib.js';
import { shareDialog, invitationsCard, receivedCard } from '/share-ui.js';

export async function accountsPage(app) {
  const [groups, { items: accounts, shared }, connections, totals, invites] = await Promise.all([loadAll('/api/groups'), loadAccounts(), loadConnections(), api('GET', '/api/accounts/totals'), api('GET', '/api/shares/incoming')]);
  const totalOf = new Map(totals.groups.map((g) => [g.groupId, g.total]));
  const banks = bankOfAccounts(connections);
  const ctx = { groups, accounts, refresh: app.refresh, openImport: app.openImport, bankOf: (a) => banks.get(a.id), bankRefresh: (a) => refreshNow(a, app.refresh), rowRefresh: true, share: (a) => shareDialog({ account: a, onDone: app.refresh }) };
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
    const { updated, warning } = bankNote(banks.get(a.id));
    return h('li', null, h('div', { class: 'row' },
      h('a', { class: 'row-link', href: '#/bookings/' + a.id },
        accountMark(a),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: a.name }), h('span', { class: 'row-sub', text: [accountLine(a), updated].filter(Boolean).join(' · ') }), warning)),
      h('span', { class: 'row-end' },
        head ? [moneyNode(head.amount, head.currency, { sign: false }), ...others.map((o) => h('span', { class: 'muted', text: fmtMoney(o.amount, o.currency) }))]
          : h('button', { class: 'btn mini', type: 'button', text: t('accounts.enterBalance'), onclick: () => balanceDialog({ account: a, onDone: app.refresh }) }),
        banks.has(a.id) ? h('button', { class: 'btn ghost icon-only row-refresh', type: 'button', 'aria-label': t('banks.refreshOf', { name: a.name }), title: t('banks.refreshAccount'), onclick: (e) => busy(e.currentTarget, ctx.bankRefresh(a)) }, icon('refresh')) : null,
        h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('accounts.more', { name: a.name }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, accountMenu(a, ctx)) }, icon('more')))));
  };

  const groupCard = (id, title, list, { menu } = {}) => {
    // more than one currency in a group: the sum in the report currency (at today's rates) with the words for what it leaves out; the figures per currency stay in the tip
    const own = id === 'hidden' ? '' : sums(list);
    const converted = id !== 'hidden' && own.includes(' · ') ? totalOf.get(id === fallback.id ? null : id) || totalOf.get(id) : null;
    const total = converted ? '≈ ' + fmtMoney(converted.amount, converted.currency) : own;
    const card = foldCard({
      title, sub: [tp('accounts.count', list.length), totalNote(converted)].filter(Boolean).join(' · '),
      actions: [total ? h('b', { class: 'group-sum', title: own, text: total }) : null,
        menu ? h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('accounts.groupMore', { name: title }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, menu) }, icon('more')) : null].filter(Boolean),
      body: h('ul', { class: 'list lines' }, list.map(row)),
      open: !folded.has(id),
      onToggle: (open) => {
        if (open === !folded.has(id)) return;          // the card calls this once when it is made open: only a real change is written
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
      actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: async () => { await api(g ? 'PUT' : 'POST', '/api/groups' + (g ? '/' + g.id : ''), formValues(form)); toast(t('group.saved'), { kind: 'ok' }); app.refresh(); } }],
    });
    form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  }
  async function removeGroup(g) {
    if (!await confirmDialog({ title: t('group.deleteTitle'), text: t('group.deleteText', { name: groupName(g) }), confirmLabel: t('common.delete'), danger: true })) return;
    await api('DELETE', '/api/groups/' + g.id);
    toast(t('group.deleted'), { kind: 'ok' });
    app.refresh();
  }

  const visible = accounts.filter((a) => a.isActive);
  const hidden = accounts.filter((a) => !a.isActive);
  // what other people shared with the person stands apart from their own accounts and is counted in none of their figures (ARCHITECTURE 17.2)
  const invitations = invitationsCard(invites.items, { onDone: app.refresh });
  const received = receivedCard(shared, { accountMark, accountLine, moneyNode });
  const sharing = [invitations, received].filter(Boolean);
  if (!accounts.length && !sharing.length) {
    return { title: '', body: h('div', { class: 'page narrow' }, emptyState({ icon: 'wallet', title: t('accounts.empty.title'), text: t('accounts.empty.text') })) };
  }
  return {
    title: '',
    body: h('div', { class: 'page narrow stack l' },
      invitations,
      groups.map((g) => ({ g, list: visible.filter((a) => groupOf(a) === g.id) })).filter(({ g, list }) => list.length || !g.isDefault)
        .map(({ g, list }) => groupCard(g.id, groupName(g), list, { menu: groupMenu(g) })),
      hidden.length ? groupCard('hidden', t('accounts.hidden'), hidden) : null,
      received,
      h('div', null, h('button', { class: 'btn ghost', type: 'button', onclick: () => groupDialog(null) }, icon('plus'), t('group.new')))),
  };
}
