/* What every page shares so the person always sees what is going on (the owner's rule of 2026-11-30): a skeleton while a part loads, a failure with a retry,
 * a button that shows it works, an error that is said and can be tried again, and the live progress of a long job. Parts of the base come first (CODE-07);
 * what stands here is a STOPGAP for base 0.5.2 (progress(), a menu whose actions are awaited, an unhandled rejection said aloud), marked so it goes when the base has it. */
import { t } from '/base/i18n.js';
import { h, icon, api, busy, openMenu, openDialog, toast, errorText, notice, skeleton } from '/base/base.js';

/* ---------- an action that ends visibly ---------- */

/**
 * Runs an action the person started: the button shows it works (busy, and cannot be pressed twice), a success says so as a toast when `ok` is given,
 * and a failure is said in words with "Erneut versuchen" in the toast, which runs the same action again. Returns what the action returned (undefined after a failure).
 */
export async function attempt(button, action, ok) {
  try {
    const result = await (button ? busy(button, Promise.resolve().then(action)) : action());
    if (ok) toast(ok, { kind: 'ok' });
    return result;
  } catch (e) {
    toast(errorText(e), { kind: 'danger', action: { label: t('common.retry'), run: () => attempt(button, action, ok) } });
    if (!(e instanceof Error) || e.name !== 'ApiError') console.error(e);
    return undefined;
  }
}

/** STOPGAP (base 0.5.2): openMenu() whose actions are awaited: the anchor shows busy while an action works and a failure is a toast with a retry. Every menu of a page goes through this. */
export function openActions(anchor, items) {
  return openMenu(anchor, wrapActions(items, anchor));
}
/** The items of a menu that a base part opens itself (the ⋯ of a toolbar): their actions are awaited and a failure is said, the anchor is not known there. */
export function wrapActions(items, anchor = null) {
  return items.map((it) => (it && it.run ? { ...it, run: () => attempt(anchor, () => it.run()) } : it));
}

/** The pointer shows "waiting" while a promise runs (a click that has no button of its own to show busy, such as a row that opens a dialog once it is read). Returns the promise. */
export function waiting(promise) {
  document.documentElement.classList.add('waiting');
  return Promise.resolve(promise).finally(() => document.documentElement.classList.remove('waiting'));
}

/** STOPGAP (base 0.5.2): a promise nobody caught is said aloud instead of being lost (a failure that left the person with nothing). */
export function sayUnhandled() {
  addEventListener('unhandledrejection', (e) => { e.preventDefault(); console.error(e.reason); toast(errorText(e.reason), { kind: 'danger' }); });
}

/* ---------- a part that loads ---------- */

/**
 * A dialog that needs a read before it can be drawn: a dialog with a skeleton opens at once; when `load` has the data, it gives way to the real dialog `open(data)`;
 * a failure says why inside it, with a retry.
 */
export function openAfterLoad({ title, load, open, lines = 6 }) {
  const slot = h('div', { class: 'stack' }, skeleton(lines));
  const dialog = openDialog({ title, body: slot, size: 'm' });
  const run = async () => {
    slot.replaceChildren(skeleton(lines));
    let data;
    try { data = await load(); } catch (e) { slot.replaceChildren(failure(e, run)); return; }
    dialog.close();
    open(data);
  };
  run();
}

/** What stands in place of a part that could not be loaded: the reason in words and a button that tries again. */
export function failure(error, retry) {
  return h('div', { class: 'stack s load-failed' }, notice(errorText(error), 'danger'),
    retry ? h('div', null, h('button', { class: 'btn', type: 'button', onclick: (e) => busy(e.currentTarget, retry()) }, icon('refresh'), t('common.retry'))) : null);
}

/**
 * Fills `slot` with what `load` brings: a skeleton of `lines` lines first (the slot keeps its room), then `render(data)`, or the failure with its retry.
 * `after(data)` runs once the content stands. Returns the promise of the first load.
 */
export function loadInto(slot, { lines = 3, load, render, after }) {
  const run = async () => {
    slot.replaceChildren(skeleton(lines));
    try {
      const data = await load();
      slot.replaceChildren(...[].concat(render(data)).filter(Boolean));
      if (after) after(data);
    } catch (e) { slot.replaceChildren(failure(e, run)); }
  };
  return run();
}

/* ---------- live progress ---------- */

/**
 * STOPGAP (base 0.5.2): the progress of a long job. Determinate when the server knows the total ("3 von 5"), else a moving bar with the step in words;
 * the height never changes (no layout shift) and the words are read out politely. progress().set({ step, done, total }) takes what GET /api/jobs/{id} answers.
 */
export function progress({ label } = {}) {
  const step = h('span', { class: 'progress-step', text: label || t('job.working') });
  const count = h('span', { class: 'progress-count' });
  const fill = h('i', { class: 'progress-fill' });
  const el = h('div', { class: 'progress indeterminate', role: 'progressbar', 'aria-live': 'polite', 'aria-label': label || t('job.working') },
    h('div', { class: 'progress-head' }, step, count), h('span', { class: 'progress-bar' }, fill));
  const set = ({ step: name, done = 0, total = 0, percent, note = '' } = {}) => {
    if (percent !== undefined) { done = percent; total = 100; note = ''; }
    if (name) step.textContent = t('job.' + name);
    const known = total > 0;
    el.classList.toggle('indeterminate', !known);
    count.textContent = known ? (percent !== undefined ? `${Math.round(percent)} %` : t('job.count', { done, total })) : note;
    fill.style.width = known ? `${Math.max(2, Math.min(100, (done / total) * 100)).toFixed(1)}%` : '';
    if (known) { el.setAttribute('aria-valuemin', '0'); el.setAttribute('aria-valuemax', String(total)); el.setAttribute('aria-valuenow', String(done)); }
  };
  return { el, set };
}

/** A panel that holds one progress bar: what a page shows while a long job runs, in the place of the content. */
export function progressPanel(label) {
  const bar = progress({ label });
  return { el: h('section', { class: 'panel pad' }, bar.el), bar };
}

/**
 * Runs `request(jobId)` (a request that puts `?job=<id>` on its address) and, while it runs, asks the server for the job's step every half second and shows it in `bar`.
 * The answer of the request is the answer of this call; a job the server does not know yet is simply not shown yet.
 */
export async function withJob(request, bar) {
  // STOPGAP (base 0.6.0): GET /api/jobs/{id} -> { step, done, total, state }, the shape the base's jobs will have; the switch is a deletion of this and of Finance.Jobs
  const id = crypto.randomUUID();
  let live = true;
  (async () => {
    while (live) {
      await new Promise((resolve) => setTimeout(resolve, 500));
      if (!live) return;
      try { bar.set(await api('GET', '/api/jobs/' + id)); } catch { /* not started yet, or already gone: the request tells the end */ }
    }
  })();
  try { return await request(id); } finally { live = false; }
}
