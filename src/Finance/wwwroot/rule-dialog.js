/* What Regeln needs besides its page: how a rule reads as one sentence in words, and the dialog that makes or changes one with its live preview. */
import { t, fmtNumber } from '/base/i18n.js';
import { h, icon, api, openDialog, field, switchField, segmented, formValues, showErrors, toast, errorText, ApiError } from '/base/base.js';
import { fmtMoney } from '/lib.js';
import { categoryChip, askCategory, loadCategories } from '/assign.js';

export const FIELDS = ['counterparty', 'purpose', 'any', 'merchant', 'iban', 'mcc'];
export const MODES = ['contains', 'equals', 'starts_with', 'ends_with'];

/** "Wenn Empfänger „supermarkt“ enthält und der Betrag ab 5 € ist → Lebensmittel": the rule as one sentence. */
export function ruleSentence(rule, { cats, merchants }) {
  const parts = [];
  if (rule.matchField === 'merchant') parts.push(t('rule.ifMerchant', { name: (merchants.get(rule.merchantId) || { name: '?' }).name }));
  else if (rule.matchField === 'iban') parts.push(t('rule.ifIban', { last4: rule.ibanLast4 || '' }));
  else if (rule.matchField === 'counterparty_norm') parts.push(t('rule.if', { field: t('rule.field.counterparty'), mode: t('rule.mode.equals'), text: rule.pattern }));
  else if (rule.pattern) parts.push(t('rule.if', { field: t('rule.field.' + rule.matchField), mode: t('rule.mode.' + rule.matchMode), text: rule.pattern }));
  else parts.push(t('rule.ifAny'));
  if (rule.direction !== 'any') parts.push(t('rule.dir.' + rule.direction));
  const [min, max] = [rule.minAmount, rule.maxAmount];
  if (min !== undefined && min !== null && max !== undefined && max !== null) parts.push(t('rule.between', { from: fmtMoney(min, 'EUR'), to: fmtMoney(max, 'EUR') }));
  else if (min !== undefined && min !== null) parts.push(t('rule.from', { amount: fmtMoney(min, 'EUR') }));
  else if (max !== undefined && max !== null) parts.push(t('rule.to', { amount: fmtMoney(max, 'EUR') }));
  if (rule.mcc) parts.push(t('rule.mcc', { code: rule.mcc }));
  const target = rule.markTransfer ? t('rule.target.transfer') + (rule.categoryId ? ', ' + cats.name(rule.categoryId) : '') : cats.name(rule.categoryId);
  return `${parts.join(` ${t('rule.and')} `)} → ${target}`;
}

const amount = (v) => (v === '' || v === undefined ? null : Number(String(v).replace(/\./g, '').replace(',', '.')));

