/* Start (PAGES.md "Start", ARCHITECTURE 16.4): the overview in one call. A card of hints when there are any (a bank that needs the person first, then over budget, near, deadlines, the forecast going negative,
 * data), then the tiles: Vermögen, Verfügbar, Diesen Monat, Budgets, Als Nächstes. No title, no greeting, nothing to arrange. A tile with nothing to show is absent; one with something left out says so in
 * words. Every figure is the answer of the function that owns it (the server's start answer repeats no sum). Before any account exists it is the empty state. */
import { t, fmtDay, fmtNumber } from '/base/i18n.js';
import { h, icon, api, emptyState, openDialog, toast } from '/base/base.js';
import { openActions, attempt } from '/feedback.js';
import { numberBox, numberStrip, spark, meter, avatar } from '/base/parts.js';
import { fmtMoney, totalNote, missingWords } from '/lib.js';
import { loadCategories } from '/assign.js';

const HINT_MARKS = ['bank', 'alert', 'piggy', 'clock', 'arrows', 'chart', 'tag', 'info'];
const SOURCE_MARKS = { contract: ['arrows', 4], budget: ['piggy', 2], pending: ['clock', 6] };

/** One hint as a sentence: its code has a text in both languages (I18N-02), its arguments are formatted here. */
function hintText(hint, cats) {
  const a = { ...hint.args };
  if (a.day) a.day = fmtDay(a.day);
  if (a.amount !== undefined && a.currency) a.amount = fmtMoney(Math.abs(Number(a.amount)), a.currency);
  if (a.usual !== undefined && a.currency) a.usual = fmtMoney(a.usual, a.currency);
  if (a.categoryId) a.category = cats ? cats.name(a.categoryId) || '?' : '?';
  return t(hint.code, a);
}

const hintRow = (hint, cats, { menu = false, onDismiss } = {}) => h('li', null, h('div', { class: 'row' },
  h('span', { class: 'row-lead' }, avatar({ icon: HINT_MARKS[hint.rank], cat: hint.rank <= 2 ? 3 : 6 })),
  h('a', { class: 'row-main hint-link', href: hint.link }, h('span', { class: 'row-title', text: hintText(hint, cats) })),
  menu ? h('button', { class: 'btn ghost icon-btn', type: 'button', 'aria-label': t('hint.more'), onclick: (e) => openActions(e.currentTarget, [{ label: t('hint.dismiss'), icon: 'eye', run: () => onDismiss(hint) }]) }, icon('more')) : null));

