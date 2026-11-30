/* How a booking looks in a list and what its dialog holds (PAGES.md "Buchungen: what milestone 3 adds"): shared by Buchungen and the page of one collection.
 * The row has the round mark (the merchant's picture, else the category's symbol, else the initial), on a wide screen the category as a chip, and the quiet marks
 * Umbuchung, Aufgeteilt, Erstattung, In Sammlung. The dialog, from the top: Empfänger bearbeiten, the facts, Kategorie, Sammlungen, Umbuchung, Erstattung, Aufteilen. */
import { t, tp, fmtDay, locale } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, switchField, formValues, badge, notice, toast, errorText, busy, skeleton, ApiError } from '/base/base.js';
import { openActions, failure } from '/feedback.js';
import { fmtMoney, moneyNode, readAmount } from '/lib.js';
import { fill, bookingMark, categoryChip, categoryMark, askCategory, loadCategories, loadMerchants } from '/assign.js';
import { merchantDialog } from '/merchant-dialog.js';

/** What the rows and dialogs of bookings need besides the bookings: the categories, the merchants, the collections and the contracts (four small calls). */
export async function loadAssignData() {
  const [cats, merchants, collections, contracts] = await Promise.all([loadCategories(), loadMerchants(), api('GET', '/api/collections').then((r) => r.items), api('GET', '/api/contracts').then((r) => r.items)]);
  return { cats, merchants, collections, contracts };
}

/**
 * `data` is what loadAssignData gave; `names` maps account ids to names; `banks` says which accounts a bank fills; `accounts` are all accounts; `changed(booking)`
 * is called with a booking that changed (the list draws it again) and `reload()` when the whole list has to be read again. `shared` ({ mode }) is a booking of an account somebody
 * shared with the person: its dialog shows only what the share allows (category from the owner's tree, split, note; never merchants, collections, contracts, transfers, ignoring, deleting).
 */