/** The rule dialog (PAGES "Regeln"): Gilt für, Vergleich, the text (or a merchant, or an IBAN), Richtung, Betrag von–bis, Ziel, and under it a live preview. */
export async function ruleDialog({ rule, cats, merchants, onDone }) {
  const all = [...merchants.values()].sort((a, b) => a.name.localeCompare(b.name));
  const state = { matchField: rule ? rule.matchField === 'counterparty_norm' ? 'counterparty' : rule.matchField : 'counterparty', direction: rule ? rule.direction : 'any', categoryId: rule ? rule.categoryId || null : null };
  let allCats = cats;
  const form = h('form', { class: 'form' });
  const textBox = h('div', { class: 'stack s' });
  const previewBox = h('div', { class: 'notice info rule-preview', role: 'status' }, h('span', { text: t('rule.preview.wait') }));
  const targetBox = h('div', { class: 'bk-field' });
  let timer = 0, serial = 0;

  const body = () => {
    const v = formValues(form);
    const iban = v.iban && v.iban.trim() ? v.iban : undefined;
    return { matchField: state.matchField, matchMode: v.matchMode || 'contains', pattern: v.pattern || '', merchantId: state.matchField === 'merchant' ? v.merchantId || null : null, iban,
      direction: state.direction, minAmount: amount(v.minAmount), maxAmount: amount(v.maxAmount), mcc: v.mcc || null, categoryId: state.categoryId, markTransfer: !!v.markTransfer, stop: !v.moreRules, isEnabled: rule ? rule.isEnabled : true };
  };
  const preview = () => {
    clearTimeout(timer);
    timer = setTimeout(async () => {
      const mine = ++serial;
      const b = body();
      if ((b.matchField === 'merchant' && !b.merchantId) || (b.matchField === 'iban' && !b.iban && !(rule && rule.matchField === 'iban'))) { previewBox.replaceChildren(h('span', { text: t('rule.preview.wait') })); return; }
      if (b.matchField === 'iban' && !b.iban) { previewBox.replaceChildren(h('span', { text: t('rule.preview.iban') })); return; }
      try {
        const r = await api('POST', '/api/rules/preview', b);
        if (mine !== serial) return;
        previewBox.replaceChildren(h('div', { class: 'stack s' }, h('span', { text: t('rule.preview.count', { n: fmtNumber(r.matches), total: fmtNumber(r.total) }) }),
          ...r.examples.map((x) => h('span', { class: 'muted', text: `${x.counterparty || '—'} · ${fmtMoney(x.amount, x.currency)}` }))));
      } catch (e) {
        // a preview that failed says why and can be asked again; it never stays on "wird berechnet"
        if (mine === serial) previewBox.replaceChildren(h('span', { text: errorText(e) }), h('button', { class: 'btn mini', type: 'button', onclick: preview }, t('common.retry')));
      }
    }, 300);
  };

  function paintText() {
    const f = state.matchField;
    textBox.replaceChildren();
    if (f === 'merchant') textBox.append(field({ label: t('rule.field.merchant'), name: 'merchantId', type: 'select', value: rule && rule.merchantId ? rule.merchantId : '', options: [['', t('rule.pickMerchant')], ...all.map((m) => [m.id, m.name])], search: true, onchange: preview }));
    else if (f === 'iban') textBox.append(field({ label: t('rule.field.iban'), name: 'iban', autocomplete: 'off', placeholder: rule && rule.ibanLast4 ? t('rule.ibanKept', { last4: rule.ibanLast4 }) : '', hint: t('rule.ibanHint'), oninput: preview }));
    else {
      textBox.append(field({ label: t('rule.mode'), name: 'matchMode', type: 'select', value: rule && rule.matchField !== 'counterparty_norm' ? rule.matchMode : rule ? 'equals' : 'contains', options: MODES.map((m) => [m, t('rule.mode.' + m)]), search: false, onchange: preview }),
        field({ label: t('rule.text'), name: 'pattern', value: rule ? rule.pattern : '', maxlength: 200, autocomplete: 'off', hint: t('rule.textHint'), oninput: preview }));
    }
    textBox.querySelectorAll('input').forEach((i) => i.addEventListener('input', preview));
  }

  function paintTarget() {
    targetBox.replaceChildren(h('span', { class: 'label', text: t('rule.target') }), h('div', { class: 'bk-field-body stack s' },
      categoryChip(allCats, state.categoryId, { label: t('rule.noCategory'), onClick: async () => {
        const chosen = await askCategory({ cats: allCats, value: state.categoryId, reload: async () => (allCats = await loadCategories()) });
        if (chosen !== undefined) { state.categoryId = chosen.value; paintTarget(); }
      } })));
  }

  form.append(
    h('div', { class: 'field' }, h('span', { class: 'label', text: t('rule.appliesTo') }),
      h('div', { class: 'chips' }, FIELDS.map((f) => h('button', { class: 'chip', type: 'button', 'aria-pressed': String(f === state.matchField), onclick: (e) => {
        state.matchField = f; form.querySelectorAll('.chips .chip').forEach((c) => c.setAttribute('aria-pressed', 'false')); e.currentTarget.setAttribute('aria-pressed', 'true'); paintText(); preview();
      } }, t('rule.field.' + f))))),
    textBox,
    h('div', { class: 'field' }, h('span', { class: 'label', text: t('rule.direction') }), segmented({ name: 'direction', label: t('rule.direction'), value: state.direction, options: [['any', t('filter.anyDirection')], ['in', t('filter.in')], ['out', t('filter.out')]], onchange: (v) => { state.direction = v; preview(); } })),
    h('div', { class: 'bk-two' }, field({ label: t('rule.minAmount'), name: 'minAmount', inputmode: 'decimal', value: rule && rule.minAmount != null ? String(rule.minAmount) : '', autocomplete: 'off', oninput: preview }),
      field({ label: t('rule.maxAmount'), name: 'maxAmount', inputmode: 'decimal', value: rule && rule.maxAmount != null ? String(rule.maxAmount) : '', autocomplete: 'off', oninput: preview })),
    previewBox, targetBox,
    switchField({ label: t('rule.markTransfer'), name: 'markTransfer', checked: rule ? rule.markTransfer : false }),
    switchField({ label: t('rule.moreRules'), name: 'moreRules', checked: rule ? !rule.stop : false }));
  paintText(); paintTarget(); preview();
  form.querySelectorAll('input[type=text], input:not([type])').forEach((i) => i.addEventListener('input', preview));

  const save = async () => {
    try { await api(rule ? 'PUT' : 'POST', '/api/rules' + (rule ? '/' + rule.id : ''), body()); } catch (e) { if (e instanceof ApiError) { showErrors(form, e); return false; } throw e; }
    toast(t('rule.saved'), { kind: 'ok' });
    onDone();
  };
  const dialog = openDialog({ title: rule ? t('rule.edit') : t('rule.new'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  return dialog;
}

