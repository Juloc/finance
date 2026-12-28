// The offers of budgets: a category and its subcategories never count together, and the figures on top follow what is ticked and typed. Without script the server judges the same way.
const read = (text) => { const t = text.trim().replace(/[\s.](?=\d{3}(\D|$))/g, '').replace(',', '.'); const n = Number(t); return Number.isFinite(n) && n > 0 ? n : 0; };

// the line of the amount in the columns of its row; the heights are the hundred steps of the base's columns
function draw(row) {
  const plot = row.querySelector('.bv-spark'), line = plot?.querySelector('.bv-line.now');
  if (!line) return;
  const step = Math.min(100, Math.round((read(row.querySelector('.bv-amount input').value) / Number(plot.dataset.top)) * 100));
  line.className = `bv-line now sp-v-${step}`;
}

function tell(form) {
  const total = document.querySelector('.bv-total');
  if (!total) return;
  let count = 0, sum = 0, usual = 0;
  for (const box of form.querySelectorAll('input[name="take"]:checked')) {
    count += 1;
    usual += Number(box.dataset.usual);
    sum += read(box.closest('.bv-row').querySelector('.bv-amount input').value);
  }
  total.querySelector('[data-count]').textContent = String(count);
  const { currency } = total.dataset;
  if (!currency) return;
  const whole = (n) => `${Math.round(n).toLocaleString(document.documentElement.lang || 'de', { maximumFractionDigits: 0 })} ${currency}`;
  total.querySelector('[data-sum]').textContent = whole(sum);
  total.querySelector('[data-saved]').textContent = whole(Math.max(0, usual - sum));
}

document.addEventListener('change', (e) => {
  const box = e.target;
  if (!(box instanceof HTMLInputElement) || box.name !== 'take' || !box.closest('.bv-offers')) return;
  if (box.checked) {
    const parts = box.closest('.bv-parts');
    if (parts) parts.parentElement.querySelector('.bv-row input[name="take"]').checked = false;
    else for (const p of box.closest('li').querySelectorAll('.bv-parts input[name="take"]')) p.checked = false;
  }
  tell(box.form);
});
document.addEventListener('input', (e) => {
  const field = e.target;
  if (!(field instanceof HTMLInputElement) || !field.closest('.bv-amount')) return;
  // who writes an amount wants that budget
  const box = field.closest('.bv-row').querySelector('input[name="take"]');
  if (!box.checked) { box.checked = true; box.dispatchEvent(new Event('change', { bubbles: true })); }
  draw(field.closest('.bv-row'));
  tell(field.form);
});
