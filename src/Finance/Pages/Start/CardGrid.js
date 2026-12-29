// Arranging the cards of Start (CardGridEdit). A card is dragged at once with a mouse and after a short hold with a finger; the others make room while it is carried, its edges and its corner set its size, and what is let go is kept at once: one post
// after the other, each the same step the server works out by itself (BoardGrid.Place), so what is seen is what is kept. The store narrows while one types and a card is dragged out of it onto the board.
// Everything listens on the document, so it works for a board that comes in later.
import { dragGesture } from '../c/Drag.js';
import { announce, fold } from '../c/dom.js';

const EDGE = 80, STEP = 14, GAP = 14;
const still = matchMedia('(prefers-reduced-motion: reduce)');
const say = (ge, key, words) => announce((ge.dataset[key] || '').replace(/\{(\w+)\}/g, (m, k) => words[k] ?? m));
const boardOf = (ge) => ge.querySelector('.ge-board');
const columns = (ge) => (ge.dataset.device === 'phone' ? 2 : 4);
const read = (ge) => [...boardOf(ge).querySelectorAll('.ge-card')].map((el) => ({ id: el.dataset.id, row: +el.dataset.row, col: +el.dataset.col, w: +el.dataset.w, h: +el.dataset.h, el }));

// ---- where the cards go: BoardGrid.Place ----
// rows says of each row of the answer which row it was, or that it is a new one before that row
function tidy(cards, was) {
  cards.sort((a, b) => a.row - b.row || a.col - b.col);
  const rows = [...new Set(cards.map((c) => c.row))];
  return { cards: cards.map((c) => ({ ...c, row: rows.indexOf(c.row) })), rows: rows.map(was) };
}

function place(cards, card, row, col, insert, cols) {
  const from = cards.find((c) => c.id === card.id);
  const others = cards.filter((c) => c.id !== card.id);
  const last = cards.length ? Math.max(...cards.map((c) => c.row)) + 1 : 0;
  row = Math.min(Math.max(row, 0), last);
  card = { ...card, row, col: Math.min(Math.max(col, 0), cols - card.w) };
  const plain = (n) => ({ row: n, insert: false });
  if (insert) return tidy([...others.map((c) => (c.row >= row ? { ...c, row: c.row + 1 } : c)), card], (n) => (n === row ? { row, insert: true } : plain(n > row ? n - 1 : n)));
  const line = others.filter((c) => c.row === row).sort((a, b) => a.col - b.col);
  const rest = others.filter((c) => c.row !== row);
  const sum = (list) => list.reduce((n, c) => n + c.w, 0);
  if (sum(line) + card.w <= cols) {
    const along = from && from.row === row && from.w === card.w ? Math.sign(card.col - from.col) : 0;
    line.splice(line.filter((c) => (along > 0 ? 2 * c.col + c.w <= 2 * (card.col + card.w) : along < 0 ? 2 * c.col + c.w < 2 * card.col : 2 * c.col + c.w < 2 * card.col + card.w)).length, 0, card);
    const at = line.map((c) => c.col);
    for (let i = 1; i < at.length; i++) at[i] = Math.max(at[i], at[i - 1] + line[i - 1].w);
    for (let i = at.length - 1, end = cols; i >= 0; end = at[i--]) at[i] = Math.min(at[i], end - line[i].w);
    return tidy([...rest, ...line.map((c, i) => ({ ...c, col: at[i] }))], plain);
  }
  const under = line.filter((c) => c.col < card.col + card.w && c.col + c.w > card.col);
  const stay = line.filter((c) => !under.includes(c));
  if (from && sum(under) <= from.w && (from.row !== row || from.col >= card.col + card.w || from.col + from.w <= card.col)) {
    let next = from.col;
    const moved = under.map((c) => { const to = { ...c, row: from.row, col: next }; next += c.w; return to; });
    return tidy([...rest, ...moved, ...stay, card], plain);
  }
  return tidy([...rest.map((c) => (c.row > row ? { ...c, row: c.row + 1 } : c)), ...stay, card, ...under.map((c) => ({ ...c, row: row + 1 }))], (n) => (n === row + 1 ? { row: row + 1, insert: true } : plain(n > row ? n - 1 : n)));
}

