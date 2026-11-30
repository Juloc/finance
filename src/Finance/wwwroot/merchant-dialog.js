/* The dialog of one merchant (PAGES.md "Händler"): opened from the page Händler and from "Empfänger bearbeiten" at the top of a booking's dialog. The big round mark with
 * "Bild ändern" (a photo or a file, symbol and colour, "Logo holen", remove), the name, the category (a rule the person can see), the spellings with what may belong
 * to them, merge and delete. The picture and the spellings change at once (they are the server's, decided by their own routes); name and category with "Speichern". */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, field, formValues, busy, skeleton, toast, errorText, ApiError } from '/base/base.js';
import { openActions, failure, waiting } from '/feedback.js';
import { fill, merchantMark, categoryChip, askCategory, colorChoice, symbolChoice, loadCategories } from '/assign.js';
import { send } from '/lib.js';

/** A picture the person chose goes to the server as it is (the api() of the base sends JSON). Its answer carries the new version of the picture's address. */
async function putPicture(id, file) {
  let res;
  try { res = await fetch(`/api/merchants/${id}/picture`, { method: 'PUT', body: file, headers: { 'X-Base': '1', 'Content-Type': file.type || 'application/octet-stream' }, credentials: 'same-origin' }); }
  catch { throw new ApiError(0, { error: 'network' }); }
  const data = await res.json().catch(() => null);
  if (!res.ok) throw new ApiError(res.status, data || {});
  return data;
}

/**
 * `merchantId` null makes a new merchant whose first spelling is `spelling`; `categoryId` is the category of the booking it was opened from (the new merchant's category to start with). `onDone()` after a change.
 * The dialog opens at once (`title` is the merchant's name where the caller knows it); an existing merchant is read while a skeleton stands in the body, and a failure says why with a retry.
 */
export function merchantDialog({ cats, merchantId, spelling = '', categoryId = null, title, onDone }) {
  const slot = h('div', { class: 'stack' }, merchantId ? skeleton(6) : null);
  let ready = null;
  const dialog = openDialog({
    title: merchantId ? title || t('merchant.title') : t('merchant.new'), body: slot,
    actions: [
      ...(merchantId ? [{ label: t('merchant.merge'), icon: 'arrows', kind: 'ghost', side: 'start', run: (d) => (ready ? ready.merge(d.el.querySelector('.dialog-foot-start .btn')) : false) }, { label: t('common.delete'), icon: 'trash', kind: 'ghost', side: 'start', run: () => (ready ? ready.remove() : false) }] : []),
      { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: () => (ready ? ready.save() : false) },
    ],
  });
  const load = async () => {
    slot.replaceChildren(skeleton(6));
    try {
      const detail = merchantId ? await api('GET', '/api/merchants/' + merchantId) : null;
      ready = merchantForm({ cats, detail, spelling, categoryId, onDone, dialog });
      slot.replaceChildren(ready.root);
    } catch (e) { ready = null; slot.replaceChildren(failure(e, load)); }
  };
  load();
  return dialog;
}

