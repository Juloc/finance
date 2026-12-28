// The box over a list ("Alle auswählen") ticks every box of it, and shows whether all, some or none are ticked. The page works without it, box by box.
const boxesOf = all => [...(all.closest('.tu-list, .tu-part')?.querySelectorAll('li input[type=checkbox]') ?? [])];
document.addEventListener('change', e => {
  const box = e.target;
  if (!(box instanceof HTMLInputElement) || box.type !== 'checkbox') return;
  if (box.hasAttribute('data-all')) {
    const on = box.checked;   // the answer of the first box below would change it
    for (const b of boxesOf(box)) if (b.checked !== on) { b.checked = on; b.dispatchEvent(new Event('change', { bubbles: true })); }
    return;
  }
  const all = box.closest('.tu-list, .tu-part')?.querySelector('input[data-all]');
  if (!all) return;
  const n = boxesOf(all), on = n.filter(b => b.checked).length;
  all.checked = on === n.length; all.indeterminate = on > 0 && on < n.length;
});
