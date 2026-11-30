/* Regeln (PAGES.md "Regeln", Einstellungen › Ordnen): the person's rules in the order they apply, each as one sentence with its round mark, a switch and ⋯; what was learned
 * from corrections ("Gelernt") and from confirmed transfers ("Umbuchungs-Gedächtnis") in folded cards of the same tiles. "+ Regel" and "Erneut anwenden" in the bar. */
import { t, tp, fmtNumber, fmtDay } from '/base/i18n.js';
import { h, icon, api, openMenu, openDialog, confirmDialog, switchField, emptyState, toast, errorText, ApiError } from '/base/base.js';
import { foldCard, toolbar, avatar } from '/base/parts.js';
import { fmtMoney, loadAll } from '/lib.js';
import { loadCategories, loadMerchants, categoryMark } from '/assign.js';
import { ruleSentence, ruleDialog } from '/rule-dialog.js';

export async function rulesPage(app) {
  const [cats, merchants, { items: rules }, { items: memory }, accounts] = await Promise.all([loadCategories(), loadMerchants(), api('GET', '/api/rules'), api('GET', '/api/transfers/rules'), loadAll('/api/accounts')]);
  const ctx = { cats, merchants };
  const accountName = (id) => (accounts.find((a) => a.id === id) || { name: '?' }).name;
  const own = rules.filter((r) => r.origin === 'own');
  const learned = rules.filter((r) => r.origin === 'learned');
  let query = '', showOff = false;
  const fail = (e) => { if (!(e instanceof ApiError)) throw e; toast(errorText(e), { kind: 'danger' }); };

  const mark = (r) => (r.markTransfer && !r.categoryId ? avatar({ name: t('rule.target.transfer'), icon: 'arrows', cat: 4 }) : categoryMark(cats, r.categoryId));
  const move = async (r, direction) => { try { await api('POST', `/api/rules/${r.id}/move`, { direction }); app.refresh(); } catch (e) { fail(e); } };
  const remove = async (r) => {
    if (!await confirmDialog({ title: t('rule.deleteTitle'), text: t('rule.deleteText'), confirmLabel: t('common.delete'), danger: true })) return;
    try { await api('DELETE', '/api/rules/' + r.id); toast(t('rule.deleted'), { kind: 'ok' }); app.refresh(); } catch (e) { fail(e); }
  };
  const toggle = async (r, on) => {
    try {
      await api('PUT', '/api/rules/' + r.id, { isEnabled: on, matchField: r.matchField, matchMode: r.matchMode, pattern: r.pattern, merchantId: r.merchantId || null, direction: r.direction, minAmount: r.minAmount ?? null, maxAmount: r.maxAmount ?? null, mcc: r.mcc || null,
        categoryId: r.categoryId || null, markTransfer: r.markTransfer, stop: r.stop });
      r.isEnabled = on;
    } catch (e) { fail(e); app.refresh(); }
  };

  /** "passt auf 128 Buchungen" is filled in when the tile comes into view: one preview per rule, not all at once. */
  const seen = typeof IntersectionObserver === 'undefined' ? null : new IntersectionObserver((entries) => {
    for (const e of entries) {
      if (!e.isIntersecting) continue;
      seen.unobserve(e.target);
      const r = e.target._rule;
      api('POST', '/api/rules/preview', { matchField: r.matchField === 'counterparty_norm' ? 'counterparty_norm' : r.matchField, matchMode: r.matchMode, pattern: r.pattern, merchantId: r.merchantId || null, direction: r.direction, minAmount: r.minAmount ?? null, maxAmount: r.maxAmount ?? null, mcc: r.mcc || null,
        categoryId: r.categoryId || null, markTransfer: r.markTransfer, stop: r.stop, iban: undefined })
        .then((p) => { e.target.querySelector('.rule-count').textContent = t('rule.matches', { n: fmtNumber(p.matches) }); }).catch(() => {});
    }
  });

  const ownTile = (r, index) => {
    const li = h('li', null, h('div', { class: 'row wrap rule-row' + (r.isEnabled ? '' : ' off') },
      mark(r),
      h('span', { class: 'row-main' }, h('span', { class: 'row-title wrap', text: ruleSentence(r, ctx) }),
        h('span', { class: 'row-sub' }, h('span', { class: 'rule-count', text: r.matchField === 'iban' ? '' : t('rule.matches.wait') }), r.stop ? null : ' · ' + t('rule.thenMore'))),
      h('span', { class: 'row-end' },
        switchField({ label: t('rule.enabled'), name: 'on', checked: r.isEnabled, onchange: (e) => toggle(r, e.target.checked) }),
        h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('rule.more'), 'aria-haspopup': 'menu', onclick: (e) => openMenu(e.currentTarget, [
          { label: t('common.edit'), icon: 'edit', run: () => ruleDialog({ rule: r, cats, merchants, onDone: app.refresh }) },
          ...(index > 0 ? [{ label: t('category.up'), icon: 'up', run: () => move(r, 'up') }] : []),
          ...(index < own.length - 1 ? [{ label: t('category.down'), icon: 'down', run: () => move(r, 'down') }] : []),
          '-', { label: t('common.delete'), icon: 'trash', danger: true, run: () => remove(r) }]) }, icon('more')))));
    li._rule = r; li.querySelector('.rule-row')._rule = r;
    if (seen && r.matchField !== 'iban') seen.observe(li.querySelector('.rule-row'));
    return li;
  };
  const learnedTile = (r) => h('li', null, h('div', { class: 'row wrap' }, categoryMark(cats, r.categoryId),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title wrap', text: r.matchField === 'merchant' ? `${(merchants.get(r.merchantId) || { name: '?' }).name} (${t('rule.dir.' + r.direction)}) → ${cats.name(r.categoryId)}` : `${r.pattern} (${t('rule.dir.' + r.direction)}) → ${cats.name(r.categoryId)}` })),
    h('span', { class: 'row-end' }, h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('common.delete'), onclick: () => remove(r) }, icon('trash')))));
  const memoryTile = (m) => h('li', null, h('div', { class: 'row wrap' }, avatar({ name: '', icon: 'arrows', cat: 4 }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title wrap', text: t('memory.line', { account: accountName(m.accountId), counterparty: m.counterpartyNorm, dir: t('rule.dir.' + m.direction), target: m.targetAccountId ? accountName(m.targetAccountId) : t('memory.nowhere') }) })),
    h('span', { class: 'row-end' }, h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('common.delete'), onclick: async () => { try { await api('DELETE', '/api/transfers/rules/' + m.id); app.refresh(); } catch (e) { fail(e); } } }, icon('trash')))));

  const mine = h('div', { class: 'stack s' });
  function paint() {
    const q = query.trim().toLowerCase();
    const shown = own.filter((r) => (showOff || r.isEnabled) && (!q || ruleSentence(r, ctx).toLowerCase().includes(q)));
    mine.replaceChildren(shown.length
      ? h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('rules.mine') }), h('ul', { class: 'list pad-x pad-b' }, shown.map((r) => ownTile(r, own.indexOf(r)))))
      : emptyState({ icon: 'sliders', title: t('rules.empty.title'), text: t('rules.empty.text'), action: { label: t('rule.newShort'), icon: 'plus', run: () => ruleDialog({ cats, merchants, onDone: app.refresh }) } }));
  }
  const bar = toolbar({
    label: t('rules.title'),
    search: { label: t('common.search'), placeholder: t('rules.search'), onInput: (v) => { query = v; paint(); } },
    filters: [], menu: () => [{ label: t(showOff ? 'rules.hideOff' : 'rules.showOff'), icon: showOff ? 'eye-off' : 'eye', run: () => { showOff = !showOff; paint(); } }], menuLabel: t('rules.more'),
  });
  paint();

  async function reapply() {
    const dry = await api('POST', '/api/rules/reapply', { dryRun: true });
    const body = h('div', { class: 'stack' },
      h('p', { text: t('reapply.summary', { changes: fmtNumber(dry.changes), protected: fmtNumber(dry.protected) }) }),
      dry.protected ? h('p', { class: 'muted', text: t('reapply.protected') }) : null,
      dry.examples.length ? h('ul', { class: 'list' }, dry.examples.map((x) => h('li', null, h('div', { class: 'row wrap' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: x.counterparty || '—' }),
        h('span', { class: 'row-sub', text: `${x.day ? fmtDay(x.day) + ' · ' : ''}${x.before ? cats.name(x.before) : t('category.none')} → ${x.after ? cats.name(x.after) : t('category.none')}` })), h('span', { class: 'row-end', text: fmtMoney(x.amount, x.currency) }))))) : null);
    openDialog({ title: t('reapply.title'), body, size: 'm', actions: [{ label: t('common.cancel'), kind: 'ghost' }, ...(dry.changes ? [{ label: t('reapply.apply'), kind: 'primary', run: async () => { const r = await api('POST', '/api/rules/reapply', { dryRun: false }); toast(t('reapply.done', { n: fmtNumber(r.changes) }), { kind: 'ok' }); app.refresh(); } }] : [])] });
  }
  app.bar([
    { label: t('rules.reapply'), icon: 'refresh', kind: 'ghost', run: () => { reapply().catch(fail); return false; } },
    { label: t('rule.newShort'), icon: 'plus', kind: 'primary', run: () => { ruleDialog({ cats, merchants, onDone: app.refresh }); return false; } },
  ]);

  return {
    title: t('rules.title'), back: '#/settings',
    body: h('div', { class: 'page narrow stack l' }, bar.el, mine,
      learned.length ? foldCard({ title: t('rules.learned'), sub: tp('rules.count', learned.length), body: () => h('ul', { class: 'list pad-x pad-b' }, learned.map(learnedTile)) }).el : null,
      memory.length ? foldCard({ title: t('rules.memory'), sub: tp('rules.count', memory.length), body: () => h('ul', { class: 'list pad-x pad-b' }, memory.map(memoryTile)) }).el : null),
  };
}
