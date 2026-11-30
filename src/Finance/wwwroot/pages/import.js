/* Import aus Datei (PAGES.md): three named steps. 1 the file; 2 which account is which and which balances recompute (a CSV: its columns and the account); 3 the dry run
 * with its four counts and the coming bookings as day cards like Buchungen. Nothing is written before "übernehmen"; the plan is the server's (ARCHITECTURE 3, 5). */
import { t, fmtDate, fmtDay } from '/base/i18n.js';
import { h, icon, api, confirmDialog, field, badge, toast, errorText, ApiError } from '/base/base.js';
import { openActions, attempt, progressPanel, withJob } from '/feedback.js';
import { table, flowSteps, fileDrop, numberBox, numberStrip, dayList, dayLabelOf, avatar } from '/base/parts.js';
import { fmtMoney, moneyNode, accountMark, accountDialog, loadAll } from '/lib.js';

const NO_DAY = '0001-01-01';
const ROLES = ['booking_day', 'value_day', 'counterparty', 'purpose', 'amount', 'currency', 'ignore'];

/** The file goes to the server as a form (the page's api() sends JSON); the answer is read like any other. */
async function upload(file, fields = {}, job = null) {
  const form = new FormData();
  form.append('file', file, file.name);
  for (const [k, v] of Object.entries(fields)) if (v) form.append(k, v);
  let res;
  try { res = await fetch('/api/imports' + (job ? '?job=' + job : ''), { method: 'POST', body: form, headers: { 'X-Base': '1' }, credentials: 'same-origin' }); }
  catch { throw new ApiError(0, { error: 'network' }); }
  const data = await res.json().catch(() => null);
  if (!res.ok) throw new ApiError(res.status, data || {});
  return data;
}

