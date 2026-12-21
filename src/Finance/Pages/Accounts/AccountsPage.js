// Konten with script. 1. Remembers which groups are folded: the browser folds a group by itself (a details element), this only tells the server, so every device shows the same (without script a fold lasts until the page is left).
// 2. Adds the next page of accounts in place when the end of the list comes near: the "Mehr" link carries the address of the part that answers it (data-part); a group that goes on joins the card that stands. A failure leaves
// the real link, which still works.
import { fragment } from '../c/dom.js';

const template = document.querySelector('[data-fold] form');

function bind(wrap) {
  const group = wrap.querySelector('details');
  if (!template || !group) return;
  wrap.dataset.was = String(group.open);
  group.addEventListener('toggle', () => {
    if (String(group.open) === wrap.dataset.was) return;
    wrap.dataset.was = String(group.open);
    const data = new FormData(template);
    // a group whose key says "open" lists its open state (the group that starts folded)
    const folded = 'inverse' in wrap.dataset ? group.open : !group.open;
    data.set('group', wrap.dataset.group);
    data.set('folded', folded ? '1' : '0');
    fetch(template.action, { method: 'POST', body: data, redirect: 'manual', credentials: 'same-origin' }).catch(() => {});
  });
}

for (const wrap of document.querySelectorAll('div[data-group]:not([data-continued])')) bind(wrap);

let busy = false;
let watch = null;

async function more(link, fallback) {
  if (busy || !link?.isConnected) return;
  busy = true;
  try {
    const address = new URL(link.dataset.part, location.href);
    if (address.origin !== location.origin) throw new Error('accounts come from this server only');
    const answer = await fetch(address, { credentials: 'same-origin', headers: { 'X-Base-Part': '1', Accept: 'text/html' }, signal: AbortSignal.timeout(20000) });
    if (!answer.ok) throw new Error('status ' + answer.status);
    put(link.closest('.acc-more'), fragment(await answer.text()));
  } catch {
    watch?.disconnect();
    if (fallback && link.isConnected) location.assign(link.href);
  } finally {
    busy = false;
  }
}

function put(edge, piece) {
  const cards = [...document.querySelectorAll('div[data-group]:not([data-continued])')];
  const last = cards[cards.length - 1];
  // the rest of the group that stands last joins its card: its rows go in, its quiet head is not needed
  const rest = piece.querySelector('div[data-continued]');
  if (rest && last && rest.dataset.group === last.dataset.group) {
    last.querySelector('ul.list').append(...rest.querySelectorAll('ul.list > li'));
    rest.remove();
  }
  const next = piece.querySelector('.acc-more');
  next?.remove();
  edge.before(...piece.childNodes);
  for (const wrap of edge.parentElement.querySelectorAll('div[data-group]:not([data-continued])')) if (!wrap.dataset.was) bind(wrap);
  if (next) { edge.replaceWith(next); observe(); } else edge.remove();
}

function observe() {
  const link = document.querySelector('.acc-more a[data-part]');
  if (link && watch) watch.observe(link.closest('.acc-more'));
}

if (typeof IntersectionObserver === 'function') {
  watch = new IntersectionObserver((entries) => { for (const e of entries) if (e.isIntersecting) more(e.target.querySelector('a[data-part]'), false); }, { rootMargin: '0px 0px 600px 0px' });
  observe();
}

document.addEventListener('click', (e) => {
  const link = e.target.closest?.('.acc-more a[data-part]');
  if (!link || e.ctrlKey || e.metaKey || e.shiftKey || e.button) return;
  e.preventDefault();
  more(link, true);
});
