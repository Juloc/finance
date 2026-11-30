/* A line chart that knows gaps, negative values and a zero line, for the net worth (PAGES.md "Vermögen").
 *
 * STOPGAP until the base has it (CODE-07): the base's chart() of 0.4.12 is a stacked area of positive values and draws a missing number as 0, which would draw a day without a rate as a dip to
 * zero (ARCHITECTURE 15.2: a gap is a gap). The base chief chat was told what the base should add: a line (and area) chart with a null as a gap, negative values with a zero line, a dashed
 * segment and a band, small labelled markers on the line, and a way to draw some segments quieter (a day that is only back-cast). When it exists this file goes and the page uses chart().
 * Built only from tokens (COLOR-01), through the DOM (SEC-05); the hover box and the arrow keys work like the base's chart. */
import { t, fmtDay, locale } from '/base/i18n.js';
import { h } from '/base/base.js';
import { fmtMoney } from '/lib.js';

const NS = 'http://www.w3.org/2000/svg';
const sv = (tag, attrs = {}) => { const el = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v); return el; };
const compact = (n, currency) => new Intl.NumberFormat(locale(), { style: 'currency', currency, notation: 'compact', maximumFractionDigits: 0 }).format(n);
const num = (n) => (Math.round(n * 100) / 100).toString();

