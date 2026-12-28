// The row and the chip of "the same payment?" and of a planned payment open their window over Start: the base's list row and chip only know links, so the mark is set as the link is pressed, before the dialog's own listener reads it.
// Without script the address is a page of the shell.
document.addEventListener('click', (e) => {
  const a = e.target instanceof Element ? e.target.closest('a[href^="/bookings/same/"], a[href^="/planned/"]') : null;
  if (a) a.setAttribute('data-dialog', '');
}, true);

// "Karte zusammenstellen": every choice posts the form in the background; only the picture, the list "Welche" and what is locked or hidden are taken from the answer, so nothing jumps and the focus and a typed name stay.
// A newer choice stops the post of an older one, so an answer never puts back what was chosen since. Without script the key "Vorschau" does the same as a page.
let asking, waiting;

const assets = (answer) => Promise.all(['X-Base-Styles', 'X-Base-Scripts'].flatMap((name) => (answer.headers.get(name) || '').split(',').map((u) => u.trim()).filter((u) => u.startsWith('/a/'))).map((url) => new Promise((done) => {
  const css = url.endsWith('.css');
  if (document.head.querySelector(css ? `link[href="${url}"]` : `script[src="${url}"]`)) { done(); return; }
  const el = document.createElement(css ? 'link' : 'script');
  if (css) { el.rel = 'stylesheet'; el.href = url; } else { el.type = 'module'; el.src = url; }
  el.onload = el.onerror = done;
  document.head.append(el);
})));

async function look(form) {
  asking?.abort();
  const mine = asking = new AbortController();
  const body = new URLSearchParams(new FormData(form));
  body.set('do', 'own');
  let next;
  try {
    const answer = await fetch(form.getAttribute('action'), { method: 'POST', body, credentials: 'same-origin', headers: { 'X-Base': '1', Accept: 'text/html' }, signal: mine.signal });
    if (!answer.ok) return;
    await assets(answer);
    next = new DOMParser().parseFromString(await answer.text(), 'text/html');
  } catch { return; }
  const fresh = next.getElementById('sp-make');
  if (!fresh || mine.signal.aborted || !form.isConnected) return;
  const take = (to, from) => to.replaceChildren(...[...from.childNodes].map((n) => document.importNode(n, true)));
  take(form.querySelector('[data-part="picture"]'), fresh.querySelector('[data-part="picture"]'));
  form.elements.namedItem('for').value = fresh.querySelector('input[name="for"]').value;
  for (const field of fresh.querySelectorAll('[data-field]')) {
    const live = form.querySelector(`[data-field="${field.dataset.field}"]`);
    live.hidden = field.hidden;
    const picks = field.querySelector('.sp-picks'), mineList = live.querySelector('.sp-picks');
    if (field.dataset.field === 'ids') {
      // another "Was": another list
      if (picks.dataset.for !== mineList.dataset.for) {
        take(mineList, picks);
        mineList.dataset.for = picks.dataset.for;
        const find = live.querySelector('.sp-find');
        find.value = '';
        find.hidden = field.querySelector('.sp-find').hidden;
        continue;
      }
    }
    for (const input of field.querySelectorAll('input[type="radio"], input[type="checkbox"]')) {
      const to = live.querySelector(`input[value="${CSS.escape(input.value)}"]`);
      if (to) { to.disabled = input.disabled; to.checked = input.hasAttribute('checked'); }
    }
  }
  form.elements.namedItem('title').placeholder = fresh.querySelector('input[name="title"]').placeholder;
  const apply = document.querySelector('button[value="own-apply"]');
  if (apply) apply.disabled = next.querySelector('button[value="own-apply"]').disabled;
}

const made = (e) => (e.target instanceof HTMLInputElement ? e.target.closest('#sp-make') : null);

// a group of the net worth and one thing of it are not chosen together
function oneOfBoth(form, box) {
  if (box.name !== 'ids' || !box.checked) return;
  const other = box.dataset.of ? `[value="${CSS.escape(box.dataset.of)}"]` : `[data-of="${CSS.escape(box.value)}"]`;
  for (const input of form.querySelectorAll(`input[name="ids"]${other}`)) input.checked = false;
}

document.addEventListener('change', (e) => { const form = made(e); if (form && !e.target.classList.contains('sp-find')) { oneOfBoth(form, e.target); clearTimeout(waiting); look(form); } });
document.addEventListener('input', (e) => {
  const form = made(e);
  if (!form) return;
  if (e.target.classList.contains('sp-find')) {
    const q = e.target.value.trim().toLocaleLowerCase();
    for (const pick of e.target.parentElement.querySelectorAll('.sp-pick:not([data-quick])')) pick.hidden = !pick.textContent.toLocaleLowerCase().includes(q);
  } else if (e.target.name === 'title' || e.target.name === 'target') {
    clearTimeout(waiting);
    waiting = setTimeout(() => look(form), 250);
  }
});
document.addEventListener('keydown', (e) => { if (e.key === 'Enter' && e.target instanceof HTMLInputElement && e.target.classList.contains('sp-find')) e.preventDefault(); });
// Enter in a field asks for the picture, it does not leave the window
document.addEventListener('submit', (e) => {
  if (e.target.id !== 'sp-make' || e.submitter?.value === 'own-apply') return;
  e.preventDefault();
  look(e.target);
}, true);

// the card that was added or changed has the focus (its address names it once)
function focusCard() {
  if (!location.search.includes('focus=')) return;
  const url = new URL(location.href);
  const card = document.querySelector(`.wb-card[data-id="${CSS.escape(url.searchParams.get('focus') || '')}"]`);
  if (!card) return;
  url.searchParams.delete('focus');
  history.replaceState(history.state, '', url);
  card.focus({ preventScroll: true });
  card.scrollIntoView({ block: 'center' });
}
new MutationObserver(focusCard).observe(document.body, { childList: true, subtree: true });
requestAnimationFrame(focusCard);