// ---- what is seen: each card glides to its new place ----
function paint(ge, cards) {
  const before = still.matches ? null : new Map(cards.map((c) => [c, c.el.getBoundingClientRect()]));
  for (const c of cards) {
    Object.assign(c.el.style, { gridRow: c.row + 1, gridColumn: `${c.col + 1} / span ${c.w}` });
    Object.assign(c.el.dataset, { row: c.row, col: c.col, w: c.w, h: c.h });
    c.el.classList.toggle('gr-high', c.h > 0);
    c.el.style.setProperty('--gr-h', c.h);
    for (const key of c.el.querySelectorAll('.ge-size')) key.setAttribute('aria-pressed', +key.value === c.w);
  }
  if (!before) return;
  for (const c of cards) {
    const a = before.get(c), b = c.el.getBoundingClientRect();
    if (a.width && (Math.abs(a.left - b.left) > 1 || Math.abs(a.top - b.top) > 1)) c.el.animate([{ transform: `translate(${a.left - b.left}px, ${a.top - b.top}px)` }, { transform: 'none' }], { duration: 190, easing: 'cubic-bezier(.2,.8,.2,1)' });
  }
}

// reading order in the page too, for a reader and for the tab key
const settle = (ge) => boardOf(ge).append(...read(ge).sort((a, b) => a.row - b.row || a.col - b.col).map((c) => c.el));

// ---- what is kept: one post after the other ----
let line = Promise.resolve();
function keep(ge, fields) {
  const body = new URLSearchParams({ device: ge.dataset.device, ...fields });
  if (ge.dataset.token) body.set(tokenName(ge), ge.dataset.token);
  return (line = line.then(async () => {
    const answer = await fetch('/', { method: 'POST', body, credentials: 'same-origin', headers: { 'X-Base': '1', 'X-Base-Dialog': '1' } }).catch(() => null);
    if (answer?.status === 204) return answer.headers.get('X-Base-Location');
    location.reload();                    // refused or offline: the page shows what is kept
    return null;
  }));
}
const tokenName = (ge) => ge.querySelector('form input[type="hidden"]').name;

// the board and the store anew, after a card came from the store
async function anew(ge, id) {
  const answer = await fetch(`/?edit=1&device=${ge.dataset.device}`, { credentials: 'same-origin', headers: { Accept: 'text/html' } }).catch(() => null);
  const next = answer?.ok && new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('.ge');
  if (!next) { location.reload(); return; }
  boardOf(ge).replaceWith(document.importNode(boardOf(next), true));
  const list = ge.querySelector('.ge-store-list'), top = list.scrollTop, left = list.scrollLeft;
  list.replaceWith(document.importNode(next.querySelector('.ge-store-list'), true));
  ge.querySelector('.ge-store-list').scrollTo(left, top);
  find(ge.querySelector('[data-ge-find]'));
  const card = boardOf(ge).querySelector(`[data-id="${CSS.escape(id)}"]`);
  card?.scrollIntoView({ block: 'nearest', behavior: still.matches ? 'auto' : 'smooth' });
  card?.focus({ preventScroll: true });
  if (!still.matches) card?.animate([{ opacity: 0, transform: 'scale(.86)' }, { opacity: 1, transform: 'none' }], { duration: 320, easing: 'cubic-bezier(.2,.9,.3,1.15)' });
}

function put(ge, id, to, w, h) {
  const cards = read(ge), card = cards.find((c) => c.id === id);
  if (!card) return Promise.resolve();
  paint(ge, place(cards, { ...card, w: w ?? card.w, h: h ?? card.h }, to.row, to.col, to.insert ?? false, columns(ge)).cards);
  settle(ge);
  return keep(ge, { do: 'place', id, row: to.row, col: to.col, width: w ?? card.w, height: h ?? card.h, ...(to.insert ? { insert: '1' } : {}) });
}

// ---- carrying ----
// the row and column under the pointer, in terms of the board as it was before; null: none, or where the card is already
function spot(ge, drag, p) {
  const board = boardOf(ge), box = board.getBoundingClientRect(), y = p.y - box.top, x = p.x - box.left;
  const cols = columns(ge), gap = parseFloat(getComputedStyle(board).columnGap) || 0, step = (box.width + gap) / cols;
  if (x < -40 || x > box.width + 40 || y < -60 || y > box.height + 90) return null;
  const col = Math.min(Math.max(Math.floor(x / step) - drag.grip, 0), cols - drag.w);
  // the rows as they are now; offsets, not rects: the cards are still gliding
  const rows = [];
  for (const c of drag.now.cards) {
    const top = c.el.offsetTop - board.offsetTop, r = (rows[c.row] ??= { top, bottom: top });
    r.bottom = Math.max(r.bottom, top + c.el.offsetHeight);
  }
  if (!rows.length) return { row: 0, col: 0, insert: true };
  for (let i = 0; i < rows.length; i++) {
    const was = drag.now.rows[i];
    if (y < rows[i].top + GAP) return { row: was.row, col, insert: true };
    if (y <= rows[i].bottom - GAP) return { ...was, col };
  }
  const end = drag.now.rows.at(-1);
  return { row: end.insert ? end.row : end.row + 1, col, insert: true };
}