export function bookingUi({ data, names, banks, accounts, changed, reload, showAccount, shared = null }) {
  const { collections } = data;
  const marks = (b) => [
    b.status === 'pending' ? (b.endedAt ? badge(t('booking.gone'), 'warn') : badge(t('booking.pending'))) : null,
    b.isIgnored ? badge(t('booking.ignored')) : null,
    b.isManual ? badge(t('booking.byHand')) : null,
    b.madeByMe ? badge(t('share.byYou')) : null,
    b.isTransfer ? badge(t('booking.transfer')) : null,
    b.hasLines ? badge(t('booking.split')) : null,
    b.refundOfId ? badge(t('booking.refund')) : null,
    b.contractId ? badge((data.contracts || []).find((c) => c.id === b.contractId)?.direction === 'income' ? t('booking.incomeMark') : t('booking.contractMark')) : null,
    b.collectionIds && b.collectionIds.length ? badge(b.collectionIds.length === 1 ? (collections.find((c) => c.id === b.collectionIds[0]) || { name: t('booking.inCollection') }).name : tp('booking.inCollections', b.collectionIds.length)) : null,
  ].filter(Boolean);

  const confirmed = (b) => b.categorySource === 'manual' || b.categorySource === 'import';

  /** A row of dayList. The chip is only drawn on a wide screen (css); a phone has the category as the mark. */
  function row(b) {
    return {
      lead: bookingMark(b, data.cats, data.merchants),
      title: b.counterparty || b.purpose || t('booking.noName'),
      sub: h('span', { class: 'bk-sub' }, h('span', { class: 'bk-sub-text', text: [b.counterparty && b.purpose ? b.purpose : null, showAccount ? names.get(b.accountId) : null].filter(Boolean).join(' · ') }), marks(b)),
      value: h('span', { class: 'bk-value' }, b.categoryId ? h('span', { class: 'bk-chip' }, categoryChip(data.cats, b.categoryId, { confirmed: confirmed(b) })) : null, moneyNode(b.amount, b.currency)),
      quiet: b.isIgnored,
    };
  }

  const gone = (b) => b.status === 'pending' && !!b.endedAt;

  /**
   * The dialog of one booking: it opens at once with a skeleton and fills when the booking is read (a failure says why and offers a retry); what changes in it is read
   * again and drawn in place, so the dialog stays where it is. Its whole state comes from the server, so what it shows is what is stored.
   */
  function open(b0) {
    const slot = h('div', { class: 'stack' }, skeleton(6));
    let ready = null;
    const load = async () => {
      slot.replaceChildren(skeleton(6));
      try { ready = await form(b0.id, slot, load); } catch (e) { ready = null; slot.replaceChildren(failure(e, load)); }
    };
    const canChange = !shared || shared.mode === 'editor';
    const dialog = openDialog({
      title: b0.counterparty || b0.purpose || t('booking.noName'), body: slot,
      actions: [...(!shared && (b0.isManual || gone(b0)) ? [{ label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: () => (ready ? ready.remove(dialog) : false) }] : []),
        { label: t(canChange ? 'common.cancel' : 'common.close'), kind: 'ghost' }, ...(canChange ? [{ label: t('common.save'), kind: 'primary', run: () => (ready ? ready.save() : false) }] : [])],
    });
    load();
    return dialog;
  }

  /** Reads the booking and draws its form into `slot`; answers what the dialog's buttons run. `redraw` draws the form again from the server. */
  async function form(id, slot, redraw) {
    const detail = await api('GET', '/api/bookings/' + id);
    const b = detail.booking;
    const canChange = !shared || shared.mode === 'editor';
    // a person who is not the owner says which version he read: somebody who changed the booking meanwhile is not overwritten (ARCHITECTURE 17.2)
    const ver = () => (shared ? { updatedAt: b.updatedAt } : {});
    const state = { categoryId: b.categoryId || null, categoryChanged: false, learn: false, collectionIds: new Set(b.collectionIds || []) };
    const root = h('form', { class: 'form' });
    root.addEventListener('submit', (e) => e.preventDefault());
    const again = async () => { const fresh = await api('GET', '/api/bookings/' + b.id); changed(fresh.booking); await redraw(); };
    // a small action of the form: its button shows it works (a choice, which has none, dims the form), the result is a toast or the reason in words, and the form is drawn again in place
    const act = async (button, fn, text) => {
      if (!button) root.setAttribute('aria-busy', 'true');
      try {
        await (button ? busy(button, fn()) : fn());
        if (text) toast(text, { kind: 'ok' });
        await again();
      } catch (e) {
        if (!(e instanceof ApiError)) throw e;
        toast(errorText(e), { kind: 'danger' });
        if (e.code === 'booking.changed') await again();
      } finally { root.removeAttribute('aria-busy'); }
    };

    /* ---- Empfänger ---- */
    const merchant = b.merchantId ? data.merchants.get(b.merchantId) : null;
    const merchantRow = shared ? null : h('button', { class: 'btn ghost', type: 'button', onclick: () => {
      merchantDialog({ cats: data.cats, merchantId: merchant ? merchant.id : null, title: merchant ? merchant.name : undefined, spelling: b.counterparty, categoryId: state.categoryId, onDone: async () => { data.merchants = await loadMerchants(); await again(); } });
    } }, icon('edit'), t(merchant ? 'merchant.editRecipient' : 'merchant.makeRecipient'));

    /* ---- Kategorie ---- */
    // "Immer so zuordnen" is the picker's own tick; what it would change is said under the chip
    const canLearn = !shared && b.amount !== '0' && (b.merchantId || b.counterparty);
    const learnRow = h('p', { class: 'field-hint' });
    const learnFor = async () => {
      learnRow.textContent = '';
      if (!state.learn) return;
      let n = 0;
      try { n = (await api('GET', `/api/bookings/${b.id}/learn-preview?categoryId=${state.categoryId}`)).count; } catch { return; }
      learnRow.textContent = n ? tp('booking.learnMore', n) : t('booking.learnNone');
    };
    const categoryRow = h('div', { class: 'bk-field' });
    const paintCategory = () => {
      fill(categoryRow, h('span', { class: 'label', text: t('booking.category') }),
        h('div', { class: 'bk-field-body' },
          categoryChip(data.cats, state.categoryId, { confirmed: !state.categoryChanged && confirmed(b), onClick: !canChange ? undefined : async () => {
            const chosen = await askCategory({ cats: data.cats, value: state.categoryId, allowNew: !shared, always: canLearn ? t('booking.learn') : undefined, reload: async () => (shared ? data.cats : (data.cats = await loadCategories())) });
            if (chosen === undefined) return;
            state.categoryId = chosen.value; state.categoryChanged = chosen.value !== (b.categoryId || null); state.learn = !!chosen.always && state.categoryChanged && !!chosen.value;
            paintCategory(); learnFor();
          } }),
          !shared && !state.categoryChanged && b.categoryId && !confirmed(b) ? h('button', { class: 'btn mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('PUT', `/api/bookings/${b.id}/category`, { categoryId: b.categoryId }), t('booking.confirmed')) }, t('booking.confirmCategory')) : null),
        !shared && !state.categoryChanged && b.categoryId && !confirmed(b) ? h('p', { class: 'field-hint', text: t('booking.guessHint') }) : null);
    };
    paintCategory();

    /* ---- Sammlungen ---- */
    const collRow = h('div', { class: 'bk-field' });
    const paintCollections = () => {
      const chips = [...state.collectionIds].map((id) => collections.find((c) => c.id === id)).filter(Boolean).map((c) =>
        h('span', { class: 'chip on list-bar-chip' }, h('span', { text: c.name }), h('button', { class: 'chip-x', type: 'button', 'aria-label': t('toolbar.remove', { name: c.name }), onclick: () => { state.collectionIds.delete(c.id); paintCollections(); } }, icon('x'))));
      const free = collections.filter((c) => !state.collectionIds.has(c.id) && c.status !== 'archived');
      fill(collRow, h('span', { class: 'label', text: t('booking.collections') }), h('div', { class: 'chips bk-field-body' }, chips,
        free.length ? h('button', { class: 'chip', type: 'button', 'aria-label': t('booking.addToCollection'), onclick: (e) => openActions(e.currentTarget, free.map((c) => ({ label: c.name, run: () => { state.collectionIds.add(c.id); paintCollections(); } }))) }, icon('plus')) : null,
        !chips.length && !free.length ? h('span', { class: 'muted', text: t('booking.noCollections') }) : null));
    };
    paintCollections();

    /* ---- Vertrag und Budgets ---- */
    // "Zu Vertrag": what the app judged, a contract of the person's, or "Kein Vertrag"; the budgets are what the booking counts toward in the period of its day
    const contractSection = () => {
      const fits = (data.contracts || []).filter((c) => !c.ended && c.currency === b.currency && (c.direction === 'income') === (Number(b.amount) > 0));
      const value = b.contractSource === 'none' ? 'none' : b.contractSource === 'manual' ? b.contractId : 'auto';
      const auto = b.contractSource === 'auto' && detail.contract ? t('booking.contractAuto', { name: detail.contract.name }) : t('booking.contractAutoNone');
      if (!fits.length && value === 'auto' && !b.contractId) return null;
      return field({ label: t('booking.contractLabel'), name: 'contract', type: 'select', value, search: false, options: [['auto', auto], ...fits.map((c) => [c.id, c.name]), ['none', t('booking.contractNone')]],
        onchange: (v) => act(null, () => api('PUT', `/api/bookings/${b.id}/contract`, v === 'none' ? { none: true } : v === 'auto' ? {} : { contractId: v }), t('booking.updated')) });
    };
    const budgetLine = detail.budgets && detail.budgets.length ? h('p', { class: 'muted', text: t('booking.countsToward', { budgets: detail.budgets.map((x) => `${x.name}, ${x.period === 'monthly' ? new Date(x.periodStart + 'T00:00:00').toLocaleDateString(locale(), { month: 'long', year: 'numeric' }) : `${fmtDay(x.periodStart)} – ${fmtDay(x.periodEnd)}`}`).join('; ') }) }) : null;

    /* ---- Umbuchung ---- */
    const transferSection = async () => {
      const box = h('div', { class: 'bk-field' }, h('span', { class: 'label', text: t('booking.transferLabel') }));
      const body = h('div', { class: 'bk-field-body stack s' });
      const leg = (l) => h('div', { class: 'row bk-leg' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: names.get(l.accountId) || '' }), h('span', { class: 'row-sub', text: [l.day ? fmtDay(l.day) : null, l.counterparty].filter(Boolean).join(' · ') })), h('span', { class: 'row-end' }, moneyNode(l.amount, l.currency)));
      if (detail.transferPartner) {
        body.append(leg(detail.transferPartner), h('div', null, h('button', { class: 'btn mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('POST', '/api/transfers/unlink', { id: b.id }), t('booking.unlinked')) }, t('booking.unlink'))));
      } else {
        const offer = b.status === 'booked' ? (await api('GET', '/api/transfers/candidates').catch(() => ({ items: [] }))).items.find((o) => o.first.id === b.id || o.second.id === b.id) : null;
        if (offer) {
          const other = offer.first.id === b.id ? offer.second : offer.first;
          body.append(leg(other), h('div', { class: 'bk-actions' }, h('span', { class: 'muted', text: t('booking.sure.' + offer.confidence) }),
            h('button', { class: 'btn mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('POST', '/api/transfers/link', { firstId: b.id, secondId: other.id }), t('booking.linked')) }, t('booking.link'))));
        }
        const others = accounts.filter((a) => a.id !== b.accountId && a.isActive);
        const options = [['', t('booking.transfer.none')], ['elsewhere', t('booking.transfer.elsewhere')], ...others.map((a) => ['to:' + a.id, t('booking.transfer.to', { name: a.name })])];
        const current = b.isTransfer ? 'elsewhere' : '';
        body.append(field({ label: t('booking.transferLabel'), labelHidden: true, name: 'transfer', type: 'select', value: current, options, search: false,
          onchange: (v) => act(null, () => (v === '' ? api('PUT', `/api/bookings/${b.id}/transfer`, { mark: false }) : api('PUT', `/api/bookings/${b.id}/transfer`, { mark: true, targetAccountId: v.startsWith('to:') ? v.slice(3) : null })), t('booking.updated')) }));
      }
      box.append(body);
      return box;
    };

    /* ---- Erstattung ---- */
    const refundSection = async () => {
      const original = detail.refundOf;
      const box = h('div', { class: 'bk-field' }, h('span', { class: 'label', text: t('booking.refundLabel') }));
      const body = h('div', { class: 'bk-field-body stack s' });
      const leg = (l) => h('div', { class: 'row bk-leg' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: l.counterparty || t('booking.noName') }), h('span', { class: 'row-sub', text: [l.day ? fmtDay(l.day) : null, names.get(l.accountId)].filter(Boolean).join(' · ') })), h('span', { class: 'row-end' }, moneyNode(l.amount, l.currency)));
      if (original) body.append(h('p', { class: 'muted', text: t('booking.refundOf') }), leg(original), h('div', null, h('button', { class: 'btn mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('PUT', `/api/bookings/${b.id}/refund-of`, { id: null }), t('booking.updated')) }, t('booking.refundUnlink'))));
      else if (Number(b.amount) > 0 && !b.hasLines) {
        const { items } = await api('GET', `/api/bookings/${b.id}/refund-candidates`);
        if (!items.length) return null;
        body.append(h('p', { class: 'muted', text: t('booking.refundOffer') }), ...items.slice(0, 4).map((c) => h('div', { class: 'row bk-leg' },
          h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.counterparty || t('booking.noName') }), h('span', { class: 'row-sub', text: [fmtDay(c.day), t('booking.strength.' + c.strength)].join(' · ') })),
          h('span', { class: 'row-end' }, moneyNode(c.amount, c.currency),
            h('button', { class: 'btn mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('PUT', `/api/bookings/${b.id}/refund-of`, { id: c.id }), t('booking.refundLinked')) }, t('booking.refundPick')),
            h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('booking.refundNo'), title: t('booking.refundNo'), onclick: (e) => act(e.currentTarget, () => api('POST', `/api/bookings/${b.id}/refund-candidates/dismiss`, { originalId: c.id })) }, icon('x'))))));
      } else if (detail.refunds.length) body.append(h('p', { class: 'muted', text: t('booking.refundedBy') }), ...detail.refunds.map(leg));
      else return null;
      box.append(body);
      return box;
    };

    /* ---- Aufteilen ---- */
    const splitSection = () => {
      if (b.refundOfId || (shared && !canChange && !detail.lines.length)) return null;
      const box = h('div', { class: 'bk-field' }, h('span', { class: 'label', text: t('booking.splitLabel') }));
      const body = h('div', { class: 'bk-field-body stack s' });
      let lines = detail.lines.map((l) => ({ amount: l.amount, categoryId: l.categoryId || null, note: l.note || '' }));
      let editing = false;
      const total = Number(b.amount);
      const rest = () => Math.round((total - lines.reduce((s, l) => s + (readAmount(l.amount) || 0), 0)) * 100) / 100;
      const paint = () => {
        body.replaceChildren();
        if (!editing && !lines.length) { if (canChange) body.append(h('div', null, h('button', { class: 'btn mini', type: 'button', onclick: () => { lines = [{ amount: '', categoryId: state.categoryId, note: '' }, { amount: '', categoryId: null, note: '' }]; editing = true; paint(); } }, icon('plus'), t('booking.splitStart')))); return; }
        if (!editing) {
          body.append(...lines.map((l) => h('div', { class: 'row bk-leg' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: l.categoryId ? data.cats.path(l.categoryId) : t('category.none') }), l.note ? h('span', { class: 'row-sub', text: l.note }) : null), h('span', { class: 'row-end' }, moneyNode(l.amount, b.currency)))),
            canChange ? h('div', { class: 'bk-actions' }, h('button', { class: 'btn mini', type: 'button', onclick: () => { editing = true; paint(); } }, t('booking.splitEdit')),
              h('button', { class: 'btn mini', type: 'button', onclick: (e) => act(e.currentTarget, () => api('PUT', `/api/bookings/${b.id}/lines`, { lines: [], ...ver() }), t('booking.splitRemoved')) }, t('booking.splitRemove'))) : null);
          return;
        }
        const left = h('span', { class: 'bk-rest' });
        const save = h('button', { class: 'btn mini primary', type: 'button', onclick: (e) => act(e.currentTarget, () => api('PUT', `/api/bookings/${b.id}/lines`, { lines: lines.map((l) => ({ amount: readAmount(l.amount), categoryId: l.categoryId, note: l.note })), ...ver() }), t('booking.splitSaved')) }, t('booking.splitSave'));
        const refreshRest = () => { const r = rest(); left.textContent = t('booking.splitRest', { amount: fmtMoney(r, b.currency) }); save.disabled = r !== 0 || lines.length < 2 || lines.some((l) => !readAmount(l.amount)); };
        body.append(...lines.map((l, i) => h('div', { class: 'bk-line' },
          h('input', { class: 'input', inputmode: 'decimal', value: l.amount, placeholder: t('booking.splitAmount'), 'aria-label': t('booking.splitAmount'), oninput: (e) => { l.amount = e.target.value; refreshRest(); } }),
          categoryChip(data.cats, l.categoryId, { onClick: async (e) => { const chosen = await askCategory({ cats: data.cats, value: l.categoryId, allowNew: !shared, reload: async () => (shared ? data.cats : (data.cats = await loadCategories())) }); if (chosen === undefined) return; l.categoryId = chosen.value; paint(); } }),
          h('input', { class: 'input', value: l.note, maxlength: 200, placeholder: t('booking.splitNote'), 'aria-label': t('booking.splitNote'), oninput: (e) => { l.note = e.target.value; } }),
          lines.length > 2 ? h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('common.delete'), onclick: () => { lines.splice(i, 1); paint(); } }, icon('x')) : null)),
          h('div', { class: 'bk-actions' }, left, h('button', { class: 'btn mini', type: 'button', onclick: () => { const r = rest(); lines.push({ amount: r !== 0 ? String(r) : '', categoryId: null, note: '' }); paint(); } }, icon('plus'), t('booking.splitAdd')), save));
        refreshRest();
      };
      paint();
      box.append(body);
      return box;
    };

    root.append(...[
      gone(b) ? notice(t('booking.goneHint'), 'warn') : null,
      shared && !canChange ? notice(t('share.readOnlyNote')) : null,
      merchantRow ? h('div', null, merchantRow) : null,
      h('dl', { class: 'facts' }, ...[
        [t('booking.amount'), moneyNode(b.amount, b.currency)],
        [t('booking.account'), names.get(b.accountId)],
        [t('booking.day'), b.day ? fmtDay(b.day) : t('bookings.noDay')],
        b.valueDay ? [t('booking.valueDay'), fmtDay(b.valueDay)] : null,
        b.counterparty ? [t('booking.counterparty'), b.counterparty] : null,
        shared && merchant ? [t('booking.merchant'), merchant.name] : null,
        b.purpose ? [t('booking.purpose'), h('span', { class: 'pre', text: b.purpose })] : null,
        [t('booking.status'), t(b.status === 'pending' ? 'booking.pending' : 'booking.booked') + ' · ' + t(b.isManual ? (b.madeByMe ? 'share.byYou' : 'booking.byHand') : banks.has(b.accountId) ? 'booking.fromBank' : 'booking.fromFile')],
      ].filter(Boolean).flatMap(([k, v]) => [h('dt', { text: k }), h('dd', null, v)])),
      categoryRow, learnRow, shared ? null : collRow, shared ? null : contractSection(), shared ? null : budgetLine,
      shared ? null : await transferSection(), shared ? null : await refundSection(), splitSection(),
      field({ label: t('booking.note'), name: 'note', type: 'textarea', value: b.note, rows: 3, maxlength: 2000, disabled: !canChange }),
      shared ? null : switchField({ label: t('booking.ignore'), hint: t('booking.ignoreHint'), name: 'isIgnored', checked: b.isIgnored })].filter(Boolean));

    const save = async () => {
      const v = formValues(root);
      if (shared) {
        // a version after each step: what the first write answered is what the second has to have read
        let version = b.updatedAt;
        try {
          if (state.categoryChanged) version = (await api('PUT', `/api/bookings/${b.id}/category`, { categoryId: state.categoryId, updatedAt: version })).booking.updatedAt;
          if (v.note !== b.note) await api('PUT', `/api/bookings/${b.id}/note`, { note: v.note, updatedAt: version });
        } catch (e) {
          if (!(e instanceof ApiError)) throw e;
          toast(errorText(e), { kind: 'danger' });
          if (e.code === 'booking.changed') { changed(e.body && e.body.booking ? e.body.booking : (await api('GET', '/api/bookings/' + b.id)).booking); }
          return false;
        }
        changed((await api('GET', '/api/bookings/' + b.id)).booking);
        toast(t('booking.updated'), { kind: 'ok' });
        return;
      }
      if (state.categoryChanged) await api('PUT', `/api/bookings/${b.id}/category`, { categoryId: state.categoryId, learn: state.learn });
      const ids = [...state.collectionIds];
      if (ids.length !== (b.collectionIds || []).length || ids.some((x) => !(b.collectionIds || []).includes(x))) await api('PUT', `/api/bookings/${b.id}/collections`, { ids });
      await api('PUT', '/api/bookings/' + b.id, { note: v.note, isIgnored: v.isIgnored });
      const fresh = await api('GET', '/api/bookings/' + b.id);
      changed(fresh.booking);
      if (state.learn) reload();                         // a rule that was learned changed other bookings too
      toast(t('booking.updated'), { kind: 'ok' });
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('booking.deleteTitle'), text: t(gone(b) ? 'booking.deleteGoneText' : 'booking.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
      await api('DELETE', '/api/bookings/' + b.id);
      toast(t('booking.deleted'), { kind: 'ok' });
      reload();
    };
    slot.replaceChildren(root);
    return { save, remove };
  }

  return { row, open, marks };
}