export async function startPage(app) {
  const start = await api('GET', '/api/start');
  app.bar([]);
  if (!start.hasAccounts) {
    return { title: '', body: h('div', { class: 'page narrow stack l' }, emptyState({ icon: 'wallet', title: t('start.none.title'), text: t('start.none.text'), action: { label: t('nav.accounts'), icon: 'wallet', run: () => { location.hash = '#/accounts'; } } }),
      h('p', null, h('button', { class: 'btn ghost', type: 'button', onclick: () => app.openImport() }, icon('upload'), t('menu.import')))) };
  }
  const needNames = start.hints.items.some((x) => x.code === 'hint.spending');
  const [cats, unchecked] = await Promise.all([needNames ? loadCategories() : null, api('GET', '/api/bookings?unconfirmed=true&limit=1')]);

  // ---- the hints: at most five, the whole list in a dialog with "Ausblenden"
  const dismiss = async (hint) => { await api('POST', '/api/hints/dismiss', { key: hint.key }); toast(t('start.hintDismissed'), { kind: 'ok' }); app.refresh(); };
  async function allHints() {
    const all = await api('GET', '/api/hints?limit=200');
    const names = all.items.some((x) => x.code === 'hint.spending') ? await loadCategories() : null;
    openDialog({ title: t('start.hints'), size: 's', body: h('div', { class: 'stack s' }, h('ul', { class: 'list' }, all.items.map((x) => hintRow(x, names, { menu: true, onDismiss: dismiss }))), all.incomplete ? h('p', { class: 'wealth-sub', text: t('start.hintsIncomplete') }) : null), actions: [{ label: t('common.close'), kind: 'ghost' }] });
  }
  const hints = start.hints.items.length ? h('section', { class: 'panel pad stack s' }, h('b', { text: t('start.hints') }), h('ul', { class: 'list' }, start.hints.items.map((x) => hintRow(x, cats, { menu: true, onDismiss: dismiss }))),
    start.hints.total > start.hints.items.length ? h('button', { class: 'btn ghost mini', type: 'button', onclick: (e) => attempt(e.currentTarget, allHints) }, t('start.allHints', { n: start.hints.total })) : null,
    start.hints.incomplete ? h('p', { class: 'wealth-sub', text: t('start.hintsIncomplete') }) : null) : start.hints.incomplete ? h('p', { class: 'wealth-sub', text: t('start.hintsIncomplete') }) : null;
  const waiting = unchecked.items.length ? h('section', { class: 'panel pad stack s' }, h('ul', { class: 'list' }, h('li', null, h('a', { class: 'row link', href: '#/bookings/review' }, h('span', { class: 'row-lead' }, avatar({ icon: 'tag', cat: 6 })),
    h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('start.check') }), h('span', { class: 'row-sub', text: t('start.checkSub') })), h('span', { class: 'row-end' }, icon('right')))))) : null;

  const tiles = [];
  // ---- Vermögen: the figure, its change over 30 days (only when both ends are figures), the last 90 days
  if (start.wealth) {
    const w = start.wealth, now = w.today;
    let change;
    if (w.before30 !== undefined && w.before30 !== null && now.total.complete) {
      const diff = Math.round(Number(now.total.amount) * 100) - Math.round(Number(w.before30) * 100);
      change = { text: t('start.change30', { amount: fmtMoney(Math.abs(diff) / 100, now.currency) }), dir: diff > 0 ? 'up' : diff < 0 ? 'down' : 'flat' };
    }
    const values = w.spark.map(Number);
    tiles.push(h('a', { class: 'panel pad stack s start-tile', href: '#/wealth' }, numberBox({ icon: 'coins', value: fmtMoney(now.total.amount, now.currency), label: totalNote(now.total) || t('nav.wealth'), change }),
      values.length > 1 ? spark(values, { label: t('wealth.history'), min: null }).el : null));
  }
  // ---- Verfügbar
  if (start.available) {
    const v = start.available;
    tiles.push(h('a', { class: 'panel pad stack s start-tile', href: '#/forecast' }, numberBox({ icon: 'wallet', value: fmtMoney(v.now, v.currency), label: t('start.available') }),
      v.endOfMonth !== undefined && v.endOfMonth !== null ? h('p', { class: 'wealth-sub', text: t('start.untilMonthEnd', { amount: fmtMoney(v.endOfMonth, v.currency) }) }) : null,
      v.missing.length ? h('p', { class: 'wealth-sub', text: t('total.missing', { what: missingWords(v.missing) }) }) : null));
  }
  // ---- Diesen Monat: against the same days of the last month
  if (start.thisMonth) {
    const m = start.thisMonth, f = m.figures, c = m.change, cur = f.income.currency;
    const diff = (x) => (x === undefined || x === null ? undefined : { text: fmtMoney(Math.abs(Number(x)), cur), dir: Number(x) > 0 ? 'up' : Number(x) < 0 ? 'down' : 'flat' });
    tiles.push(h('a', { class: 'panel pad stack s start-tile', href: '#/analysis' }, numberStrip([
      numberBox({ icon: 'down', value: fmtMoney(f.income.amount, cur), label: t('analysis.income'), change: diff(c && c.income) }),
      numberBox({ icon: 'up', value: fmtMoney(f.spending.amount, cur), label: t('analysis.spending'), change: diff(c && c.spending) }),
      numberBox({ icon: 'chart', value: f.savingsRate === undefined || f.savingsRate === null ? '–' : `${fmtNumber(Number(f.savingsRate) * 100, 0)} %`, label: t('analysis.rate') }),
    ], t('start.month')), h('p', { class: 'wealth-sub', text: t('start.sameDays') }),
    m.incomplete.missing.length ? h('p', { class: 'wealth-sub', text: t('analysis.incomplete', { what: missingWords(m.incomplete.missing) }) }) : null));
  }
  // ---- Budgets that are near or over, else the quiet "Alles im Rahmen"
  if (start.budgets.length) {
    tiles.push(h('a', { class: 'panel pad stack s start-tile', href: '#/budgets' }, h('b', { text: t('plan.budgets') }), ...start.budgets.map((b) => h('div', { class: 'stack s' },
      meter({ value: b.percent, max: 100, label: b.name, text: `${fmtNumber(b.percent, 0)} %`, tone: b.percent >= 100 ? 'danger' : 'warn' }).el))));
  }
  // ---- Als Nächstes
  if (start.next.length) {
    tiles.push(h('section', { class: 'panel pad stack s start-tile' }, h('b', { text: t('start.next') }), h('ul', { class: 'list' }, start.next.map((r) => {
      const [symbol, cat] = SOURCE_MARKS[r.source] || SOURCE_MARKS.pending;
      const mark = [fmtDay(r.day), r.cancelBy ? t('start.cancelBy', { day: fmtDay(r.cancelBy) }) : null, r.late ? t('start.missing') : null].filter(Boolean).join(' · ');
      return h('li', null, h('a', { class: 'row link', href: '#/bookings' }, h('span', { class: 'row-lead' }, avatar({ icon: symbol, cat })), h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: r.source === 'budget' ? t('booking.budgetOf', { name: r.label, left: fmtMoney(Math.abs(Number(r.amount)), r.currency) }) : r.label }), h('span', { class: 'row-sub', text: mark })),
        h('span', { class: 'row-end' }, h('span', { class: 'money' + (Number(r.amount) > 0 ? ' income' : ''), text: fmtMoney(r.amount, r.currency, { sign: true }) }))));
    }))));
  } else if (start.budgets.length === 0 && start.thisMonth) tiles.push(h('p', { class: 'wealth-sub', text: t('start.budgetsFine') }));
  return { title: '', body: h('div', { class: 'page stack l start-page' }, hints, waiting, h('div', { class: 'start-grid' }, tiles), start.failed.length ? h('p', { class: 'wealth-sub', text: t('start.partsIncomplete') }) : null) };
}
