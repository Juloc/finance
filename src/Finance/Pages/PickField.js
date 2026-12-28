// The field that chooses one of many things (PickField): opens its window, narrows it while one types, and shows what was chosen. The rows are radio buttons of the form, so the choice is sent with it.
// A new entry, or a change of one, is made in the page of its own that the key names, shown as a window over this one; when it is saved the rows are read again (data-pf-source) and the new one is chosen.
// Everything listens on the document: a form that is put into a window later works too.
import { fold, inert, styled } from '../c/dom.js';

const ASK = { 'X-Base': '1', 'X-Base-Dialog': '1' };
const winOf = (el) => { const win = el.closest('dialog.sheet'); return win?.querySelector('.pf-list') && !(el.closest('.pf') && !el.closest('.pf-win')) ? win : null; };
const fieldOf = (win) => (win.matches('.pf-win') ? win.closest('.pf') : null);       // null: a window whose only question is the choice
const listOf = (win) => win.querySelector('.pf-list');
const wide = () => matchMedia('(pointer: fine)').matches;
function open(field) {
  const win = field.querySelector('.pf-win');
  win.showModal();
  const on = win.querySelector('input:checked');
  on?.closest('.pf-row').scrollIntoView({ block: 'center' });
  if (wide()) (win.querySelector('[data-pf-find]') || on || win).focus({ preventScroll: true });
  else { win.tabIndex = -1; win.focus({ preventScroll: true }); }
}

// the field shows the chosen row as the server would have written it
function show(field) {
  const row = field.querySelector('.pf-list input:checked')?.closest('.pf-row');
  if (!row) return;
  const now = field.querySelector('.pf-now');
  now.replaceChildren(...[...row.children].filter((c) => c.tagName !== 'INPUT').map((c) => c.cloneNode(true)));
  const head = row.closest('.pf-kids')?.closest('.pf-item').querySelector('.pf-head > .pf-row:not(.pf-title)');
  if (head && !now.querySelector('.pf-sub')) {
    const sub = document.createElement('span');
    sub.className = 'pf-sub';
    sub.textContent = head.querySelector('.pf-name > span').textContent;
    now.querySelector('.pf-name').append(sub);
  }
}

function narrow(win, text) {
  const q = fold(text.trim()), list = listOf(win);
  list.classList.toggle('finding', q !== '');
  const recent = win.querySelector('.pf-recent');
  if (recent) recent.hidden = q !== '';
  const has = (el) => [...el.querySelectorAll('.pf-name > span:first-child')].some((n) => fold(n.textContent).includes(q));
  const whole = new Set();                                                  // the name of one that holds others shows all of them
  let any = false;
  for (const item of list.querySelectorAll('.pf-item')) {
    if (whole.has(item.parentElement.closest('.pf-item')) || has(item.querySelector('.pf-row'))) whole.add(item);
    item.hidden = !whole.has(item) && !has(item);
    any ||= !item.hidden;
  }
  win.querySelector('.pf-nothing').hidden = any;
}

const rowsSeen = (win) => [...win.querySelectorAll('.pf-list input')].filter((i) => i.closest('.pf-row').getClientRects().length);

function choose(win, input) {
  if (!input) return;
  if (!input.checked) { input.checked = true; input.dispatchEvent(new Event('change', { bubbles: true })); } else taken(win);
}

// what is chosen: the window of a field closes, a window that only asks this sends its form
function taken(win) { if (fieldOf(win)) win.close(); else listOf(win).closest('form').requestSubmit(); }

// ---- a page of its own over the window: a new entry, or a change of one
async function card(win, href, init) {
  const answer = await fetch(href, { credentials: 'same-origin', ...init, headers: { ...ASK } });
  const to = answer.headers.get('X-Base-Location');
  if (answer.status === 204 && to) return { to };
  await styled(answer);
  const doc = new DOMParser().parseFromString(await answer.text(), 'text/html');
  return { card: doc.querySelector('dialog.sheet.as-page') };
}

function put(over, found) {
  over.className = found.className.replace('as-page', '') + ' blocking';
  over.replaceChildren(...[...inert(found).childNodes].map((n) => document.adoptNode(n)));
  // the page under it may have a form of the same id: this one is not mixed up with it
  for (const form of over.querySelectorAll('form[id]')) {
    const was = form.id;
    form.id = was + '-pf';
    for (const c of over.querySelectorAll('[form]')) if (c.getAttribute('form') === was) c.setAttribute('form', form.id);
  }
}

