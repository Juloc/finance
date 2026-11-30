/* Sharing an account with another person of the installation (PAGES.md "Teilen", ARCHITECTURE 17): the dialog of an account, the cards on Konten and in Einstellungen, and what
 * Buchungen of a shared account needs (the owner's categories and the merchants of its bookings). Nothing here reads a row of somebody else except through /api/shares and the
 * shared parts of /api/accounts and /api/bookings: the server answers with the columns a guest may see and no others. */
import { t } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, formValues, clearErrors, showErrors, busy, skeleton, toast, errorText, ApiError } from '/base/base.js';
import { failure } from '/feedback.js';
import { chips, avatar } from '/base/parts.js';
import { withStepUp } from '/base/account.js';
import { buildCategories } from '/assign.js';

export const modeWords = (mode) => t('share.mode.' + mode);

const MODES = () => [{ value: 'viewer', label: t('share.mode.viewer') }, { value: 'editor', label: t('share.mode.editor') }];

/** An action of the sharing: its button shows it works, a failure is a toast with the reason (and returns undefined). */
async function guard(fn, button) {
  try { return await (button ? busy(button, fn()) : fn()); } catch (e) { if (!(e instanceof ApiError)) throw e; toast(errorText(e), { kind: 'danger' }); return undefined; }
}

/** "Teilen …": who has the account, their rights, taking back, and inviting a person by the exact sign-in name (asks for the second factor first, AUTH-15). */
export function shareDialog({ account, onDone }) {
  // the dialog opens at once with a skeleton; the people it is shared with are read meanwhile, and a failure says why with a retry
  let items = [];
  const body = h('div', { class: 'stack' }, skeleton(4));
  const read = async () => { items = (await api('GET', `/api/accounts/${account.id}/shares`)).items; };
  const reload = async () => { await read(); paint(); onDone && onDone(); };
  const load = async () => {
    body.replaceChildren(skeleton(4));
    try { await read(); paint(); } catch (e) { body.replaceChildren(failure(e, load)); }
  };

  // a chip that was pressed and did not take (the server said no, or the person did not confirm) goes back to the right it had, visibly
  const setMode = async (s, mode) => {
    const done = await guard(async () => {
      // lowering is free; giving the right to change asks again, and a person who cancels leaves it as it was
      const answer = await withStepUp(() => api('PUT', `/api/accounts/${account.id}/shares/${s.personId}`, { mode }), { purpose: 'share' });
      if (answer === undefined && mode === 'editor') return false;
      await reload();
      return true;
    });
    if (!done) paint();
  };
  const remove = async (s, button) => {
    if (!await confirmDialog({ title: t('share.removeTitle'), text: t('share.removeText', { person: s.person }), confirmLabel: t('share.remove'), danger: true })) return;
    await guard(async () => { await api('DELETE', `/api/accounts/${account.id}/shares/${s.personId}`); toast(t('share.removed'), { kind: 'ok' }); await reload(); }, button);
  };
  const row = (s) => h('li', { class: 'stack s' }, h('div', { class: 'row share-row' }, avatar({ name: s.person }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: s.person }), s.state === 'invited' ? h('span', { class: 'row-sub', text: t('share.invitedState') }) : null),
    h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('share.removeOf', { person: s.person }), onclick: (e) => remove(s, e.currentTarget) }, icon('trash'))),
    chips({ label: t('share.rights'), items: MODES(), value: s.mode, onchange: (mode) => setMode(s, mode) }));

  const form = h('form', { class: 'form' }, field({ label: t('share.person'), name: 'person', maxlength: 100, autocomplete: 'off', required: true, hint: t('share.personHint') }));
  let mode = 'viewer';
  const pick = chips({ label: t('share.rights'), items: MODES(), value: mode, onchange: (v) => { mode = v; } });
  const invite = async () => {
    clearErrors(form);
    const v = formValues(form);
    if (!v.person) return;
    try {
      const done = await withStepUp(() => api('POST', `/api/accounts/${account.id}/shares`, { person: v.person, mode }), { purpose: 'share' });
      if (done === undefined) return;
      form.reset(); toast(t('share.sent'), { kind: 'ok' }); await reload();
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      if (e.code === 'share.person_unknown') showErrors(form, { ...e, fields: { person: e.code } }); else toast(errorText(e), { kind: 'danger' });
    }
  };
  form.addEventListener('submit', (e) => { e.preventDefault(); invite(); });
  function paint() {
    body.replaceChildren(
      h('div', { class: 'row' }, h('span', { class: 'row-lead' }, icon('user')), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: account.name }), h('span', { class: 'row-sub', text: t('share.with') }))),
      items.length ? h('ul', { class: 'list stack' }, items.map(row)) : h('p', { class: 'muted', text: t('share.none') }),
      h('p', { class: 'muted', text: t('share.editNote') }),
      h('h3', { class: 'section-title', text: t('share.invite') }), form, pick);
  }
  openDialog({ title: t('menu.share'), body, size: 's', actions: [{ label: t('common.close'), kind: 'ghost' }, { label: t('share.send'), icon: 'plus', kind: 'primary', run: async () => { await invite(); return false; } }] });
  load();
}

