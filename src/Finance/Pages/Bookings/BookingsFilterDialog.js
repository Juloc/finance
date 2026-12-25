// The filter of Buchungen without a jump: a choice is a link to the same dialog with that choice made, and a day or an amount is a field of its form. The answer's pieces (data-piece) are put in place, so the row that is open, what is scrolled
// and the field being typed in stay. Everything waits its turn: a second tap acts on the answer of the first one. The lists load this script, since a dialog that opens over a page brings none.
const wide = matchMedia('(min-width: 860px)');
let turn = Promise.resolve(), waiting = 0;

// the keys that open it: the one over the list and the one in a phone's top bar
for (const key of document.querySelectorAll('a[href^="/bookings/filter?"]')) if (!key.closest('form.bf, dialog')) key.dataset.dialog = '';

const formOf = (el) => el instanceof Element ? el.closest('dialog.sheet')?.querySelector('form.bf') : null;
const isChoice = (a) => a?.pathname === '/bookings/filter' && !a.closest('.sheet-head');
/** The pieces of the dialog, with the sum in its head and the keys in its foot. */
const pieces = (sheet) => [...sheet.querySelectorAll('[data-piece], .bf-sum, .sheet-foot')];
const nameOf = (piece) => piece.dataset.piece ?? piece.className;

async function show(form, url) {
  const answer = await fetch(url, { headers: { Accept: 'text/html' } });
  const next = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('form.bf')?.closest('dialog');
  if (!answer.ok || !next) { location.assign(url); return; }
  const sheet = form.closest('dialog.sheet'), fresh = new Map(pieces(next).map((p) => [nameOf(p), p]));
  for (const piece of pieces(sheet)) {
    const now = fresh.get(nameOf(piece)), held = piece.contains(document.activeElement) ? document.activeElement : null;
    if (!now || held instanceof HTMLInputElement) continue;
    const at = held ? [...piece.querySelectorAll('a, button')].indexOf(held) : -1;
    piece.className = now.className;
    piece.replaceChildren(...now.childNodes);
    if (at >= 0) piece.querySelectorAll('a, button')[at]?.focus({ preventScroll: true });
  }
  const hint = sheet.querySelector('.bf-hint'), said = next.querySelector('.bf-hint');
  if (hint && said) hint.textContent = said.textContent;
  if (location.pathname === '/bookings/filter') history.replaceState(null, '', url);
  narrow(sheet);
}

// the search over the categories: a tile stays when its name or its parent's holds what is typed, and so does a chosen one
const plain = (text) => text.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '');
function narrow(sheet) {
  const field = sheet?.querySelector('.bf-find input');
  if (!field) return;
  field.parentElement.hidden = false;
  const asked = plain(field.value.trim());
  for (const tile of sheet.querySelectorAll('[data-piece=categories] .bf-tile')) tile.hidden = asked !== '' && !tile.classList.contains('on') && !plain(tile.querySelector('span:not([aria-hidden])')?.textContent ?? tile.textContent).includes(asked);
}
document.addEventListener('input', (e) => { if (e.target instanceof Element && e.target.closest('.bf-find')) narrow(e.target.closest('dialog.sheet')); });
document.addEventListener('keydown', (e) => { if (e.key === 'Enter' && e.target instanceof Element && e.target.closest('.bf-find')) e.preventDefault(); });
new MutationObserver(() => { const find = document.querySelector('dialog.sheet .bf-find[hidden]'); if (find) narrow(find.closest('dialog.sheet')); }).observe(document.body, { childList: true, subtree: true });
narrow(document.querySelector('dialog.sheet'));

const inTurn = (work) => { waiting++; turn = turn.then(work).catch(() => {}).finally(() => { waiting--; }); return turn; };

document.addEventListener('click', (e) => {
  const form = formOf(e.target);
  if (!form || e.button || e.ctrlKey || e.metaKey || e.shiftKey) return;
  const row = e.target.closest('.bf-row > summary')?.parentElement;
  if (row) {
    // beside the rows there is always one choice: the open row does not close, and the first one stands open when none is
    if (wide.matches && (row.open || (!form.querySelector('.bf-row[open]') && row === form.querySelector('.bf-row')))) e.preventDefault();
    return;
  }
  const link = e.target.closest('a[href]');
  if (!isChoice(link)) return;
  e.preventDefault(); e.stopPropagation();
  const piece = link.closest('[data-piece], .sheet-foot'), at = [...piece.querySelectorAll('a')].indexOf(link);
  inTurn(() => show(form, (link.isConnected ? link : piece.querySelectorAll('a')[at] ?? link).href));
}, true);

document.addEventListener('change', (e) => {
  const form = formOf(e.target);
  if (!form || !form.contains(e.target)) return;
  inTurn(() => {
    const asked = new URLSearchParams([...new FormData(form)].filter(([name, value]) => name !== 'go' && value));
    asked.set('part', e.target.closest('.bf-row')?.dataset.part ?? '');
    return show(form, '/bookings/filter?' + asked);
  });
});

document.addEventListener('submit', (e) => {
  if (!(e.target instanceof HTMLFormElement) || !e.target.matches('form.bf') || !waiting) return;
  e.preventDefault(); e.stopPropagation();
  turn.then(() => e.target.requestSubmit());
}, true);
