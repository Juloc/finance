import { busy } from './BankScript.js';

busy();

// The search of the list of banks, live: as the person types, the page asks the server for the same address with the new search and swaps the box of results.
// The server is the one that searches (the list is long and shown in part); without script the "Anzeigen" button does the same with a reload. A failure leaves the list as it was.
const form = document.querySelector('main form[method="get"]');
const box = document.getElementById('bank-results');
const input = form?.querySelector('input[name="q"]');

if (form && box && input) {
  let timer = null;
  let running = null;

  async function search() {
    running?.abort();
    running = new AbortController();
    const address = new URL(form.action, location.href);
    for (const [name, value] of new FormData(form)) if (typeof value === 'string' && name !== '_') address.searchParams.set(name, value);
    try {
      const answer = await fetch(address, { credentials: 'same-origin', headers: { Accept: 'text/html' }, signal: AbortSignal.any([running.signal, AbortSignal.timeout(15000)]) });
      if (!answer.ok) return;
      const next = new DOMParser().parseFromString(await answer.text(), 'text/html').getElementById('bank-results');
      if (!next) return;
      box.replaceChildren(...next.childNodes);
      history.replaceState(null, '', address.pathname + address.search);
    } catch {
      // the list stays as it was; the button still works
    }
  }

  input.addEventListener('input', () => {
    clearTimeout(timer);
    timer = setTimeout(search, 250);
  });
  form.addEventListener('change', () => { clearTimeout(timer); search(); });
  form.addEventListener('submit', (e) => {
    e.preventDefault();
    clearTimeout(timer);
    search();
  });
}
