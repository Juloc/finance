// The boxes of a CheckTree: the head turns all of its rows, a row says to its head whether all, some or none are ticked. Listens on the document, so it also works for a dialog that is put in later.
const parts = (box) => { const group = box.closest('.ck-group'); return group && { head: group.querySelector('summary input'), rows: [...group.querySelectorAll('.ck-rows input')] }; };

function tell({ head, rows }) {
  const n = rows.filter((r) => r.checked).length;
  head.classList.remove('ck-part');
  head.checked = n > 0;
  head.indeterminate = n > 0 && n < rows.length;
}

document.addEventListener('change', (e) => {
  const box = e.target;
  if (!(box instanceof HTMLInputElement) || !box.closest('.ck-row')) return;
  const group = parts(box);
  if (!group) return;
  if (box === group.head) { box.classList.remove('ck-part'); for (const r of group.rows) r.checked = box.checked; } else tell(group);
});