/** The form of the merchant dialog, made once the merchant is read; answers what the dialog's buttons run. */
function merchantForm({ cats, detail: first, spelling, categoryId, onDone, dialog }) {
  let detail = first;
  let current = categoryId;
  let allCats = cats;
  const lite = () => ({ id: detail ? detail.merchant.id : '', name: nameOf(), color: pending.color, icon: pending.icon, pictureVersion: detail ? detail.merchant.pictureVersion : undefined });
  const pending = { color: detail ? detail.merchant.color ?? null : null, icon: detail ? detail.merchant.icon || null : null };
  if (detail) current = detail.merchant.categoryId || null;
  const root = h('form', { class: 'form' });
  const nameInput = field({ label: t('merchant.name'), name: 'name', value: detail ? detail.merchant.name : spelling, maxlength: 100, required: true, autocomplete: 'off' });
  const nameOf = () => formValues(root).name || (detail ? detail.merchant.name : spelling) || '?';
  const markSlot = h('span', { class: 'merchant-mark' });
  const paintMark = () => markSlot.replaceChildren(merchantMark(lite(), allCats, current, 'head'));
  const refresh = async (d) => { detail = d; paintMark(); paintSpellings(); paintPicture(); };
  // a change of the picture or the spellings: the form is dimmed and cannot be pressed again while the server works, the pointer waits, and the result is a toast or the reason in words
  const act = async (fn, okText) => {
    root.setAttribute('aria-busy', 'true');
    try { const r = await waiting(fn()); if (okText) toast(okText, { kind: 'ok' }); return r; }
    catch (e) { if (!(e instanceof ApiError)) throw e; toast(errorText(e), { kind: 'danger' }); return null; }
    finally { root.removeAttribute('aria-busy'); }
  };

  /* ---- the picture ---- */
  const file = h('input', { type: 'file', accept: 'image/png,image/jpeg,image/webp', hidden: true, onchange: async (e) => {
    const chosen = e.target.files[0]; e.target.value = '';
    if (!chosen) return;
    if (await act(() => putPicture(detail.merchant.id, chosen), t('merchant.pictureSaved'))) await refresh(await api('GET', '/api/merchants/' + detail.merchant.id));
    onDone();
  } });
  const panel = h('div', { class: 'stack s', hidden: true });
  const pictureMenu = h('button', { class: 'btn', type: 'button', disabled: !detail, onclick: (e) => openActions(e.currentTarget, [
    { label: t('merchant.photo'), icon: 'upload', run: () => file.click() },
    { label: t('merchant.symbolColor'), icon: 'edit', run: () => showPanel('symbol') },
    { label: t('merchant.fetchLogo'), icon: 'globe', run: () => showPanel('logo') },
    ...(detail && detail.merchant.pictureVersion ? ['-', { label: t('merchant.removePicture'), icon: 'trash', danger: true, run: async () => { if (await act(() => api('DELETE', `/api/merchants/${detail.merchant.id}/picture`), t('merchant.pictureRemoved')) !== null) { await refresh(await api('GET', '/api/merchants/' + detail.merchant.id)); onDone(); } } }] : []),
  ]) }, icon('edit'), t('merchant.changePicture'));
  const paintPicture = () => { pictureMenu.disabled = !detail; };
  function showPanel(kind) {
    panel.hidden = false;
    if (kind === 'symbol') {
      const color = colorChoice({ value: pending.color }), symbol = symbolChoice({ value: pending.icon });
      const apply = () => { pending.color = color.value(); pending.icon = symbol.value(); paintMark(); };
      color.addEventListener('click', () => queueMicrotask(apply)); symbol.addEventListener('click', () => queueMicrotask(apply));
      fill(panel, h('div', { class: 'field' }, h('span', { class: 'label', text: t('category.color') }), color), h('div', { class: 'field' }, h('span', { class: 'label', text: t('category.symbol') }), symbol));
      return;
    }
    const domain = field({ label: t('merchant.website'), name: 'domain', placeholder: t('merchant.websitePlaceholder'), autocomplete: 'off', inputmode: 'url' });
    const go = h('button', { class: 'btn primary', type: 'button', onclick: async (e) => {
      const input = domain.querySelector('input'); const error = domain.querySelector('.field-error');
      error.hidden = true; domain.classList.remove('invalid');
      try {
        await busy(e.currentTarget, api('POST', `/api/merchants/${detail.merchant.id}/picture/fetch`, { domain: input.value }));
        toast(t('merchant.logoSaved'), { kind: 'ok' });
        panel.hidden = true; await refresh(await api('GET', '/api/merchants/' + detail.merchant.id)); onDone();
      } catch (err) { if (!(err instanceof ApiError)) throw err; error.textContent = errorText(err); error.hidden = false; domain.classList.add('invalid'); }
    } }, t('merchant.fetchGo'));
    fill(panel, domain, h('p', { class: 'field-hint', text: t('merchant.fetchHint') }), detail && detail.merchant.pictureVersion ? h('p', { class: 'field-hint', text: t('merchant.fetchReplaces') }) : null, go);
  }

  /* ---- the category ---- */
  const categoryRow = h('div', { class: 'bk-field' });
  const paintCategory = () => fill(categoryRow, h('span', { class: 'label', text: t('merchant.category') }),
    h('div', { class: 'bk-field-body' }, categoryChip(allCats, current, { onClick: async () => {
      const chosen = await askCategory({ cats: allCats, value: current, reload: async () => (allCats = await loadCategories()) });
      if (chosen === undefined) return;
      current = chosen.value; paintCategory(); paintMark();
    } }), h('p', { class: 'field-hint', text: t('merchant.categoryHint') })));

  /* ---- the spellings and what may belong to them ---- */
  const spellingsBox = h('div', { class: 'stack s' });
  function paintSpellings() {
    if (!detail) { fill(spellingsBox, h('p', { class: 'field-hint', text: t('merchant.firstSpelling', { text: nameOf().toUpperCase() }) })); return; }
    const add = h('input', { class: 'input', placeholder: t('merchant.addSpelling'), 'aria-label': t('merchant.addSpelling'), maxlength: 200, autocomplete: 'off' });
    const addSpelling = async () => { if (!add.value.trim()) return; const d = await act(() => api('POST', `/api/merchants/${detail.merchant.id}/spellings`, { text: add.value })); if (d) { add.value = ''; await refresh(d); onDone(); } };
    add.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); addSpelling(); } });
    const chips = detail.spellings.map((s) => h('span', { class: 'chip on list-bar-chip' }, h('span', { text: s }),
      detail.spellings.length > 1 ? h('button', { class: 'chip-x', type: 'button', 'aria-label': t('toolbar.remove', { name: s }), onclick: async () => { const d = await act(() => api('DELETE', `/api/merchants/${detail.merchant.id}/spellings?spelling=${encodeURIComponent(s)}`)); if (d) { await refresh(d); onDone(); } } }, icon('x')) : null));
    fill(spellingsBox, h('div', { class: 'chips' }, chips), h('div', { class: 'bk-add' }, add, h('button', { class: 'btn', type: 'button', onclick: addSpelling }, t('merchant.add'))),
      detail.proposals && detail.proposals.length ? h('div', { class: 'stack s' }, h('span', { class: 'label', text: t('merchant.maybe') }), ...detail.proposals.map((p) => h('div', { class: 'row bk-leg' },
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: p.example }), h('span', { class: 'row-sub', text: tp('merchants.bookings', p.count) })),
        h('span', { class: 'row-end' },
          h('button', { class: 'btn mini', type: 'button', onclick: async () => { const d = await act(() => api('POST', `/api/merchants/${detail.merchant.id}/proposals`, { spelling: p.spelling, accept: true })); if (d) { await refresh(await api('GET', '/api/merchants/' + detail.merchant.id)); onDone(); } } }, t('merchant.take')),
          h('button', { class: 'btn mini', type: 'button', onclick: async () => { const d = await act(() => api('POST', `/api/merchants/${detail.merchant.id}/proposals`, { spelling: p.spelling, accept: false })); if (d) await refresh(await api('GET', '/api/merchants/' + detail.merchant.id)); } }, t('merchant.no')))))) : null);
  }

  root.append(h('div', { class: 'merchant-head' }, markSlot, pictureMenu, file), panel, nameInput, categoryRow, h('div', { class: 'field' }, h('span', { class: 'label', text: t('merchant.spellings') }), spellingsBox));
  paintMark(); paintCategory(); paintSpellings();
  nameInput.querySelector('input').addEventListener('input', () => { paintMark(); if (!detail) paintSpellings(); });

  const save = async () => {
    const v = formValues(root);
    let saved;
    const body = { name: v.name, color: pending.color, icon: pending.icon, categoryId: current, spellings: detail ? undefined : (spelling && spelling.toUpperCase() !== v.name.toUpperCase() ? [spelling] : []) };
    if (!await send(root, async () => { saved = await api(detail ? 'PUT' : 'POST', '/api/merchants' + (detail ? '/' + detail.merchant.id : ''), body); })) return false;
    toast(t(detail ? 'merchant.saved' : 'merchant.added'), { kind: 'ok' });
    onDone(saved);
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('merchant.deleteTitle'), text: t('merchant.deleteText', { name: detail.merchant.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    await api('DELETE', '/api/merchants/' + detail.merchant.id);
    toast(t('merchant.deleted'), { kind: 'ok' });
    onDone();
  };
  const merge = async (button) => {
    const all = (await api('GET', '/api/merchants')).items.filter((m) => m.id !== detail.merchant.id);
    if (!all.length) { toast(t('merchant.noOther'), { kind: 'info' }); return false; }
    openActions(button, all.slice(0, 40).map((m) => ({ label: m.name, run: async () => {
      if (!await confirmDialog({ title: t('merchant.mergeTitle'), text: t('merchant.mergeText', { from: detail.merchant.name, to: m.name }), confirmLabel: t('merchant.merge') })) return;
      await api('POST', `/api/merchants/${detail.merchant.id}/merge`, { targetId: m.id });
      toast(t('merchant.merged'), { kind: 'ok' });
      dialog.close(); onDone();
    } })));
    return false;
  };
  root.addEventListener('submit', (e) => e.preventDefault());
  return { root, save, remove, merge };
}