/** The open invitations as a card (Konten and Einstellungen): who invites, to which account, with what rights, and the two answers. */
export function invitationsCard(invites, { onDone }) {
  if (!invites.length) return null;
  // the yes names the mode the card showed; one the owner changed meanwhile is refused, and the card is read again so the new mode is what the person answers
  const answer = async (i, accept, button) => {
    const done = await guard(async () => {
      if (accept) await api('POST', `/api/shares/${i.accountId}/accept`, { mode: i.mode }); else await api('DELETE', `/api/shares/${i.accountId}/mine`);
      toast(t(accept ? 'share.accepted' : 'share.declined'), { kind: 'ok' });
      return true;
    }, button);
    onDone();
    return done;
  };
  return h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('share.invitations') }),
    h('ul', { class: 'list pad-x pad-b stack' }, invites.map((i) => h('li', { class: 'stack s' },
      h('div', { class: 'row' }, avatar({ name: i.owner }), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('share.invitesYou', { owner: i.owner, account: i.account, mode: modeWords(i.mode) }) }))),
      h('div', { class: 'bk-actions' },
        h('button', { class: 'btn mini primary', type: 'button', onclick: (e) => answer(i, true, e.currentTarget) }, t('share.accept')),
        h('button', { class: 'btn mini', type: 'button', onclick: (e) => answer(i, false, e.currentTarget) }, t('share.decline')))))));
}

/** "Geteilt mit mir" on Konten: the accounts as rows, with whose they are and what the person may do; they are counted in none of the person's own figures. */
export function receivedCard(shared, { accountMark, accountLine, moneyNode }) {
  if (!shared.length) return null;
  return h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('share.withMe') }),
    h('ul', { class: 'list pad-x pad-b lines' }, shared.map((a) => h('li', null, h('div', { class: 'row' },
      h('a', { class: 'row-link', href: '#/bookings/' + a.id }, accountMark(a),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: a.name }), h('span', { class: 'row-sub', text: [t('share.byOwner', { owner: a.owner, mode: modeWords(a.mode) }), accountLine(a)].filter(Boolean).join(' · ') }))),
      h('span', { class: 'row-end' }, a.balance ? moneyNode(a.balance.amount, a.balance.currency, { sign: false }) : null))))),
    h('p', { class: 'muted pad foot-note', text: t('share.notCounted') }));
}

/** What a shared account's bookings need besides the bookings: the owner's categories (the picker's tree) and the merchants of its bookings, in the shapes the rows already use. */
export async function loadSharedAssignData(accountId) {
  const [cats, merchants] = await Promise.all([api('GET', `/api/shares/categories?accountId=${accountId}`), api('GET', `/api/shares/merchants?accountId=${accountId}`)]);
  return { cats: buildCategories(cats.items.map((c) => ({ ...c, archivedAt: c.archived ? 'archived' : null }))), merchants: new Map(merchants.items.map((m) => [m.id, m])), collections: [], contracts: [] };
}

/** The card at the foot of Planung (Verträge, Budgets): what other people's plans may show the person, full with their figures or "Teilzugriff" without any. */
export function sharedPlanCard(items, rowOf) {
  if (!items.length) return null;
  return h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('share.withMe') }), h('ul', { class: 'list pad-x pad-b' }, items.map((i) => h('li', null, rowOf(i)))));
}

/** The lines of "Einstellungen › Finanzen › Teilen": what the person gave away and what was given to them. */
export async function sharingPage(app) {
  const [overview, incoming] = await Promise.all([api('GET', '/api/shares'), api('GET', '/api/shares/incoming')]);
  const refresh = () => app.refresh();
  const given = (s) => h('li', null, h('div', { class: 'row' }, avatar({ name: s.person }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: s.person }), h('span', { class: 'row-sub', text: [s.account, modeWords(s.mode), s.state === 'invited' ? t('share.invitedState') : null].filter(Boolean).join(' · ') })),
    h('button', { class: 'btn mini', type: 'button', onclick: async (e) => {
      if (!await confirmDialog({ title: t('share.removeTitle'), text: t('share.removeText', { person: s.person }), confirmLabel: t('share.remove'), danger: true })) return;
      await guard(async () => { await api('DELETE', `/api/accounts/${s.accountId}/shares/${s.personId}`); toast(t('share.removed'), { kind: 'ok' }); refresh(); }, e.target.closest('button'));
    } }, t('share.remove'))));
  const received = (r) => h('li', null, h('div', { class: 'row' }, avatar({ name: r.owner }),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: r.account }), h('span', { class: 'row-sub', text: t('share.byOwner', { owner: r.owner, mode: modeWords(r.mode) }) })),
    h('button', { class: 'btn mini', type: 'button', onclick: async (e) => {
      if (!await confirmDialog({ title: t('share.leaveTitle'), text: t('share.leaveText', { account: r.account }), confirmLabel: t('share.leave'), danger: true })) return;
      await guard(async () => { await api('DELETE', `/api/shares/${r.accountId}/mine`); toast(t('share.left'), { kind: 'ok' }); refresh(); }, e.target.closest('button'));
    } }, t('share.leave'))));
  const section = (title, list, rowOf, text) => h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: title }),
    list.length ? h('ul', { class: 'list pad-x pad-b' }, list.map(rowOf)) : h('p', { class: 'muted pad', text }));
  return {
    title: t('settings.sharing'),
    body: h('div', { class: 'page narrow stack l' },
      invitationsCard(incoming.items, { onDone: refresh }),
      section(t('share.given'), overview.given, given, t('share.givenNone')),
      section(t('share.received'), overview.received, received, t('share.receivedNone')),
      h('p', { class: 'muted foot-note', text: t('share.howTo') })),
  };
}
