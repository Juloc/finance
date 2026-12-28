// An amount takes figures and their marks only: letters are not typed, and what is pasted loses them ("1.234,50 €" keeps its figures). The server reads the amount again.
const field = (e) => (e.target instanceof HTMLInputElement && e.target.classList.contains('am-in') ? e.target : null);
const kept = (input, text) => text.replace(input.classList.contains('signed') ? /[^\d.,'\u2212-]/g : /[^\d.,']/g, '');

document.addEventListener('beforeinput', (e) => {
  const input = field(e);
  if (!input || e.isComposing || !e.inputType.startsWith('insert')) return;
  const text = e.data ?? e.dataTransfer?.getData('text/plain');
  if (typeof text !== 'string') return;
  const clean = kept(input, text);
  if (clean === text) return;
  e.preventDefault();
  if (clean === '') return;
  input.setRangeText(clean, input.selectionStart, input.selectionEnd, 'end');
  input.dispatchEvent(new Event('input', { bubbles: true }));
});
// a keyboard that writes whole words at once (composition) asks nobody before
document.addEventListener('compositionend', (e) => {
  const input = field(e);
  if (input && kept(input, input.value) !== input.value) input.value = kept(input, input.value);
});

// the sign follows the account that is chosen (AmountField.Of); an amount for the other side of a transfer is only asked for when its currency is another one
const signOf = (form, signs, names) => {
  for (const name of names) {
    const at = form.querySelector(`[name="${name}"]:is(:checked, [type="hidden"])`);
    if (at && at.closest('b-choose, .field').checkVisibility()) return signs.get(at.value) ?? '';
  }
  return '';
};
document.addEventListener('change', (e) => {
  for (const field of e.target.form?.querySelectorAll('[data-am-of]') ?? []) {
    const signs = new Map(field.dataset.amAccounts.split(' ').map((pair) => pair.split('=')));
    const sign = signOf(e.target.form, signs, field.dataset.amOf.split(' '));
    field.querySelector('.am-sign').textContent = sign;
    if (field.dataset.amUnlike) field.hidden = !sign || sign === signOf(e.target.form, signs, [field.dataset.amUnlike]);
  }
});
