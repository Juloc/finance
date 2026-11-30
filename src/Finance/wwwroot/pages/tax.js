/* Analyse › Steuern (PAGES.md, ARCHITECTURE 20): a careful sorter of the person's own expenses by possible tax relevance for one year, with a summary and an export. No title (the capsule is the head),
 * the year as a stepper, one quiet line that says what this is not. Every figure opens its list and a list's sum is its figure. Nothing is ever confirmed by itself: "Bestätigen" and "Nicht relevant" are
 * the person's, and what a decision teaches ("Immer so zuordnen") is a checkbox with how many other cases it would touch. Wording is "möglicherweise steuerlich relevant", never "absetzbar". */
import { t, tp, fmtNumber, fmtDay } from '/base/i18n.js';
import { h, icon, api, openDialog, field, switchField, formValues, showErrors, clearErrors, emptyState, toast, errorText, badge, saveFile, ApiError } from '/base/base.js';
import { openActions, attempt, progress, withJob } from '/feedback.js';
import { withStepUp } from '/base/account.js';
import { chips, numberBox, numberStrip, meter, avatar, dayList, dayLabelOf, foldCard, periodStepper } from '/base/parts.js';
import { fmtMoney, totalNote, moneyNode, send } from '/lib.js';
import { analysisCapsule, taxState } from '/plan.js';

const NO_DAY = '0001-01-01';
const STATUSES = ['suggested', 'confirmed', 'rejected'];
const CODES = ['werbungskosten', 'werbungskosten.arbeitsmittel', 'werbungskosten.software', 'werbungskosten.fortbildung', 'werbungskosten.fachliteratur', 'werbungskosten.fahrtkosten', 'werbungskosten.bewerbung',
  'sonderausgaben', 'sonderausgaben.versicherungen', 'haushalt.nahe_dienstleistungen', 'haushalt.handwerker', 'spenden', 'aussergewoehnliche_belastungen', 'sonstige'];
const codeName = (code) => t('tax.code.' + code);
const codeOptions = () => CODES.map((c) => [c, (c.includes('.') && c.startsWith('werbungskosten') || c === 'sonderausgaben.versicherungen' ? '  ' : '') + codeName(c)]);
const num = (v) => Number(v);
/** What the person chose on a page of a year (the list they look at), kept while the page is drawn again after a decision. */
const kept = {};

/** The year of the address, else this year, else the newest the rules know. */
function yearOf(params) {
  const years = taxState.years.length ? taxState.years : [new Date().getFullYear()];
  const asked = Number(params.year);
  return years.includes(asked) ? asked : years.includes(new Date().getFullYear()) ? new Date().getFullYear() : years[0];
}

/** The round mark of a case: the initial of whom it was paid to. */
const markOf = (c) => avatar({ name: c.merchant || c.counterparty || '?' });

/** "Starker Hinweis · Der Text nennt eine Spende" or what the person decided: the second line of a case. */
function subOf(c) {
  const parts = [badge(codeName(c.code))];
  if (c.status === 'suggested' && c.strength) parts.push(h('span', { class: 'tax-strength ' + c.strength, text: t('tax.strength.' + c.strength) }));
  if (num(c.percent) < 100) parts.push(h('span', { text: t('tax.share', { p: fmtNumber(num(c.percent)) }) }));
  if (c.receipt) parts.push(h('span', { text: t('tax.receipt.' + c.receipt) }));
  return h('span', { class: 'tax-sub' }, h('span', { class: 'tax-chips' }, ...parts), c.status === 'suggested' || c.source === 'manual' ? h('span', { class: 'tax-reason', text: t('tax.reason.' + c.reason) }) : null);
}

/** The value at the right of a case: what counts, and under it the whole amount when only a share counts. */
function valueOf(c) {
  return h('span', { class: 'tax-value' }, h('span', { class: 'money', text: fmtMoney(c.eligible, c.currency) }), num(c.percent) < 100 ? h('span', { class: 'tax-whole', text: fmtMoney(c.amount, c.currency) }) : null);
}

/** The share a person typed: a number from 0 to 100, or null with the field shown as wrong (an empty field is never 0 %, which would be a decision nobody made). */
function shareOf(form, text) {
  const value = String(text ?? '').trim().replace(',', '.');
  const percent = value === '' ? NaN : Number(value);
  if (Number.isFinite(percent)) return percent;
  showErrors(form, new ApiError(422, { error: 'invalid', fields: { eligiblePercent: value === '' ? 'required' : 'invalid' } }));
  return null;
}