async function lay(win, href) {
  const got = await card(win, href).catch(() => ({}));
  if (!got.card) return;
  const over = document.createElement('dialog');
  put(over, got.card);
  over.addEventListener('click', async (e) => {
    const a = e.target.closest?.('a[href]');
    if (!a) return;
    e.preventDefault();
    if (a.closest('.sheet-head') || a.href === over.querySelector('.sheet-head a[href]')?.href) { over.close(); return; }
    const next = await card(win, a.href).catch(() => ({}));
    if (next.card) put(over, next.card); else location.assign(a.href);
  });
  over.addEventListener('submit', async (e) => {
    e.preventDefault();
    const form = e.target;
    if (form.hasAttribute('aria-busy')) return;
    form.setAttribute('aria-busy', 'true');
    const at = e.submitter?.hasAttribute('formaction') ? e.submitter.formAction : form.action;
    const done = await card(win, at, { method: 'POST', body: new URLSearchParams(new FormData(form, e.submitter)) }).catch(() => ({}));
    form.removeAttribute('aria-busy');
    if (done.card) { put(over, done.card); return; }
    if (!done.to) return;
    over.close();
    await again(win, new URL(done.to, location.href).searchParams.get('made'));
  });
  over.addEventListener('close', () => over.remove());
  document.body.append(over);
  over.showModal();
  if (wide()) over.querySelector('[autofocus], input:not([type=hidden])')?.focus();
}

// the rows as they are now; what was chosen stays, a new one is chosen
async function again(win, made) {
  const list = listOf(win), name = list.querySelector('input').name, chosen = list.querySelector('input:checked')?.value ?? '';
  const answer = await fetch(list.dataset.pfSource, { credentials: 'same-origin', headers: { Accept: 'text/html' } });
  const fresh = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('.pf-list');
  if (!fresh) return;
  for (const input of fresh.querySelectorAll('input')) { input.name = name; input.checked = false; }
  const open = new Set([...list.querySelectorAll('details[open]')].map((d) => d.closest('.pf-item').querySelector('.pf-row').dataset.id));
  for (const d of fresh.querySelectorAll('details')) d.open = open.has(d.closest('.pf-item').querySelector('.pf-row').dataset.id);
  for (const old of list.querySelectorAll(':scope > .pf-item:not(.pf-none)')) old.remove();
  list.append(...[...fresh.children].map((n) => document.adoptNode(n)));
  const find = win.querySelector('[data-pf-find]');
  if (find) find.value = '';
  narrow(win, '');
  const field = fieldOf(win), inputs = [...list.querySelectorAll('input')];
  const now = inputs.find((i) => i.value === (made ?? chosen)) || (field ? inputs[0] : null);
  if (!now) return;
  now.checked = field !== null;
  for (let d = now.closest('details'); d; d = d.parentElement.closest('details')) d.open = true;
  now.closest('.pf-row').scrollIntoView({ block: 'center' });
  if (field) show(field); else now.focus();
}

document.addEventListener('click', (e) => {
  const at = e.target instanceof Element ? e.target : null;
  if (at?.closest('[data-pf-open]')) { open(at.closest('.pf')); return; }
  const win = at && winOf(at);
  if (!win) return;
  if ((at === win && fieldOf(win)) || at.closest('[data-pf-close]')) { win.close(); return; }
  const key = at.closest('button');
  if (key?.hasAttribute('data-pf-take')) choose(win, [...win.querySelectorAll('.pf-list input')].find((i) => i.value === key.dataset.pfTake));
  else if (key?.hasAttribute('data-pf-card')) lay(win, key.dataset.pfCard);
  else if (at.closest('.pf-row input:checked, .pf-row:has(input:checked)') && !at.matches('input')) taken(win);
});

document.addEventListener('change', (e) => {
  if (!(e.target instanceof HTMLInputElement) || !e.target.closest('.pf-list')) return;
  const win = winOf(e.target), field = fieldOf(win);
  if (field) show(field);
  taken(win);
});

document.addEventListener('input', (e) => { if (e.target instanceof Element && e.target.matches('[data-pf-find]')) { e.stopPropagation(); narrow(winOf(e.target), e.target.value); } }, true);

document.addEventListener('close', (e) => {
  if (!(e.target instanceof Element) || !e.target.matches('.pf-win')) return;
  const find = e.target.querySelector('[data-pf-find]');
  if (find) { find.value = ''; narrow(e.target, ''); }
  e.target.closest('.pf')?.querySelector('[data-pf-open]')?.focus();
}, true);

// arrows walk the rows without choosing, Enter chooses; in the search it takes the first hit and never sends the form
document.addEventListener('keydown', (e) => {
  const win = e.target instanceof Element ? winOf(e.target) : null;
  if (!win) return;
  const find = e.target.matches('[data-pf-find]'), row = e.target.matches('.pf-list input');
  if (!find && !row) return;
  if (e.key === 'Enter') { e.preventDefault(); if (row) choose(win, e.target); else if (e.target.value.trim()) choose(win, rowsSeen(win).find((i) => fold(i.closest('.pf-row').querySelector('.pf-name').textContent).includes(fold(e.target.value.trim())))); return; }
  if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
  e.preventDefault();
  const seen = rowsSeen(win), next = find ? 0 : seen.indexOf(e.target) + (e.key === 'ArrowDown' ? 1 : -1);
  if (next < 0) win.querySelector('[data-pf-find]')?.focus(); else seen[next]?.focus();
}, true);
