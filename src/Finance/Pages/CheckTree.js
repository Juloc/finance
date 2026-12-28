// The boxes of a CheckTree: the head's turns all of its rows, a row says to its head whether all, some or none are ticked. Everything else is the browser's. Listens on the document, so it also works for a window put in later.
document.addEventListener('change', (e) => {
  const group = e.target.closest?.('.ck-group'), head = group?.querySelector('.ck-all input');
  if (!head) return;
  const rows = [...group.querySelectorAll('.ck-rows input')];
  if (e.target === head) for (const r of rows) r.checked = head.checked;
  const n = rows.filter((r) => r.checked).length;
  head.classList.remove('ck-part');
  head.checked = n > 0;
  head.indeterminate = n > 0 && n < rows.length;
});
