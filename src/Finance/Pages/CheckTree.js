// The boxes of a CheckTree: the head turns all of its rows, a row says to its head whether all, some or none are ticked; the key at the end of a head folds the group. Listens on the document, so it also works for a window put in later.
const parts = (box) => { const group = box.closest('.ck-group'); return group.querySelector('.ck-rows') && { head: group.querySelector('.ck-head input'), rows: [...group.querySelectorAll('.ck-rows input')] }; };

function tell({ head, rows }) {
  const n = rows.filter((r) => r.checked).length;
  head.classList.remove('ck-part');
  head.checked = n > 0;
  head.indeterminate = n > 0 && n < rows.length;
}

function fold(group, on) {
  group.classList.toggle('open', on);
  group.querySelector('[data-ck-fold]')?.setAttribute('aria-expanded', on);
}

document.addEventListener('change', (e) => {
  const box = e.target;
  if (!(box instanceof HTMLInputElement) || !box.closest('.ck-row')) return;
  const group = parts(box);
  if (!group) return;
  if (box === group.head) { box.classList.remove('ck-part'); box.indeterminate = false; for (const r of group.rows) r.checked = box.checked; } else tell(group);
});

document.addEventListener('click', (e) => {
  const key = e.target.closest?.('[data-ck-fold], [data-ck-look]');
  if (!key) return;
  const form = key.closest('form');
  if (key.hasAttribute('data-ck-fold')) {
    const group = key.closest('.ck-group'), on = !group.classList.contains('open');
    const one = form.classList.contains('look-b') || form.classList.contains('look-c');       // there one group at a time shows what it holds
    if (one) for (const g of form.querySelectorAll('.ck-group.open')) fold(g, false);
    fold(group, on || form.classList.contains('look-b'));
    return;
  }
  form.classList.remove('look-a', 'look-b', 'look-c');
  form.classList.add('look-' + key.dataset.ckLook);
  for (const b of form.querySelectorAll('[data-ck-look]')) { b.classList.toggle('tonal', b === key); b.classList.toggle('ghost', b !== key); }
  for (const g of form.querySelectorAll('.ck-group.open')) fold(g, false);
  const first = key.dataset.ckLook === 'b' && form.querySelector('.ck-group:has(.ck-rows)');
  if (first) fold(first, true);
});
