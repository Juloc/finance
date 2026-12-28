// "Karte zusammenstellen": every choice posts the form in the background; only the picture, a field whose choices are others now and what is hidden are taken from the answer, so nothing jumps and the focus and a typed name stay.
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

const offered = (field) => [...field.querySelectorAll('option, input[type="radio"], input[type="checkbox"]')].map((o) => o.value).join('|');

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
  const source = form.elements.namedItem('for');
  if (source) source.value = fresh.querySelector('input[name="for"]').value;
  for (const field of fresh.querySelectorAll('[data-field]')) {
    const live = form.querySelector(`[data-field="${field.dataset.field}"]`);
    live.hidden = field.hidden;
    // other choices than before: the whole field; else only which one holds now (a way of showing that does not go is put right)
    if (offered(field) !== offered(live)) take(live, field);
    else for (const input of field.querySelectorAll('input[type="radio"][checked]')) live.querySelector(`input[value="${CSS.escape(input.value)}"]`).checked = true;
  }
  const title = form.elements.namedItem('title');
  if (title) title.placeholder = fresh.querySelector('input[name="title"]').placeholder;
  const apply = document.querySelector('button[value="own-apply"]');
  if (apply) apply.disabled = next.querySelector('button[value="own-apply"]').disabled;
}

const made = (e) => e.target.closest?.('#sp-make');

document.addEventListener('change', (e) => { const form = made(e); if (form) { clearTimeout(waiting); look(form); } });
document.addEventListener('input', (e) => {
  const form = made(e);
  if (form && (e.target.name === 'title' || e.target.name === 'target')) {
    clearTimeout(waiting);
    waiting = setTimeout(() => look(form), 250);
  }
});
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
  const card = document.querySelector(`.ge-card[data-id="${CSS.escape(url.searchParams.get('focus') || '')}"]`);
  if (!card) return;
  url.searchParams.delete('focus');
  history.replaceState(history.state, '', url);
  card.focus({ preventScroll: true });
  card.scrollIntoView({ block: 'center' });
}
new MutationObserver(focusCard).observe(document.body, { childList: true, subtree: true });
requestAnimationFrame(focusCard);

// "Anpassen" opens the cards of this window's width; without script the computer's, and the page has the keys for both
document.addEventListener('click', (e) => { const a = e.target.closest?.('a[href="/?edit=1"]'); if (a && innerWidth < 900) a.href = '/?edit=1&device=phone'; }, true);
