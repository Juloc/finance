// Konten with script. 1. Remembers which groups are folded: the browser folds a group by itself (a details element), this only tells the server, so every device shows the same (without script the button of each group does it).
// 2. Adds the next page of accounts in place when the end of the list comes near: the "Mehr" link carries the address of the part that answers it (data-part); a group that goes on joins the card that stands. A failure leaves
// the real link, which still works.
const template = document.querySelector('.group-tools form');

function bind(group) {
  if (!template) return;
  group.dataset.was = String(group.open);
  group.addEventListener('toggle', () => {
    if (String(group.open) === group.dataset.was) return;
    group.dataset.was = String(group.open);
    const data = new FormData(template);
    // a group whose key says "open" lists its open state (the group that starts folded)
    const folded = 'inverse' in group.dataset ? group.open : !group.open;
    data.set('group', group.dataset.group);
    data.set('folded', folded ? '1' : '0');
    fetch(template.action, { method: 'POST', body: data, redirect: 'manual', credentials: 'same-origin' }).catch(() => {});
  });
}

for (const group of document.querySelectorAll('details.group-card[data-group]')) bind(group);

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
    const piece = document.createElement('template');
    piece.innerHTML = await answer.text();
    put(link.closest('.acc-more'), piece.content);
  } catch {
    watch?.disconnect();
    if (fallback && link.isConnected) location.assign(link.href);
  } finally {
    busy = false;
  }
}

function put(edge, piece) {
  const cards = [...document.querySelectorAll('.group-card[data-group]')].filter((card) => !card.classList.contains('continued'));
  const last = cards[cards.length - 1];
  // the rest of the group that stands last joins its card: its rows go in, its quiet head is not needed
  const rest = piece.querySelector('section.group-card.continued');
  if (rest && last && rest.dataset.group === last.dataset.group) {
    last.querySelector('.acc-rows').append(...rest.querySelectorAll('.acc-row'));
    rest.remove();
  }
  const next = piece.querySelector('.acc-more');
  next?.remove();
  edge.before(...piece.childNodes);
  for (const group of edge.parentElement.querySelectorAll('details.group-card[data-group]')) if (!group.dataset.was) bind(group);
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