/** One case: facts, what the rules said and why, the person's code, share and note, and the decision. Learning is a checkbox with how many other open cases it would touch; it belongs to "Bestätigen" and "Speichern" only: "Nicht relevant" never writes a mapping. */
function candidateDialog(c, { onDone }) {
  const decided = c.status !== 'suggested';
  const learn = c.status === 'rejected' ? null : switchField({ name: 'learn', label: t('tax.dialog.learnInclude', { n: fmtNumber(c.similar) }), hint: t('tax.dialog.learnHint') });
  const facts = h('div', { class: 'stack s' },
    h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: c.merchant || c.counterparty || t('tax.noName') }), h('span', { class: 'row-sub', text: [c.day ? fmtDay(c.day) : null, c.purpose].filter(Boolean).join(' · ') })),
    h('p', null, h('b', { text: t('tax.dialog.amount') + ' ' }), fmtMoney(c.amount, c.currency), ' · ', h('b', { text: t('tax.dialog.eligible') + ' ' }), fmtMoney(c.eligible, c.currency)),
    h('p', { class: 'muted' }, h('b', { text: t('tax.dialog.why') + ': ' }), t('tax.reason.' + c.reason), c.strength ? ' (' + t('tax.strength.' + c.strength) + ')' : ''));
  const form = h('form', { class: 'form' }, facts,
    field({ label: t('tax.dialog.code'), name: 'taxCode', type: 'select', value: c.code, options: codeOptions(), search: false }),
    field({ label: t('tax.dialog.percent'), name: 'eligiblePercent', inputmode: 'decimal', value: String(num(c.percent)), hint: t('tax.dialog.percentHint'), autocomplete: 'off' }),
    field({ label: t('tax.dialog.note'), name: 'note', type: 'textarea', rows: 2, value: c.note, maxlength: 500 }),
    learn);
  const change = async (status, forget = false) => {
    const v = formValues(form);
    clearErrors(form);
    const percent = shareOf(form, v.eligiblePercent);
    if (percent === null) return false;
    let answer;
    if (!await send(form, async () => { answer = await api('PUT', '/api/tax/candidates/' + c.id, { status, taxCode: v.taxCode, eligiblePercent: percent, note: v.note, learn: forget || (!!v.learn && status === 'confirmed') }); })) return false;
    toast(answer.learned ? t('tax.dialog.learned') : t('tax.dialog.saved'), { kind: 'ok' });
    onDone();
  };
  const open = `#/bookings/f/${new URLSearchParams({ ...(c.day ? { from: c.day, to: c.day } : {}), ...(c.merchantId ? { merchantId: c.merchantId } : {}) })}`;
  const dialog = openDialog({
    title: t('tax.dialog.title'), body: form, size: 's',
    actions: [
      { label: t('tax.dialog.openBooking'), icon: 'external', kind: 'ghost', side: 'start', run: () => { location.hash = open; } },
      ...(decided ? [{ label: t('tax.dialog.reopen'), kind: 'ghost', side: 'start', run: () => change('suggested') }] : []),
      { label: t('common.cancel'), kind: 'ghost' },
      ...(c.status === 'rejected' || c.reason === 'refund_other_year' ? [] : [{ label: t('tax.dialog.never'), icon: 'x', kind: 'ghost', side: 'start', run: () => change('rejected', true) }]),
      ...(c.status === 'rejected' ? [] : [{ label: t('tax.dialog.reject'), kind: 'ghost', run: () => change('rejected') }]),
      c.status === 'confirmed' ? { label: t('tax.dialog.save'), kind: 'primary', run: () => change('confirmed') } : { label: t('tax.dialog.confirm'), kind: 'primary', run: () => change('confirmed') },
    ],
  });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/** What was learned, one row each: "Immer als Spenden (100 %)" or "Nicht mehr vorschlagen", with "Vergessen". */