function carry(ge, drag, p) {
  Object.assign(drag.hand.style, { translate: `${p.x - drag.dx}px ${p.y - drag.dy}px` });
  const to = spot(ge, drag, p);
  if (!to) { if (drag.fresh && drag.to) { drag.to = null; drag.card.el.remove(); drag.now = { cards: drag.cards, rows: drag.home }; paint(ge, drag.cards); } drag.hand.classList.toggle('ge-out', drag.fresh); return; }
  drag.hand.classList.remove('ge-out');
  if (drag.to && drag.to.row === to.row && drag.to.col === to.col && drag.to.insert === to.insert) return;
  // a row that grows or shrinks may slide under a pointer that rests: a new place needs a real move
  if (drag.to && Math.hypot(p.x - drag.last.x, p.y - drag.last.y) < 9) return;
  drag.last = { x: p.x, y: p.y };
  drag.to = to;
  if (drag.fresh && !drag.card.el.isConnected) boardOf(ge).append(drag.card.el);
  drag.now = place(drag.cards, drag.card, to.row, to.col, to.insert, columns(ge));
  paint(ge, drag.now.cards);
}

function lift(e, ge, source, offer) {
  let drag = null, frame = 0;
  const p0 = { x: e.clientX, y: e.clientY };
  dragGesture(e, {
    hold: 300,
    onStart(p) {
      const cards = read(ge), box = source.getBoundingClientRect(), hand = source.cloneNode(true);
      hand.classList.add('ge-hand');
      hand.removeAttribute('id'); hand.removeAttribute('tabindex');
      Object.assign(hand.style, { width: `${box.width}px`, gridRow: '', gridColumn: '' });
      document.body.append(hand);
      const board = boardOf(ge).getBoundingClientRect(), home = [...new Set(cards.map((c) => c.row))].map((row) => ({ row, insert: false }));
      let card = cards.find((c) => c.el === source);
      if (offer) {
        const el = document.createElement('div');
        el.className = 'gr-card ge-card ge-hole ge-new';
        card = { id: '', row: 0, col: 0, w: Math.min(+offer.dataset.w, columns(ge)), h: 0, el };
      }
      drag = { cards, card, w: card.w, fresh: !!offer, hand, dx: p0.x - box.left, dy: Math.min(p0.y - box.top, 280), to: null, last: p0, home, now: { cards, rows: home }, at: p,
        grip: offer ? 0 : Math.min(Math.max(Math.floor((p0.x - box.left) / ((board.width + 12) / columns(ge))), 0), card.w - 1) };
      if (!offer) { drag.to = { row: card.row, col: card.col, insert: false }; source.classList.add('ge-hole'); }
      ge.classList.add('ge-carry');
      const scroll = () => {
        const by = drag.at.y < EDGE ? -STEP : drag.at.y > innerHeight - EDGE ? STEP : 0;
        if (by) { const y = scrollY; scrollBy(0, by); if (scrollY !== y) carry(ge, drag, drag.at); }
        frame = requestAnimationFrame(scroll);
      };
      frame = requestAnimationFrame(scroll);
      carry(ge, drag, p);
    },
    onMove(p) { drag.at = p; carry(ge, drag, p); },
    onEnd(p, cancelled) {
      cancelAnimationFrame(frame);
      drag.hand.remove();
      ge.classList.remove('ge-carry');
      source.classList.remove('ge-hole');
      const { to, card, cards } = drag;
      if (offer) {
        if (cancelled || !to) { card.el.remove(); paint(ge, cards); return; }
        settle(ge);
        ge.classList.remove('ge-open');
        keep(ge, { do: 'add', kind: offer.dataset.kind, row: to.row, col: to.col, width: card.w, ...(to.insert ? { insert: '1' } : {}) }).then((where) => { if (where) anew(ge, new URLSearchParams(where.split('?')[1]).get('focus') || ''); });
        return;
      }
      if (cancelled) { paint(ge, cards); return; }
      const now = drag.now.cards.find((c) => c.id === card.id);
      source.focus({ preventScroll: true });
      if (drag.now.cards.every((c) => { const b = cards.find((x) => x.id === c.id); return b.row === c.row && b.col === c.col; })) { paint(ge, cards); return; }
      settle(ge);
      say(ge, 'moved', { name: source.dataset.name, row: now.row + 1, col: now.col + 1 });
      keep(ge, { do: 'place', id: card.id, row: to.row, col: to.col, width: card.w, ...(to.insert ? { insert: '1' } : {}) });
    },
  });
}

