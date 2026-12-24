// Verträge with script: a link or a filter changes the list in place, without a load and without a jump (the address is the same as without script). The hints' answers post through the base's Swap.
const PART = '[data-swap="vt"]';

// the address of the filter form: what is chosen, without the empty choices
function addressOf(form) {
  const url = new URL(form.action, location.href);
  const query = new URLSearchParams();
  for (const [name, value] of new FormData(form)) if (value !== '') query.append(name, value);
  url.search = query;
  return url.pathname + url.search;
}

async function show(address) {
  const answer = await fetch(address, { headers: { Accept: 'text/html' }, credentials: 'same-origin' });
  if (!answer.ok || answer.redirected) { location.assign(address); return; }
  const next = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector(PART);
  const old = document.querySelector(PART);
  if (!next || !old) { location.assign(address); return; }
  const active = document.activeElement;
  const name = active && old.contains(active) ? active.getAttribute('name') : null;
  const at = name === 'q' ? active.selectionStart : null;
  old.replaceWith(document.importNode(next, true));
  history.replaceState(history.state, '', address);
  if (name === 'q') {
    const field = document.querySelector(`${PART} input[name="q"]`);
    field?.focus({ preventScroll: true });
    field?.setSelectionRange(at, at);
  }
}

// the links of the list, and those of the filter bar that take a filter off
document.addEventListener('click', (event) => {
  const link = event.target.closest?.(`a[data-vt], ${PART} .fbar a[href^="/contracts"]`);
  if (!link || event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
  event.preventDefault();
  show(link.getAttribute('href'));
});

// the order chosen
document.addEventListener('change', (event) => {
  const form = event.target.closest?.(`${PART} form.vt-form`);
  if (form && event.target.name !== 'q') show(addressOf(form));
});

// the search's form, and the filter bar's (its script submits on every change)
document.addEventListener('submit', (event) => {
  if (!event.target.matches?.(`${PART} form[method="get"]`)) return;
  event.preventDefault();
  show(addressOf(event.target));
});

let typing = 0;
document.addEventListener('input', (event) => {
  if (!event.target.matches?.(`${PART} input[name="q"]`)) return;
  clearTimeout(typing);
  const form = event.target.form;
  typing = setTimeout(() => show(addressOf(form)), 400);
});

// the month under the pointer or the keyboard is named in the line above the columns
function says(column) {
  const line = column.closest('.vt-year')?.querySelector('.vt-says');
  if (!line) return;
  line.dataset.was ??= line.innerHTML;
  const month = document.createElement('b'), sum = document.createElement('b');
  month.textContent = column.dataset.name;
  sum.textContent = column.dataset.value;
  line.replaceChildren(month, sum);
}

for (const type of ['pointerover', 'focusin']) {
  document.addEventListener(type, (event) => { const column = event.target.closest?.('.vt-col'); if (column) says(column); });
}
for (const type of ['pointerout', 'focusout']) {
  document.addEventListener(type, (event) => {
    const line = event.target.closest?.('.vt-year')?.querySelector('.vt-says');
    if (line?.dataset.was && !event.relatedTarget?.closest?.('.vt-col')) line.innerHTML = line.dataset.was;
  });
}