async function mappingsDialog({ onDone }) {
  const { items } = await api('GET', '/api/tax/mappings');
  const body = h('div', { class: 'stack s' });
  const paint = () => body.replaceChildren(items.length
    ? h('ul', { class: 'list' }, items.map((m) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: m.name || t('tax.noName') }),
      h('span', { class: 'row-sub', text: m.action === 'include' ? t('tax.mappings.include', { code: codeName(m.code), p: fmtNumber(num(m.percent)) }) : t('tax.mappings.exclude') })),
      h('button', { class: 'btn ghost', type: 'button', text: t('tax.mappings.delete'), onclick: (e) => attempt(e.currentTarget, async () => { await api('DELETE', '/api/tax/mappings/' + m.id); items.splice(items.indexOf(m), 1); paint(); onDone(); }, t('tax.mappings.forgotten')) }))))) : h('p', { class: 'muted', text: t('tax.mappings.empty') }));
  paint();
  openDialog({ title: t('tax.mappings.title'), body, size: 's', actions: [{ label: t('common.close'), kind: 'ghost' }] });
}

/** A booking the rules missed: search the year's expenses, choose one (and its line when it is split), a code and a share. The server checks that it can be a case. */
function manualDialog(year, { onDone }) {
  let picked = null, lines = [], line = null;
  const results = h('div', { class: 'stack s' }, h('p', { class: 'muted', text: t('tax.manual.pick') }));
  const lineBox = h('div', { class: 'stack s' });
  const paintLines = () => lineBox.replaceChildren(...(lines.length ? [h('span', { class: 'label', text: t('tax.manual.line') }), h('ul', { class: 'list' }, lines.map((l) => h('li', null, h('button', { class: 'row link' + (line === l.id ? ' on' : ''), type: 'button', 'aria-pressed': String(line === l.id),
    onclick: () => { line = l.id; paintLines(); } }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: l.note || fmtMoney(l.amount, picked.currency) })), h('span', { class: 'row-end money', text: fmtMoney(l.amount, picked.currency) })))))] : []));
  const search = field({ label: t('tax.manual.search'), name: 'q', hint: t('tax.manual.searchHint'), autocomplete: 'off' });
  let timer = 0;
  const find = async (q) => {
    const list = await api('GET', '/api/bookings?' + new URLSearchParams({ q, direction: 'out', from: `${year}-01-01`, to: `${year}-12-31`, limit: '8' }));
    results.replaceChildren(list.items.length ? h('ul', { class: 'list' }, list.items.map((b) => h('li', null, h('button', { class: 'row link', type: 'button', onclick: async () => {
      picked = b; line = null; lines = [];
      if (b.hasLines) lines = (await api('GET', '/api/bookings/' + b.id)).lines || [];
      paintLines(); results.replaceChildren(h('p', null, h('b', { text: b.counterparty || b.purpose || t('tax.noName') }), ' · ', fmtDay(b.day), ' · ', fmtMoney(b.amount, b.currency)));
    } }, h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: b.counterparty || b.purpose || t('tax.noName') }), h('span', { class: 'row-sub', text: fmtDay(b.day) })), h('span', { class: 'row-end money', text: fmtMoney(b.amount, b.currency) }))))) : h('p', { class: 'muted', text: t('tax.manual.none') }));
  };
  search.querySelector('input').addEventListener('input', (e) => { clearTimeout(timer); timer = setTimeout(() => find(e.target.value.trim()), 250); });
  const form = h('form', { class: 'form' }, search, results, lineBox,
    field({ label: t('tax.dialog.code'), name: 'taxCode', type: 'select', value: 'sonstige', options: codeOptions(), search: false }),
    field({ label: t('tax.dialog.percent'), name: 'eligiblePercent', inputmode: 'decimal', value: '100', hint: t('tax.dialog.percentHint'), autocomplete: 'off' }));
  const save = async () => {
    if (!picked) { toast(t('tax.manual.pick'), { kind: 'danger' }); return false; }
    const v = formValues(form);
    const percent = shareOf(form, v.eligiblePercent);
    if (percent === null) return false;
    if (!await send(form, () => api('POST', '/api/tax/candidates', { bookingId: picked.id, lineId: line, taxCode: v.taxCode, eligiblePercent: percent }))) return false;
    toast(t('tax.manual.added'), { kind: 'ok' });
    onDone();
  };
  openDialog({ title: t('tax.manual.title'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  find('');
}

/** The file of the year: CSV or JSON, with or without the suggestions, after the second factor. */
function exportDialog(year) {
  let format = 'csv';
  const withSuggestions = switchField({ name: 'withSuggestions', label: t('tax.export.withSuggestions'), hint: t('tax.export.withSuggestionsHint') });
  const form = h('form', { class: 'form' },
    chips({ label: t('tax.export.format'), value: format, items: [{ value: 'csv', label: t('tax.export.csv') }, { value: 'json', label: t('tax.export.json') }], onchange: (v) => { format = v; } }), withSuggestions);
  openDialog({ title: t('tax.export.title'), body: form, size: 's', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('tax.export.go'), icon: 'download', kind: 'primary', run: async () => {
    const done = await withStepUp(() => saveFile({ url: `/api/tax/years/${year}/export`, body: { format, withSuggestions: !!formValues(form).withSuggestions }, filename: `steuern-${year}.${format}` }), { purpose: 'tax.export', text: t('tax.export.text') });
    if (done) toast(t('tax.export.done'), { kind: 'ok' }); else return false;
  } }] });
}

