// Prognose with script: the pointer or a finger on the picture reads the nearest point, a sign or a figure its own. The server worked out and wrote every place and every word (data-points); this only moves the mark between those places and
// shows the words. What is open under "Eingerechnet" stays open when a switch swaps the page's parts, and the keys outside those parts follow the new address. Without script the picture, the figures and the folds are all there.
const open = new Set();
let read = null;

const words = (chart) => chart.dataset.words.split('|');
const points = (chart) => (chart.points ??= chart.dataset.points.split('~').map((p) => p.split('|')));

function line(name, amount, kind) {
  const row = document.createElement('div');
  if (kind) row.className = kind;
  for (const [tag, text] of [['span', name], ['b', amount]]) row.append(Object.assign(document.createElement(tag), { textContent: text }));
  return row;
}

function show(chart, at, first) {
  const all = points(chart), p = all[Math.min(at, all.length - 1)], w = words(chart), tip = chart.querySelector('.fc-tip'), svg = chart.querySelector('.fc-svg');
  const x = Number(p[0]) / 10, y = Number(p[1]) / 10;
  read = { at, first };
  chart.classList.add('fc-reading');
  const cursor = chart.querySelector('.fc-cursor'), mark = chart.querySelector('.fc-mark');
  cursor.setAttribute('x1', x + '%');
  cursor.setAttribute('x2', x + '%');
  mark.setAttribute('cx', x + '%');
  mark.setAttribute('cy', y + '%');

  const head = document.createElement('div');
  head.append(Object.assign(document.createElement('b'), { textContent: p[2] }), Object.assign(document.createElement('small'), { textContent: w[Number(p[3])] }));
  const rows = [head, Object.assign(document.createElement('strong'), { textContent: p[4] })];
  if (p[5]) rows.push(Object.assign(document.createElement('small'), { textContent: p[5] }));
  // the payment of the sign that was tapped stands before the others of its point, also when it is not among the largest
  let own = first;
  const mine = () => { if (own) rows.push(line(own.name, own.amount, own.amount.startsWith('+') ? 'fc-plus' : '')); own = null; };
  for (let i = 6; i < p.length; i += 3) {
    if (p[i] !== 's') mine();
    if (p[i] === 'n') rows.push(Object.assign(document.createElement('small'), { textContent: w[6].replace('{n}', p[i + 1]) }));
    else if (!(first && p[i + 1] === first.name)) rows.push(line(p[i + 1], p[i + 2], { s: 'fc-stat', p: 'fc-plus', m: '' }[p[i]]));
  }
  mine();
  tip.replaceChildren(...rows);
  tip.hidden = false;

  const box = svg.getBoundingClientRect(), around = chart.getBoundingClientRect();
  const px = box.left - around.left + box.width * x / 100, py = box.top - around.top + box.height * y / 100;
  const left = px > around.width / 2 ? px - tip.offsetWidth - 14 : px + 14, top = py > around.height / 2 ? py - tip.offsetHeight - 26 : py + 18;
  tip.style.left = Math.max(2, Math.min(left, around.width - tip.offsetWidth - 2)) + 'px';
  tip.style.top = Math.max(2, Math.min(top, around.height - tip.offsetHeight)) + 'px';
}

function hide() {
  read = null;
  for (const chart of document.querySelectorAll('.fc-reading')) { chart.classList.remove('fc-reading'); chart.querySelector('.fc-tip').hidden = true; }
}

const sign = (el) => (el ? { name: el.dataset.name, amount: el.dataset.amount } : null);

function under(chart, event) {
  const on = event.target.closest('.fc-sign');
  if (on) { show(chart, Number(on.dataset.point), sign(on)); return; }
  const box = chart.querySelector('.fc-svg').getBoundingClientRect(), x = (event.clientX - box.left) / box.width * 1000;
  let best = 0;
  points(chart).forEach((p, i, all) => { if (Math.abs(p[0] - x) < Math.abs(all[best][0] - x)) best = i; });
  show(chart, best, null);
}

const chartOf = (event) => (event.target instanceof Element ? event.target.closest('.fc-chart') : null);

document.addEventListener('pointermove', (e) => { const chart = chartOf(e); if (chart) under(chart, e); else if (e.pointerType === 'mouse' && read) hide(); });
document.addEventListener('pointerdown', (e) => { const chart = chartOf(e); if (chart) under(chart, e); else if (!(e.target instanceof Element && e.target.closest('.fc-figures'))) hide(); });

// a sign, and a figure above the picture, are keys: they show their point
function press(event) {
  const el = event.target instanceof Element ? event.target.closest('.fc-sign[role=button], .fc-figures [role=button]') : null;
  if (!el || (event.type === 'keydown' && event.key !== 'Enter' && event.key !== ' ')) return;
  event.preventDefault();
  show(document.querySelector('.fc-chart'), Number(el.dataset.point), sign(el.matches('.fc-sign') ? el : null));
}
document.addEventListener('click', press);
document.addEventListener('keydown', press);

document.addEventListener('toggle', (e) => {
  const kind = e.target instanceof Element && e.target.matches('.fc-play details') ? e.target.dataset.kind : null;
  if (kind) { if (e.target.open) open.add(kind); else open.delete(kind); }
}, true);

function ready() {
  for (const el of document.querySelectorAll('.fc-sign, .fc-figures [data-point]')) { el.setAttribute('role', 'button'); el.setAttribute('tabindex', '0'); }
  for (const own of document.querySelectorAll('.fc-head a[href^="/forecast/choose/"]')) own.setAttribute('data-dialog', '');      // the base's Capsule only knows links
  for (const fold of document.querySelectorAll('.fc-play details')) { if (fold.open) open.add(fold.dataset.kind); else if (open.has(fold.dataset.kind)) fold.open = true; }
}
ready();

document.addEventListener('base-swapped', () => {
  read = null;
  ready();
  const state = document.querySelector('.fc-play input[name=q]')?.value ?? '';
  for (const link of document.querySelectorAll('a[href^="/forecast/choose/"]')) {
    const to = new URL(link.href);
    if (state) to.searchParams.set('q', state); else to.searchParams.delete('q');
    link.setAttribute('href', to.pathname + to.search);
  }
});
