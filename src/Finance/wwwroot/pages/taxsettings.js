/* Einstellungen › Steuern (PAGES.md, ARCHITECTURE 20.6): the switch of the assistant (off: no entry under Analyse, no suggestions in the background, the person's decisions stay hidden), the switch of the daily suggestions,
 * what it is and what it is not in a few plain lines, and "Steuerdaten löschen" (the second factor first, then a confirmation that names what goes). */
import { t, fmtNumber } from '/base/i18n.js';
import { h, icon, api, switchField, confirmDialog, toast, errorText } from '/base/base.js';
import { withStepUp } from '/base/account.js';
import { taxState } from '/plan.js';

export async function taxSettingsPage(app) {
  const s = await api('GET', '/api/tax/settings');
  const save = async (patch, input) => {
    try { Object.assign(s, await api('PUT', '/api/tax/settings', patch)); Object.assign(taxState, { enabled: s.enabled }); toast(t('tax.settings.saved'), { kind: 'ok' }); app.refresh(); }
    catch (e) { input.checked = !input.checked; toast(errorText(e), { kind: 'danger' }); }
  };
  const toggle = (name, label, hint, key) => {
    const field = switchField({ name, label, hint, checked: s[key] });
    const input = field.querySelector('input');
    input.addEventListener('change', () => save({ [key]: input.checked }, input));
    return field;
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('tax.settings.deleteTitle'), text: t('tax.settings.deleteText'), confirmLabel: t('common.delete'), danger: true })) return;
    const done = await withStepUp(() => api('DELETE', '/api/tax/data'), { purpose: 'tax.delete', text: t('tax.settings.deleteConfirm') });
    if (done) { toast(t('tax.settings.deleted', { n: fmtNumber(done.candidates) }), { kind: 'ok' }); app.refresh(); }
  };
  app.bar([]);
  return { title: t('tax.settings.title'), back: '#/settings', body: h('div', { class: 'page narrow stack l' },
    h('section', { class: 'panel pad stack' }, h('p', { text: t('tax.settings.intro') }),
      toggle('enabled', t('tax.settings.enabled'), t('tax.settings.enabledHint'), 'enabled'),
      toggle('autoSuggest', t('tax.settings.auto'), t('tax.settings.autoHint'), 'autoSuggest'),
      h('p', { class: 'muted', text: t('tax.settings.years', { years: [...s.supportedYears].join(', ') }) })),
    h('section', { class: 'panel pad stack s' }, h('b', { text: t('tax.settings.is') }), h('p', { text: t('tax.settings.isText') }), h('b', { text: t('tax.settings.isNot') }), h('p', { text: t('tax.settings.isNotText') })),
    h('section', { class: 'panel pad stack s' }, h('div', null, h('a', { class: 'btn ghost', href: '#/tax', text: t('tax.title') })),
      h('div', null, h('button', { class: 'btn danger', type: 'button', onclick: remove }, icon('trash'), t('tax.settings.delete'))))) };
}