export async function importPage(app, { accountId }) {
  const accounts = await loadAll('/api/accounts');
  const returnTo = app.importFrom || '#/settings';
  const names = new Map(accounts.map((a) => [a.id, a]));
  let step = 'file', file = null, columns = null, dry = null, roles = [], csvAccount = accountId || '';
  let history = (await api('GET', '/api/imports?limit=30')), list = null;
  const keep = new Set();                 // "run:row" of the rows that are probably there and are taken in anyway
  const root = h('div', { class: 'page narrow stack' });
  const isCsv = () => !!columns;

  const stepOf = () => (step === 'columns' || step === 'accounts' ? 'middle' : step);
  const stepsEl = () => flowSteps({ label: t('import.steps'), value: stepOf(),
    items: [
      { key: 'file', label: t('import.step.file') },
      { key: 'middle', label: t(isCsv() ? 'import.step.columns' : 'import.step.accounts') },
      { key: 'dry', label: t('import.step.dry') },
    ],
    onSelect: (key) => { if (key === 'file') reset(); else go(isCsv() ? 'columns' : 'accounts'); } }).el;

  function reset() { file = columns = dry = null; roles = []; keep.clear(); go('file'); }
  function go(next) { step = next; paint(); scrollTo(0, 0); }
  const fail = (e) => toast(errorText(e), { kind: 'danger' });
  /** The page while the server works: the three steps stay, the progress of the job stands where the content was (n of m, and the step it is on). */
  function showWork(label) {
    if (list) { list.destroy(); list = null; }
    const panel = progressPanel(label);
    root.replaceChildren(stepsEl(), panel.el);
    app.bar([]);
    return panel.bar;
  }
  const uploadWith = (picked, fields, work) => withJob((job) => upload(picked, fields, job), work);

  async function take(picked) {
    if (!picked) return;
    const work = showWork(t('job.reading'));
    try {
      const answer = await uploadWith(picked, { accountId: accountId || '' }, work);
      file = picked;
      if (answer.step === 'columns') { columns = answer; dry = null; roles = [...answer.roles]; csvAccount = accountId || answer.accountId || ''; go('columns'); }
      else { columns = null; dry = answer; go('accounts'); }
    } catch (e) { fail(e); paint(); }
  }

  /* ---------- step 1: the file ---------- */
  function fileStep() {
    const drop = fileDrop({ title: t('import.drop'), hint: t('import.formats'), choose: t('import.choose'), accept: '.csv,.txt,.sta,.mt940,.xml,.xlsx', showList: false, onFiles: (files) => take(files[0]) });
    const target = accountId && names.get(accountId);
    return [target ? h('div', { class: 'notice accent' }, icon('info'), h('div', { class: 'notice-text', text: t('import.forAccount', { name: target.name }) })) : null,
      h('section', { class: 'panel pad' }, drop.el), historyCard()];
  }

  function historyCard() {
    const runs = history.items.filter((r) => r.state === 'applied' || r.state === 'rolled_back');
    if (!runs.length) return null;
    const more = h('button', { class: 'btn ghost wide', type: 'button', hidden: !history.next, text: t('common.more'), onclick: (e) => attempt(e.currentTarget, async () => {
      const page = await api('GET', '/api/imports?limit=30&cursor=' + encodeURIComponent(history.next));
      history = { items: [...history.items, ...page.items], next: page.next }; paint();
    }) });
    return h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('import.history') }),
      h('ul', { class: 'list lines' }, runs.map((r) => h('li', null, h('div', { class: 'row' },
        avatar({ icon: 'file', cat: r.state === 'applied' ? 2 : 8 }),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: r.fileName }),
          h('span', { class: 'row-sub', text: [fmtDate(r.appliedAt || r.createdAt), t('import.runCounts', { n: r.counts.new, e: r.counts.enriched })].join(' · ') })),
        h('span', { class: 'row-end' }, r.state === 'rolled_back' ? badge(t('import.rolledBack')) : null,
          h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('import.runMore', { name: r.fileName }), 'aria-haspopup': 'menu', onclick: (e) => openActions(e.currentTarget, [
            ...(r.accountId ? [{ label: t('menu.bookings'), icon: 'list', href: '#/bookings/' + r.accountId }] : []),
            ...(r.state === 'applied' ? [{ label: t('import.rollback'), icon: 'refresh', danger: true, run: () => rollback(r) }] : []),
          ]) }, icon('more'))))))), more);
  }
  async function rollback(r) {
    if (!await confirmDialog({ title: t('import.rollbackTitle'), text: t('import.rollbackText', { name: r.fileName }), confirmLabel: t('import.rollback'), danger: true })) return;
    await api('POST', `/api/imports/${r.id}/rollback`);
    toast(t('import.rolledBackDone'), { kind: 'ok' });
    history = await api('GET', '/api/imports?limit=30'); paint();
  }

  /* ---------- step 2 of a CSV: which column is what, and the account ---------- */
  function columnsStep() {
    const name = (header, i) => header || t('import.column', { n: i + 1 });
    const mapping = table({ label: t('import.columns'),
      columns: columns.headers.map((header, i) => ({ key: 'c' + i, label: name(header, i),
        choice: { options: ROLES.map((r) => [r, t('import.role.' + r)]), value: roles[i], onchange: (v) => { roles[i] = v; } } })),
      rows: columns.rows.map((row, n) => ({ id: n, ...Object.fromEntries(row.map((cell, i) => ['c' + i, cell])) })) });
    const accountField = accounts.length ? field({ label: t('import.csvAccount'), name: 'account', type: 'select', value: csvAccount, hint: t('import.csvAccountHint'),
      options: [['', t('import.chooseAccount')], ...accounts.map((a) => [a.id, `${a.name} (${a.currency})`])], onchange: (v) => { csvAccount = v; paint(); } })
      : h('div', { class: 'stack s' }, h('p', { class: 'muted', text: t('import.csvNoAccount') }),
        h('div', null, h('button', { class: 'btn', type: 'button', onclick: async () => { const groups = await loadAll('/api/groups'); accountDialog({ groups, onDone: app.refresh }); }, text: t('accounts.new') })));
    return [
      h('div', { class: 'notice' }, icon('info'), h('div', { class: 'notice-text', text: t('import.csvRecognised', { encoding: columns.encoding, separator: columns.separator === '\t' ? t('import.tab') : columns.separator }) })),
      h('h2', { class: 'section-title pad-x', text: t('import.columns') }), mapping.el,
      h('section', { class: 'panel pad stack' }, accountField)];
  }
  async function csvToDry() {
    const work = showWork(t('job.reading'));
    try { dry = await uploadWith(file, { accountId: csvAccount, roles: roles.join(',') }, work); }
    catch (e) { paint(); throw e; }
    keep.clear(); go('dry');
  }

  /* ---------- step 2: which account is which, which balances recompute ---------- */
  async function remap(sourceKey, value) {
    const body = { accounts: dry.accounts.map((a) => ({ sourceKey: a.sourceKey, accountId: (a.sourceKey === sourceKey ? value : a.accountId) || null })) };
    root.setAttribute('aria-busy', 'true');
    try { dry = await api('PUT', `/api/imports/${dry.id}/accounts`, body); keep.clear(); } catch (e) { fail(e); }
    root.removeAttribute('aria-busy');
    paint();
  }
  function accountsStep() {
    const options = [['', t('import.newAccount')], ...accounts.map((a) => [a.id, a.name])];
    const mapping = dry.accounts.map((a) => h('li', null, h('div', { class: 'row wrap' },
      names.has(a.accountId) ? accountMark(names.get(a.accountId)) : avatar({ icon: 'plus' }),
      h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: a.name || a.sourceKey }),
        h('span', { class: 'row-sub', text: [a.ibanLast4 ? '…' + a.ibanLast4 : null, a.currency, t('import.runCounts', { n: a.counts.new, e: a.counts.enriched })].filter(Boolean).join(' · ') })),
      h('span', { class: 'row-end grow-end' }, field({ label: t('import.which', { name: a.name || a.sourceKey }), name: 'map-' + a.sourceKey, type: 'select', value: a.accountId || '', options, labelHidden: true, onchange: (v) => remap(a.sourceKey, v) })))));
    const balance = (a) => {
      const b = a.balance;
      const [symbol, text] = !b ? ['info', t('import.balance.none')]
        : b.outcome === 'new' ? ['check-circle', t('import.balance.new', { amount: fmtMoney(b.amount, b.currency), day: fmtDay(b.asOf) })]
        : b.outcome === 'same' ? ['check-circle', t('import.balance.same', { amount: fmtMoney(b.amount, b.currency) })]
        : ['alert', t('import.balance.refused', { reason: b.reason ? t('import.reason.' + b.reason) : '' })];
      return h('li', null, h('div', { class: 'row wrap' }, h('span', { class: 'status-mark ' + (b && b.outcome === 'refused' ? 'warn' : b ? 'ok' : '') }, icon(symbol)),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: a.name || a.sourceKey }), h('span', { class: 'row-sub wrap-text', text })),
        h('span', { class: 'row-end' }, b ? moneyNode(b.amount, b.currency, { sign: false }) : null)));
    };
    return [
      h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('import.whichAccount') }), h('ul', { class: 'list lines' }, mapping)),
      h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: t('import.balances') }), h('ul', { class: 'list lines' }, dry.accounts.map(balance)))];
  }

  /* ---------- step 3: the dry run ---------- */
  const reasonText = (r) => (r ? t('import.reason.' + r) : '');
  const sumOf = (o) => Object.values(o || {}).reduce((a, b) => a + b, 0);
  const keyOf = (r) => `${r.runId}:${r.row}`;
  function pagedList(title, first, show, rowOf) {
    let page = first;
    const ul = h('ul', { class: 'list lines' }, page.items.map(rowOf));
    const more = h('button', { class: 'btn ghost wide', type: 'button', text: t('common.more'), hidden: !page.next, onclick: (e) => attempt(e.currentTarget, async () => {
      page = await api('GET', `/api/imports/${dry.id}/rows?show=${show}&limit=50&cursor=${encodeURIComponent(page.next)}`);
      ul.append(...page.items.map(rowOf)); more.hidden = !page.next;
    }) });
    return h('section', { class: 'panel' }, h('h2', { class: 'section-title pad', text: title }), ul, more);
  }
  function dryStep() {
    const c = dry.counts;
    const refused = sumOf(c.refused);
    const strip = numberStrip([
      numberBox({ icon: 'plus', value: c.new, label: t('import.count.new') }),
      numberBox({ icon: 'edit', value: c.enriched, label: t('import.count.enriched') }),
      numberBox({ icon: 'copy', value: c.probablySame, label: t('import.count.probablySame') }),
      numberBox({ icon: 'x-circle', value: refused, label: t('import.count.refused') }),
    ], t('import.counts'));
    const refusedRow = (r) => h('li', null, h('div', { class: 'row wrap' }, avatar({ icon: 'x-circle', cat: 5 }),
      h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: r.line ? t('import.line', { n: r.line }) : r.counterparty || r.purpose || t('booking.noName') }),
        h('span', { class: 'row-sub wrap-text', text: [reasonText(r.reason), r.text].filter(Boolean).join(' · ') }))));
    const sameRow = (r) => {
      const box = h('input', { type: 'checkbox', checked: keep.has(keyOf(r)), onchange: () => { if (box.checked) keep.add(keyOf(r)); else keep.delete(keyOf(r)); bar(); } });
      return h('li', null, h('label', { class: 'row wrap' }, h('span', { class: 'check' }, box),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: r.counterparty || r.purpose || t('booking.noName') }),
          h('span', { class: 'row-sub wrap-text', text: [r.day ? fmtDay(r.day) : null, reasonText(r.reason)].filter(Boolean).join(' · ') })),
        h('span', { class: 'row-end' }, r.amount ? moneyNode(r.amount, r.currency) : null)));
    };
    list = dayList({
      label: t('import.coming'),
      load: ({ dir, cursor, limit }) => (dir === 'newer' ? { items: [], next: null }
        : cursor ? api('GET', `/api/imports/${dry.id}/rows?show=coming&limit=${limit}&cursor=${encodeURIComponent(cursor)}`) : dry.coming),
      day: (r) => r.day || NO_DAY,
      dayLabel: (key) => (key === NO_DAY ? t('bookings.noDay') : dayLabelOf(key)),
      rowKey: keyOf,
      row: (r) => ({
        lead: avatar({ name: r.counterparty || r.purpose || '?' }),
        title: r.counterparty || r.purpose || t('booking.noName'),
        sub: h('span', { class: 'bk-sub' }, h('span', { class: 'bk-sub-text', text: r.counterparty && r.purpose ? r.purpose : '' }), badge(t(r.outcome === 'enriches' ? 'import.count.enriched' : 'import.count.new'))),
        value: moneyNode(r.amount, r.currency),
      }),
      empty: { icon: 'inbox', title: t('import.noneComing.title'), text: t('import.noneComing.text') },
    });
    return [strip,
      refused ? pagedList(t('import.refused'), dry.refused, 'refused', refusedRow) : null,
      c.probablySame ? h('div', { class: 'stack s' }, h('p', { class: 'muted pad-x', text: t('import.probablySameHint') }), pagedList(t('import.probablySame'), dry.probablySame, 'probably_same', sameRow)) : null,
      h('h2', { class: 'section-title pad-x', text: t('import.coming') }), list.el];
  }

  async function apply() {
    let made = 0, added = 0;
    const work = showWork(t('job.writing'));
    try {
      for (const [i, run] of dry.accounts.entries()) {
        const rows = [...keep].filter((k) => k.startsWith(run.runId + ':')).map((k) => Number(k.split(':')[1]));
        // one account after the other: "Konto k von n" until the server says how far its rows are
        if (dry.accounts.length > 1) work.set({ step: 'accounts', done: i + 1, total: dry.accounts.length });
        const done = await withJob((job) => api('POST', `/api/imports/${run.runId}/apply?job=${job}`, { digest: run.digest, keep: rows }), work);
        made += done.new + done.enriched + (done.kept || 0); added += done.new;
      }
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      toast(errorText(e), { kind: 'danger' });
      if (e.code !== 'import.changed') { paint(); return false; }
      // the account changed since the dry run: the file is read again and its new plan is shown
      dry = await uploadWith(file, { accountId: accountId || '' }, showWork(t('job.reading'))); keep.clear(); go('dry');
      return false;
    }
    toast(t('import.done', { n: made }), { kind: 'ok' });
    location.hash = returnTo;
    return false;
  }

  /* ---------- the bar and the page ---------- */
  function bar() {
    if (step === 'file') { app.bar([]); return; }
    if (step === 'columns') {
      app.bar([{ label: t('common.back'), kind: 'ghost', run: () => { reset(); return false; } },
        { label: t('import.seeDry'), icon: 'right', kind: 'primary', run: async () => { try { await csvToDry(); } catch (e) { fail(e); } return false; } }]);
    } else if (step === 'accounts') {
      app.bar([{ label: t('common.back'), kind: 'ghost', run: () => { reset(); return false; } },
        { label: t('import.seeDry'), icon: 'right', kind: 'primary', run: () => { go('dry'); return false; } }]);
    } else {
      const n = dry.counts.new + dry.counts.enriched + keep.size;
      app.bar([{ label: t('common.back'), kind: 'ghost', run: () => { go(isCsv() ? 'columns' : 'accounts'); return false; } },
        ...(n ? [{ label: t('import.apply', { n }), icon: 'check', kind: 'primary', run: apply }] : [])]);
    }
  }
  function paint() {
    if (list) { list.destroy(); list = null; }
    const content = step === 'file' ? fileStep() : step === 'columns' ? columnsStep() : step === 'accounts' ? accountsStep() : dryStep();
    root.replaceChildren(stepsEl(), ...content.filter(Boolean));
    bar();
  }
  paint();
  return { title: t('import.title'), back: returnTo, body: root };
}