// an edge or the corner: a frame follows the pointer, the same in both directions, and the card itself stands in it at the size it would have, whole columns and steps of 40 px, laid out as it will be. Near the height of
// what it shows it is as high as that
const HIGH = 40, LOW = 3, TOP = 20;
function pull(e, ge, el, side) {
  const cards = read(ge), card = cards.find((c) => c.el === el), cols = columns(ge), frame = document.createElement('span');
  const board = boardOf(ge), gap = parseFloat(getComputedStyle(board).columnGap) || 0, step = (board.getBoundingClientRect().width + gap) / cols;
  const was = el.getBoundingClientRect(), p0 = { x: e.clientX, y: e.clientY };
  let { w, h } = card, all = 0;
  const show = () => paint(ge, place(cards, { ...card, w, h }, card.row, card.col, false, cols).cards);
  frame.className = 'ge-line';
  dragGesture(e, {
    hold: 0,
    onStart() {
      // how high it is by itself
      el.classList.remove('gr-high'); el.style.alignSelf = 'start';
      all = el.offsetHeight;
      el.classList.toggle('gr-high', card.h > 0); el.style.alignSelf = '';
      el.classList.add('ge-pulled');
      el.append(frame);
      document.documentElement.style.cursor = getComputedStyle(e.target).cursor;
    },
    onMove(p) {
      let nw = w, nh = h;
      if (side.includes('w')) {
        const wide = Math.max(was.width + p.x - p0.x, 90);
        frame.style.width = `${wide}px`;
        nw = Math.min(Math.max(Math.round((wide + gap) / step), 1), cols - card.col);
      }
      if (side.includes('h') && (side === 'h' || h !== card.h || Math.abs(p.y - p0.y) > 6)) {
        const high = Math.max(was.height + p.y - p0.y, 60);
        frame.style.height = `${high}px`;
        nh = Math.abs(high - all) < HIGH / 2 ? 0 : Math.min(Math.max(Math.round(high / HIGH), LOW), TOP);
      }
      if (nw !== w || nh !== h) { w = nw; h = nh; show(); }
    },
    onEnd(p, cancelled) {
      document.documentElement.style.cursor = '';
      el.classList.remove('ge-pulled');
      frame.remove();
      if (cancelled) { ({ w, h } = card); show(); return; }
      if (w === card.w && h === card.h) return;
      settle(ge);
      say(ge, 'sized', { name: el.dataset.name, w });
      keep(ge, { do: 'place', id: card.id, row: card.row, col: card.col, width: w, height: h }).then(() => fresh(ge, card.id));
    },
  });
}

// what a card shows depends on its size (more rows, a higher picture): the server draws it anew once the size is kept
async function fresh(ge, id) {
  const answer = await fetch(`/?edit=1&device=${ge.dataset.device}`, { credentials: 'same-origin', headers: { Accept: 'text/html' } }).catch(() => null);
  const at = `.ge-board [data-id="${CSS.escape(id)}"]`;
  const next = answer?.ok && new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector(`${at} > .ge-body`);
  const card = ge.querySelector(at);
  // another change came meanwhile: its own answer draws the card
  if (next && card && !card.classList.contains('ge-pulled')) card.querySelector(':scope > .ge-body').replaceWith(document.importNode(next, true));
}

document.addEventListener('pointerdown', (e) => {
  const ge = e.target.closest?.('.ge');
  if (!ge || e.button) return;
  const card = e.target.closest('.ge-card');
  const edge = e.target.closest('.ge-pull');
  if (edge) { e.preventDefault(); pull(e, ge, card, edge.dataset.pull); return; }
  if (e.target.closest('button, a, input')) return;
  const offer = e.target.closest('.ge-offer');
  if (!card && !offer) return;
  if (e.pointerType === 'mouse') e.preventDefault();
  lift(e, ge, card ?? offer, card ? null : offer);
});
document.addEventListener('dragstart', (e) => { if (e.target.closest?.('.ge')) e.preventDefault(); });

