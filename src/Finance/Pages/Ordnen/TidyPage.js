// The box over a list ("Alle auswählen") ticks every box of it, and shows whether all, some or none are ticked. The page works without it, box by box.
const boxesOf = all => [...(all.closest('.tu-list, .tu-part')?.querySelectorAll('li input[type=checkbox]') ?? [])];
document.addEventListener('change', e => {
  const box = e.target;
  if (!(box instanceof HTMLInputElement) || box.type !== 'checkbox') return;
  if (box.hasAttribute('data-all')) {
    const turned = boxesOf(box).filter(b => b.checked !== box.checked);
    for (const b of turned) b.checked = box.checked;
    // whoever counts the ticked boxes (the bar of keys) hears of it once, not once for each of hundreds
    turned.at(-1)?.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  const all = box.closest('.tu-list, .tu-part')?.querySelector('input[data-all]');
  if (!all) return;
  const n = boxesOf(all), on = n.filter(b => b.checked).length;
  all.checked = on === n.length; all.indeterminate = on > 0 && on < n.length;
});
// The key of the list of doubled payments says how many are ticked
document.addEventListener('change', e => {
  const box = e.target;
  if (!(box instanceof HTMLInputElement) || !box.hasAttribute('data-picked') || !box.form) return;
  const n = [...box.form.querySelectorAll('input[data-picked]')].filter(b => b.checked).length;
  for (const key of document.querySelectorAll(`button[form="${box.form.id}"]`))
    for (const part of texts(key))
      part.nodeValue = part.nodeValue.replace(/\d+/, n);
});
function texts(node) {
  const walk = document.createTreeWalker(node, NodeFilter.SHOW_TEXT), found = [];
  while (walk.nextNode()) found.push(walk.currentNode);
  return found;
}