/** points: [{ day, total? (a string; none is a gap), measured }], starts: [{ day, name }]. Returns { el, update(points, starts, currency) }. */
export function lineChart({ label, height = 190 }) {
  let points = [], starts = [], currency = 'EUR', at = -1;
  const svg = sv('svg', { class: 'wc-svg', viewBox: '0 0 100 100', preserveAspectRatio: 'none', 'aria-hidden': 'true', focusable: 'false' });
  const yLabels = h('div', { class: 'wc-y', 'aria-hidden': 'true' });
  const axis = h('div', { class: 'wc-axis', 'aria-hidden': 'true' });
  const marks = h('div', { class: 'wc-marks', 'aria-hidden': 'true' });
  const cursor = h('div', { class: 'wc-cursor', hidden: true });
  const tip = h('div', { class: 'wc-tip', hidden: true, role: 'status' });
  const empty = h('p', { class: 'wc-empty', hidden: true, text: t('wealth.chartEmpty') });
  const summary = h('p', { class: 'sr-only' });
  const plot = h('div', { class: 'wc-plot', tabindex: '0', role: 'group', 'aria-label': label }, yLabels, svg, marks, cursor, tip, empty);
  plot.style.setProperty('--wc-h', height + 'px');
  const el = h('div', { class: 'wc' }, summary, plot, axis);

  const value = (p) => (p.total === undefined || p.total === null ? null : Number(p.total));
  function render() {
    svg.replaceChildren(); yLabels.replaceChildren(); axis.replaceChildren(); marks.replaceChildren();
    hideTip();
    const vals = points.map(value).filter((v) => v !== null);
    empty.hidden = vals.length > 0;
    summary.textContent = vals.length ? t('wealth.chartSummary', { from: fmtDay(points[0].day), to: fmtDay(points[points.length - 1].day), low: fmtMoney(Math.min(...vals), currency), high: fmtMoney(Math.max(...vals), currency) }) : t('wealth.chartEmpty');
    if (!vals.length) return;
    let lo = Math.min(...vals), hi = Math.max(...vals);
    if (lo === hi) { lo -= 1; hi += 1; }
    const pad = (hi - lo) * 0.08;
    lo -= pad; hi += pad;
    const n = points.length;
    const x = (i) => (n === 1 ? 50 : (i / (n - 1)) * 100);
    const y = (v) => 96 - ((v - lo) / (hi - lo)) * 92;
    // faint guide lines and their labels; a zero line when the figures cross it
    for (const g of [lo + (hi - lo) * 0.12, lo + (hi - lo) * 0.5, lo + (hi - lo) * 0.88]) {
      svg.append(sv('line', { class: 'wc-guide', x1: 0, x2: 100, y1: num(y(g)), y2: num(y(g)) }));
      const l = h('span', { class: 'wc-y-label', text: compact(g, currency) });
      l.style.top = num(y(g)) + '%';
      yLabels.append(l);
    }
    if (lo < 0 && hi > 0) svg.append(sv('line', { class: 'wc-zero', x1: 0, x2: 100, y1: num(y(0)), y2: num(y(0)) }));
    // a run of days with a figure is one line; a day without one ends it (never a dip to zero); a stretch that is only back-cast is quieter
    const draw = (from, to, measured) => {
      const d = [];
      for (let i = from; i <= to; i++) d.push((d.length ? 'L' : 'M') + num(x(i)) + ' ' + num(y(value(points[i]))));
      svg.append(sv('path', { class: 'wc-line' + (measured ? '' : ' estimate'), d: d.join(' '), fill: 'none' }));
    };
    let i = 0;
    while (i < n) {
      if (value(points[i]) === null) { i++; continue; }
      let j = i;
      while (j + 1 < n && value(points[j + 1]) !== null) j++;
      if (i === j) svg.append(sv('circle', { class: 'wc-dot', cx: num(x(i)), cy: num(y(value(points[i]))), r: 0.9 }));
      // a stretch whose days were all measured is drawn in full, the rest quieter
      let k = i;
      while (k < j) {
        const full = points[k].measured && points[k + 1].measured;
        let e = k + 1;
        while (e < j && (points[e].measured && points[e + 1].measured) === full) e++;
        draw(k, e, full);
        k = e;
      }
      i = j + 1;
    }
    // the days an account joined
    for (const st of starts) {
      const idx = points.findIndex((p) => p.day >= st.day && value(p) !== null);
      if (idx < 0) continue;
      const m = h('span', { class: 'wc-mark', title: t('wealth.startsOn', { name: st.name, day: fmtDay(st.day) }) });
      m.style.left = num(x(idx)) + '%'; m.style.top = num(y(value(points[idx]))) + '%';
      marks.append(m);
    }
    const step = Math.max(1, Math.ceil(n / 3));
    for (let k = 0; k < n; k += step) { const l = h('span', { text: fmtDay(points[k].day, n > 120 ? { month: 'short', year: '2-digit' } : { day: 'numeric', month: 'short' }) }); l.style.left = num(x(k)) + '%'; axis.append(l); }
  }
  function hideTip() { tip.hidden = true; cursor.hidden = true; at = -1; }
  function show(i) {
    if (!points.length) return;
    at = Math.max(0, Math.min(points.length - 1, i));
    const p = points[at], v = value(p), n = points.length;
    const pct = n === 1 ? 50 : (at / (n - 1)) * 100;
    cursor.hidden = false; cursor.style.left = pct + '%';
    tip.hidden = false; tip.style.left = Math.min(78, Math.max(22, pct)) + '%';
    tip.replaceChildren(h('b', { text: v === null ? t('wealth.gapDay') : fmtMoney(v, currency) }), h('span', { text: fmtDay(p.day) + (v !== null && !p.measured ? ' · ' + t('wealth.estimated') : '') }));
  }
  plot.addEventListener('pointermove', (e) => { const r = plot.getBoundingClientRect(); show(Math.round(((e.clientX - r.left) / r.width) * (points.length - 1))); });
  plot.addEventListener('pointerleave', hideTip);
  plot.addEventListener('blur', hideTip);
  plot.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowLeft') { e.preventDefault(); show(at < 0 ? points.length - 1 : at - 1); }
    else if (e.key === 'ArrowRight') { e.preventDefault(); show(at < 0 ? 0 : at + 1); }
    else if (e.key === 'Escape') hideTip();
  });
  return { el, update(p, s, c) { points = p; starts = s || []; currency = c || currency; render(); } };
}