// a size, a step or a card out of the store without leaving the page; removing is a page's own post, so its message has "Undo"
document.addEventListener('submit', (e) => {
  const ge = e.target.closest?.('.ge');
  if (!ge) return;
  const what = e.target.elements.namedItem('do').value;
  if (what === 'width') {
    e.preventDefault();
    const el = e.target.closest('.ge-card'), w = +e.submitter.value;
    if (+el.dataset.w === w) return;
    put(ge, el.dataset.id, { row: +el.dataset.row, col: +el.dataset.col }, w).then(() => fresh(ge, el.dataset.id));
    say(ge, 'sized', { name: el.dataset.name, w });
  } else if (what === 'add') {
    e.preventDefault();
    const offer = e.target.closest('.ge-offer');
    ge.classList.remove('ge-open');
    keep(ge, { do: 'add', kind: offer.dataset.kind }).then((where) => { if (where) anew(ge, new URLSearchParams(where.split('?')[1]).get('focus') || ''); });
  }
}, true);

document.addEventListener('keydown', (e) => {
  const card = e.target.closest?.('.ge-card');
  if (!card || card !== e.target || e.altKey || e.ctrlKey || e.metaKey) { if (e.key === 'Escape') document.querySelector('.ge.ge-open:not(.ge-carry)')?.classList.remove('ge-open'); return; }
  const ge = card.closest('.ge'), at = { row: +card.dataset.row, col: +card.dataset.col }, w = +card.dataset.w, cols = columns(ge);
  const move = { ArrowLeft: { col: at.col - 1 }, ArrowRight: { col: at.col + 1 }, ArrowUp: { row: at.row - 1 }, ArrowDown: { row: at.row + 1 } }[e.key];
  if (move && e.shiftKey) {
    // with Shift the arrows change the size
    e.preventDefault();
    const nw = Math.min(Math.max(w + (move.col ?? at.col) - at.col, 1), cols - at.col), by = (move.row ?? at.row) - at.row;
    const nh = by ? Math.min(Math.max((+card.dataset.h || Math.round(card.offsetHeight / HIGH)) + by, LOW), TOP) : +card.dataset.h;
    if (nw === w && nh === +card.dataset.h) return;
    put(ge, card.dataset.id, at, nw, nh).then(() => fresh(ge, card.dataset.id));
    say(ge, 'sized', { name: card.dataset.name, w: nw });
  } else if (move) {
    e.preventDefault();
    const to = { ...at, ...move };
    if (to.col < 0 || to.col + w > cols || to.row < 0) return;
    put(ge, card.dataset.id, to);
    say(ge, 'moved', { name: card.dataset.name, row: +card.dataset.row + 1, col: +card.dataset.col + 1 });
  } else if ((e.key === '+' || e.key === '-') && w + (e.key === '+' ? 1 : -1) >= 1 && w + (e.key === '+' ? 1 : -1) <= cols) { e.preventDefault(); put(ge, card.dataset.id, at, w + (e.key === '+' ? 1 : -1)); } else if (e.key === 'Delete') {
    e.preventDefault();
    [...card.querySelectorAll('form')].find((f) => f.elements.namedItem('do').value === 'remove').requestSubmit();
  } else return;
  card.focus({ preventScroll: true });
  card.scrollIntoView({ block: 'nearest' });
});

// ---- the store ----
function find(input) {
  const q = fold(input.value.trim()), list = input.closest('.ge-store').querySelector('.ge-store-list');
  let n = 0;
  for (const offer of list.querySelectorAll('.ge-offer')) { offer.hidden = !fold(offer.dataset.name).includes(q); if (!offer.hidden) n++; }
  list.querySelector('.ge-none').hidden = n > 0;
}
document.addEventListener('input', (e) => { if (e.target.matches?.('[data-ge-find]')) find(e.target); });
document.addEventListener('click', (e) => {
  if (e.target.closest?.('[data-ge-close]')) { e.target.closest('.ge').classList.remove('ge-open'); return; }
  const key = e.target.closest?.('a[href="#ge-store"]');
  if (!key) return;
  e.preventDefault();
  const ge = document.querySelector('.ge');
  ge.classList.toggle('ge-open');
  if (ge.classList.contains('ge-open') && matchMedia('(pointer: fine)').matches) ge.querySelector('[data-ge-find]').focus();
});