export async function taxPage(app, params) {
  app.bar([]);
  if (!taxState.enabled) return { title: '', body: h('div', { class: 'page narrow stack l' }, analysisCapsule('tax'), emptyState({ icon: 'receipt', title: t('tax.disabled.title'), text: t('tax.disabled.text'), action: { label: t('tax.disabled.go'), icon: 'sliders', run: () => { location.hash = '#/settings/tax'; } } })) };
  const year = yearOf(params);
  const o = await api('GET', '/api/tax/years/' + year);
  const mine = kept[year] ??= { status: o.suggested.count ? 'suggested' : 'confirmed', code: '' };
  let list = null;
  const go = (y) => { location.hash = '#/tax/' + y; };

  // ---- the year, and what this is not
  const years = [...taxState.years].sort();
  // the years that have rules are the only ones to step to: the base's stepper knows a latest day (max) but no earliest, so a step to another year goes back
  const yearStepper = periodStepper({ label: t('tax.year'), kind: 'year', day: `${year}-01-01`, kinds: ['year'], max: `${years[years.length - 1] || year}-12-31`,
    onchange: (p) => { const y = Number(p.from.slice(0, 4)); if (years.includes(y)) go(y); else yearStepper.set('year', `${year}-01-01`); } });
  const stepper = h('div', { class: 'an-bar' }, h('div', { class: 'an-bar-row' }, h('div', { class: 'an-stepper' }, yearStepper.el)));
  const disclaimer = h('p', { class: 'wealth-sub', text: t('tax.disclaimer') });

  // ---- the numbers: Bestätigt and Vorgeschlagen apart, never added; an incomplete one says what it leaves out
  const money = (f) => fmtMoney(f.total.amount, o.currency);
  const strip = numberStrip([
    numberBox({ icon: 'check-circle', value: money(o.confirmed), label: t('tax.confirmed') + ' · ' + tp('tax.count', o.confirmed.count) }),
    numberBox({ icon: 'receipt', value: money(o.suggested), label: t('tax.suggested') + ' · ' + tp('tax.count', o.suggested.count) }),
    numberBox({ icon: 'alert', value: fmtNumber(o.toCheck + o.strong), label: t('tax.toCheck') + (o.strong ? ' · ' + t('tax.strongOf', { n: fmtNumber(o.strong) }) : '') }),
  ], t('tax.numbers'));
  const notes = [totalNote(o.confirmed.total), totalNote(o.suggested.total)].filter(Boolean).map((text) => h('p', { class: 'wealth-sub', text }));

  // ---- the checklist
  const checklist = foldCard({ title: t('tax.checklist.title'), sub: t('tax.checklist.sub'), body: () => h('ul', { class: 'list lines' }, (o.checklist.length ? o.checklist : [{ code: 'none', count: 0 }]).map((c) =>
    h('li', null, h('div', { class: 'row wrap' }, h('span', { class: 'status-mark' }, icon(c.code === 'year_not_over' ? 'clock' : 'info')), h('span', { class: 'row-main' }, h('span', { class: 'row-sub wrap-text', text: t('tax.check.' + c.code, { n: fmtNumber(c.count) }) })))))) }).el;

  // ---- by category: the tree of the catalogue, a tap opens the list of that code
  const tree = (c) => {
    const shown = num(c.confirmed.count) + num(c.suggested.count);
    return h('li', { class: c.parent ? 'an-child' : null }, h('button', { class: 'row link' + (mine.code === c.code ? ' on' : ''), type: 'button', dataset: { code: c.code }, 'aria-pressed': String(mine.code === c.code), onclick: () => { mine.code = mine.code === c.code ? '' : c.code; if (!num(c[mine.status].count)) mine.status = num(c.confirmed.count) ? 'confirmed' : 'suggested'; paintAll(); } },
      h('span', { class: 'row-main' }, h('span', { class: c.parent ? 'row-title' : 'row-title an-root', text: codeName(c.code) }),
        meter({ value: num(c.confirmed.count), max: Math.max(1, shown), bare: true, label: codeName(c.code) }).el,
        h('span', { class: 'row-sub', text: [c.confirmed.count ? t('tax.confirmedCount', { n: fmtNumber(c.confirmed.count) }) : null, c.suggested.count ? t('tax.suggestedCount', { n: fmtNumber(c.suggested.count) }) : null, totalNote(c.confirmed.total)].filter(Boolean).join(' · ') })),
      h('span', { class: 'row-end' }, h('span', { class: 'money', text: money(c.confirmed) }))));
  };
  const byCode = o.codes.length ? h('section', { class: 'panel pad stack s' }, h('b', { text: t('tax.byCode') }), h('ul', { class: 'list' }, o.codes.map(tree))) : null;

  // ---- the list
  const filter = h('div', { class: 'stack s' });
  const listBox = h('div', { class: 'stack s' });
  const paintList = () => {
    if (list) { list.destroy(); list = null; }
    list = dayList({
      label: t('tax.list'), limit: 50,
      load: async ({ dir, cursor, limit }) => {
        if (dir === 'newer') return { items: [], next: null };
        const q = new URLSearchParams({ year, status: mine.status, limit });
        if (mine.code) q.set('code', mine.code);
        if (cursor) q.set('cursor', cursor);
        return api('GET', '/api/tax/candidates?' + q);
      },
      day: (c) => c.day || NO_DAY, dayLabel: (key) => (key === NO_DAY ? t('bookings.noDay') : dayLabelOf(key)), rowKey: (c) => c.id,
      row: (c) => ({ lead: markOf(c), title: c.merchant || c.counterparty || t('tax.noName'), sub: subOf(c), value: valueOf(c) }),
      onRowClick: (c) => candidateDialog(c, { onDone: app.refresh }),
      selection: { button: true, actions: [
        ...(mine.status === 'confirmed' ? [] : [{ label: t('tax.bulk.confirm'), icon: 'check', run: (picked) => bulk(picked, 'confirm') }]),
        ...(mine.status === 'rejected' ? [] : [{ label: t('tax.bulk.reject'), icon: 'x', run: (picked) => bulk(picked, 'reject') }])] },
      empty: { icon: 'receipt', title: t('tax.emptyList.title'), text: t('tax.emptyList.text') },
    });
    listBox.replaceChildren(list.el);
  };
  async function bulk(picked, action) {
    const r = await api('POST', '/api/tax/candidates/bulk', { ids: picked.map((c) => c.id), action });
    toast(t('tax.bulk.done', { n: fmtNumber(r.changed) }), { kind: 'ok' });
    app.refresh();
  }
  const paintFilter = () => filter.replaceChildren(...[chips({ label: t('tax.filter'), value: mine.status, items: STATUSES.map((s) => ({ value: s, label: t('tax.status.' + s) })), onchange: (v) => { mine.status = v; paintAll(); } }),
    mine.code ? h('div', null, h('button', { class: 'chip on', type: 'button', onclick: () => { mine.code = ''; paintAll(); } }, icon('x'), t('tax.onlyCode', { name: codeName(mine.code) }))) : null].filter(Boolean));
  function paintAll() {
    paintFilter(); paintList();
    for (const b of byCode ? byCode.querySelectorAll('button.row') : []) { b.classList.toggle('on', b.dataset.code === mine.code); b.setAttribute('aria-pressed', String(b.dataset.code === mine.code)); }
  }

  const empty = !o.codes.length;
  app.bar([
    { label: t('tax.more'), icon: 'more', kind: 'ghost', run: (bar) => {
      openActions(bar.el.querySelector('button'), [
        { label: t('tax.export'), icon: 'download', run: () => exportDialog(year) },
        { label: t('tax.print'), icon: 'file', href: `#/tax/${year}/print` },
        { label: t('tax.mappings'), icon: 'tag', run: () => mappingsDialog({ onDone: () => {} }) },
        { label: t('tax.addManual'), icon: 'plus', run: () => manualDialog(year, { onDone: app.refresh }) },
      ]);
      return false;
    } },
    { label: t('tax.run'), icon: 'refresh', kind: 'primary', run: async () => {
      // the check of the year says where it is (reading the year, saving the cases n of m) in a small dialog that closes with the answer
      const bar = progress({ label: t('job.year') });
      const dialog = openDialog({ title: t('tax.run'), body: bar.el, size: 's' });
      let r;
      try { r = await withJob((job) => api('POST', `/api/tax/years/${year}/analyse?job=${job}`), bar); } finally { dialog.close(); }
      toast(r.capped ? t('tax.capped') : t('tax.ran', { new: fmtNumber(r.new), refreshed: fmtNumber(r.refreshed), removed: fmtNumber(r.removed) }), { kind: r.capped ? 'danger' : 'ok' });
      app.refresh();
      return false;
    } },
  ]);
  if (empty) return { title: '', body: h('div', { class: 'page narrow stack l' }, analysisCapsule('tax'), stepper, disclaimer, emptyState({ icon: 'receipt', title: t('tax.empty.title'), text: t('tax.empty.text') })) };
  paintAll();
  return { title: '', body: h('div', { class: 'page narrow stack l' }, analysisCapsule('tax'), stepper, disclaimer, strip, ...notes, checklist, byCode, filter, listBox) };
}

