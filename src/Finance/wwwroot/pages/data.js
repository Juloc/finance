/* Einstellungen › Daten (PAGES.md, ARCHITECTURE 18): everything of a person in one file, and the way back. Two cards. "Exportieren" asks for the second factor right before it writes; the answer is
 * the ZIP and the page saves it. "Wiederherstellen" has the three named steps of an import (file, dry run, done): the plan is the server's, nothing is written before "Wiederherstellen", and the page
 * sends the same file again with the digest of the plan. A restore adds what is missing and never changes what is there. */
import { t, fmtDate, fmtNumber } from '/base/i18n.js';
import { h, icon, api, toast, errorText, badge, busy as working, ApiError } from '/base/base.js';
import { progress, progressPanel, withJob } from '/feedback.js';
import { confirmIdentity, withStepUp } from '/base/account.js';
import { table, flowSteps, fileDrop, numberBox, numberStrip, dayList, dayLabelOf, avatar, foldCard } from '/base/parts.js';
import { moneyNode } from '/lib.js';

const NO_DAY = '0001-01-01';
const MAIN = ['accounts', 'bookings', 'categories', 'merchants', 'category_rules', 'contracts', 'budgets', 'loans', 'assets'];
const NOT_EXPORTED = ['bank', 'secret', 'raw', 'iban_token', 'view_setting', 'shares', 'person', 'runs', 'account', 'derived'];

/** A body that is not JSON (the file, or nothing): the same header and answer rules as api(). */
async function post(url, body, type) {
  let res;
  try { res = await fetch(url, { method: 'POST', body, headers: { 'X-Base': '1', 'Content-Type': type }, credentials: 'same-origin' }); }
  catch { throw new ApiError(0, { error: 'network' }); }
  if (res.ok) return res;
  throw new ApiError(res.status, await res.json().catch(() => ({})));
}