/** The same year as a plain page for the browser's PDF (there is no PDF writer, CODE-02): the overview and the confirmed cases, black on white, the disclaimer at the foot. */
export async function taxPrintPage(app, params) {
  const year = yearOf(params);
  const o = await api('GET', '/api/tax/years/' + year);
  const rows = [];
  for (let cursor = null; ;) {
    const page = await api('GET', `/api/tax/candidates?year=${year}&status=confirmed&limit=200` + (cursor ? '&cursor=' + encodeURIComponent(cursor) : ''));
    rows.push(...page.items);
    cursor = page.next || null;
    if (!cursor) break;
  }
  app.bar([{ label: t('tax.print.go'), icon: 'file', kind: 'primary', run: () => { print(); return false; } }]);
  const money = (f) => fmtMoney(f.total.amount, o.currency);
  const cell = (text, cls) => h('td', { class: cls, text });
  return { title: '', back: '#/tax/' + year, body: h('div', { class: 'page narrow stack l tax-print' },
    h('h1', { text: t('tax.print.title', { year }) }),
    h('p', { class: 'muted', text: `${o.ruleVersion}` }),
    h('p', null, h('b', { text: t('tax.print.sum') + ': ' }), money(o.confirmed), totalNote(o.confirmed.total) ? ' (' + totalNote(o.confirmed.total) + ')' : ''),
    o.codes.some((c) => c.confirmed.count) ? h('table', { class: 'tax-table' }, h('tbody', null, o.codes.filter((c) => c.confirmed.count).map((c) => h('tr', null, cell(codeName(c.code)), cell(tp('tax.count', c.confirmed.count), 'num'), cell(money(c.confirmed), 'num'))))) : null,
    rows.length ? h('table', { class: 'tax-table' }, h('thead', null, h('tr', null, ['date', 'who', 'code', 'amount', 'eligible'].map((k) => h('th', { class: k === 'amount' || k === 'eligible' ? 'num' : null, text: t('tax.print.' + k) })))),
      h('tbody', null, rows.map((c) => h('tr', null, cell(c.day ? fmtDay(c.day) : ''), cell(c.merchant || c.counterparty), cell(codeName(c.code)), cell(fmtMoney(c.amount, c.currency), 'num'), cell(fmtMoney(c.eligible, c.currency) + (num(c.percent) < 100 ? ` (${fmtNumber(num(c.percent))} %)` : ''), 'num')))))
      : h('p', { class: 'muted', text: t('tax.print.empty') }),
    h('p', { class: 'muted tax-foot', text: t('tax.disclaimer') })) };
}