export async function dataPage(app) {
  const info = await api('GET', '/api/export/info');
  let step = 'file', file = null, plan = null, result = null, restoring = false, list = null;
  const root = h('div', { class: 'page narrow stack' });
  const fail = (e) => toast(errorText(e), { kind: 'danger' });

  /* ---------- Exportieren ---------- */
  // the export's progress holds its room from the start (hidden until the job runs): nothing moves when it begins
  const exportBar = progress({ label: t('data.exportTitle') });
  const exportSlot = h('div', { class: 'job-slot' }, exportBar.el);
  async function exportAll(button) {
    try {
      // the base's proof stands five minutes; an export wants one of the last minute, so it asks again whatever stands (ARCHITECTURE 18.3)
      const way = await api('GET', '/api/auth/step-up');
      if (!await confirmIdentity({ purpose: 'export', text: t('data.exportConfirm'), state: { ...way, fresh: false } })) return;
      exportSlot.classList.add('on');
      exportBar.set({ step: 'working' });
      const res = await working(button, withJob((job) => post('/api/export?job=' + job, '{}', 'application/json'), exportBar));
      const blob = await res.blob();
      const link = h('a', { href: URL.createObjectURL(blob), download: (res.headers.get('Content-Disposition') || '').match(/filename="([^"]+)"/)?.[1] || 'finanzen-export.zip' });
      document.body.append(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(link.href), 60000);
      toast(t('data.exported'), { kind: 'ok' });
      info.lastExport = new Date().toISOString();
      paint();
    } catch (e) { fail(e); } finally { exportSlot.classList.remove('on'); }
  }
  function exportCard() {
    const counts = MAIN.filter((k) => info.counts[k] !== undefined).map((k) => t('data.count.' + k, { n: fmtNumber(info.counts[k]) }));
    const button = h('button', { class: 'btn primary', type: 'button', text: t('data.export'), onclick: () => exportAll(button) });
    return h('section', { class: 'panel pad stack' }, h('h2', { class: 'section-title', text: t('data.exportTitle') }),
      h('p', { text: t('data.exportText') }),
      h('p', { class: 'muted', text: counts.join(' · ') }),
      info.lastExport ? h('p', { class: 'muted', text: t('data.lastExport', { when: fmtDate(info.lastExport) }) }) : null,
      h('div', null, button), exportSlot,
      foldCard({ title: t('data.notIncluded'), body: () => h('ul', { class: 'list lines' }, NOT_EXPORTED.map((c) => h('li', null, h('div', { class: 'row wrap' },
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: t('export.not.' + c) }), h('span', { class: 'row-sub wrap-text', text: t('export.not.' + c + '.why') })))))) }).el);
  }

  /* ---------- Wiederherstellen ---------- */
  const stepsEl = () => flowSteps({ label: t('data.steps'), value: step === 'plan' ? 'dry' : step,
    items: [{ key: 'file', label: t('data.step.file') }, { key: 'dry', label: t('data.step.dry') }, { key: 'done', label: t('data.step.done') }],
    onSelect: (key) => { if (key === 'file') reset(); } }).el;
  function reset() { file = plan = result = null; step = 'file'; paint(); }

  async function check(picked) {
    if (!picked) return;
    const work = showWork(t('job.reading'));
    try {
      plan = await withStepUp(() => withJob((job) => post('/api/export/import/plan?job=' + job, picked, 'application/zip'), work).then((r) => r.json()), { purpose: 'export.import', text: t('data.importConfirm') });
      if (!plan) { paint(); return; }
      file = picked; step = 'plan';
    } catch (e) { fail(e); }
    paint();
  }

  /** The restore's card while a request runs: the cards stay, the progress of the job stands where the file or the plan was. */
  function showWork(label) {
    if (list) { list.destroy(); list = null; }
    const panel = progressPanel(label);
    root.replaceChildren(exportCard(), h('div', { class: 'stack' }, stepsEl(), panel.el));
    return panel.bar;
  }

  async function restore() {
    restoring = true;
    const work = showWork(t('job.applying'));
    try {
      try {
        result = await withStepUp(() => withJob((job) => post('/api/export/import/apply?digest=' + encodeURIComponent(plan.digest) + '&job=' + job, file, 'application/zip'), work).then((r) => r.json()), { purpose: 'export.import', text: t('data.importConfirm') });
      } catch (e) {
        if (!(e instanceof ApiError) || e.code !== 'export.digest_changed') throw e;
        // the data changed since the dry run: the file is planned again and its new plan is shown
        toast(errorText(e), { kind: 'danger' });
        plan = await post('/api/export/import/plan', file, 'application/zip').then((r) => r.json());
        restoring = false; paint(); return;
      }
      if (result) step = 'done';
    } catch (e) { fail(e); }
    restoring = false; paint();
  }

  const sum = (o) => Object.values(o || {}).reduce((a, b) => a + b, 0);
  const total = (p, key) => p.kinds.reduce((n, k) => n + (key === 'refused' ? sum(k.refused) : k[key]), 0);

  function planTable(p) {
    const rows = p.kinds.filter((k) => k.new || k.same || k.differs || sum(k.refused) || sum(k.needsAction)).map((k) => ({ id: k.kind, name: t('data.kind.' + k.kind), new: fmtNumber(k.new), same: fmtNumber(k.same), differs: fmtNumber(k.differs), refused: fmtNumber(sum(k.refused)) }));
    // on a phone the numbers of a row stand in one line under its name, so each says what it is (data-lab is shown only there, app.css)
    const num = (key) => ({ key, label: t('data.col.' + key), align: 'end', render: (r) => h('span', null, h('span', { class: 'data-lab', text: t('data.col.' + key) + ' ' }), r[key]) });
    return table({ label: t('data.plan'), columns: [{ key: 'name', label: t('data.col.kind') }, num('new'), num('same'), num('differs'), num('refused')], rows,
      empty: { icon: 'inbox', title: t('data.nothing.title'), text: t('data.nothing.text') } }).el;
  }

  /** What was refused and what needs the person, in words: "3 Buchungen: Konto fehlt". */
  function reasons(p) {
    const lines = [];
    for (const k of p.kinds) {
      for (const [code, n] of Object.entries(k.refused)) lines.push([t('data.refusedLine', { n: fmtNumber(n), kind: t('data.kind.' + k.kind), reason: t('export.reason.' + code) }), 'alert']);
      for (const [code, n] of Object.entries(k.needsAction)) lines.push([t('data.needsLine', { n: fmtNumber(n), kind: t('data.kind.' + k.kind), reason: t('export.reason.' + code) }), 'info']);
      if (k.differs) lines.push([t('data.differsLine', { n: fmtNumber(k.differs), kind: t('data.kind.' + k.kind) }), 'info']);
    }
    if (!lines.length) return null;
    return h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('data.attention') }),
      h('ul', { class: 'list lines' }, lines.map(([text, symbol]) => h('li', null, h('div', { class: 'row wrap' }, h('span', { class: 'status-mark ' + (symbol === 'alert' ? 'warn' : '') }, icon(symbol)),
        h('span', { class: 'row-main' }, h('span', { class: 'row-sub wrap-text', text })))))),
      p.kinds.some((k) => (k.needsAction || {}).iban_needed) ? h('div', { class: 'pad' }, h('a', { class: 'btn ghost', href: '#/rules', text: t('data.toRules') })) : null);
  }

  function examples(p) {
    const kinds = p.kinds.filter((k) => k.examples.length && k.kind !== 'bookings');
    if (!kinds.length) return null;
    return foldCard({ title: t('data.examples'), body: () => h('div', { class: 'stack s pad' }, kinds.map((k) => h('div', null, h('b', { text: t('data.kind.' + k.kind) }),
      h('ul', { class: 'list' }, k.examples.map((e) => h('li', { class: 'muted', text: `${t('data.outcome.' + e.outcome)}${e.code ? ' (' + t('export.reason.' + e.code) + ')' : ''}: ${e.label || '…'}` })))))) }).el;
  }

  function comingList(p) {
    if (!p.coming.length) return null;
    list = dayList({
      label: t('data.coming'),
      load: ({ dir }) => (dir === 'newer' ? { items: [], next: null } : { items: p.coming, next: null }),
      day: (r) => r.day || NO_DAY,
      dayLabel: (key) => (key === NO_DAY ? t('bookings.noDay') : dayLabelOf(key)),
      rowKey: (r) => r.id,
      row: (r) => ({ lead: avatar({ name: r.counterparty || r.purpose || '?' }), title: r.counterparty || r.purpose || t('booking.noName'),
        sub: h('span', { class: 'bk-sub' }, h('span', { class: 'bk-sub-text', text: r.counterparty && r.purpose ? r.purpose : '' }), badge(t('import.count.new'))), value: moneyNode(r.amount, r.currency) }),
      empty: { icon: 'inbox', title: t('import.noneComing.title'), text: t('import.noneComing.text') },
    });
    return [h('h2', { class: 'section-title pad-x', text: t('data.coming') }), list.el, p.kinds.find((k) => k.kind === 'bookings')?.new > p.coming.length ? h('p', { class: 'muted pad-x', text: t('data.comingMore', { n: fmtNumber(p.coming.length) }) }) : null];
  }

  function fileCard() {
    const drop = fileDrop({ title: t('data.drop'), hint: t('data.hint'), choose: t('data.choose'), accept: '.zip,application/zip', showList: false, onFiles: (files) => check(files[0]) });
    return h('section', { class: 'panel pad stack' }, h('h2', { class: 'section-title', text: t('data.restoreTitle') }), h('p', { text: t('data.restoreText') }), drop.el);
  }

  function planCard() {
    const strip = numberStrip([
      numberBox({ icon: 'plus', value: total(plan, 'new'), label: t('data.col.new') }),
      numberBox({ icon: 'copy', value: total(plan, 'same'), label: t('data.col.same') }),
      numberBox({ icon: 'edit', value: total(plan, 'differs'), label: t('data.col.differs') }),
      numberBox({ icon: 'x-circle', value: total(plan, 'refused'), label: t('data.col.refused') }),
    ], t('data.counts'));
    const nothing = !total(plan, 'new');
    return [h('p', { class: 'muted pad-x', text: t('data.fileOf', { when: fmtDate(plan.createdAt), version: plan.version }) }), strip, planTable(plan), reasons(plan), examples(plan), ...(comingList(plan) || []),
      h('div', { class: 'row-actions pad-x' }, h('button', { class: 'btn ghost', type: 'button', text: t('common.back'), onclick: reset }),
        h('button', { class: 'btn primary', type: 'button', disabled: nothing || restoring, text: nothing ? t('data.nothingNew') : t('data.apply', { n: fmtNumber(total(plan, 'new')) }), onclick: restore }))];
  }

  function doneCard() {
    return [h('section', { class: 'panel pad stack' }, h('h2', { class: 'section-title', text: t('data.doneTitle') }), h('p', { text: t('data.done', { n: fmtNumber(total(result, 'new')) }) }),
      h('p', { class: 'muted', text: t('data.doneBanks') })), planTable(result), reasons(result),
      h('div', { class: 'row-actions pad-x' }, h('button', { class: 'btn ghost', type: 'button', text: t('data.again'), onclick: reset }))];
  }

  function paint() {
    if (list) { list.destroy(); list = null; }
    app.bar([]);
    root.replaceChildren(exportCard(), h('div', { class: 'stack' }, stepsEl(), ...(step === 'file' ? [fileCard()] : step === 'plan' ? planCard() : doneCard()).filter(Boolean)));
  }
  paint();
  return { title: t('data.title'), back: '#/settings', body: root };
}
