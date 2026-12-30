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
// A long list is posted as what was unticked, in one field: a form holds only so many values
document.addEventListener('submit', e => {
  const form = e.target;
  const left = form instanceof HTMLFormElement && form.querySelector('input[data-left]');
  if (!left) return;
  const boxes = [...form.querySelectorAll('input[name=pair]')];
  left.value = boxes.filter(b => !b.checked).map(b => b.value).join(',');
  form.querySelector('input[data-joined]').value = '1';
  // left out of this post only: the list stays as it is when the window comes back
  for (const b of boxes) b.disabled = true;
  setTimeout(() => boxes.forEach(b => { b.disabled = false; }));
}, true);
function texts(node) {
  const walk = document.createTreeWalker(node, NodeFilter.SHOW_TEXT), found = [];
  while (walk.nextNode()) found.push(walk.currentNode);
  return found;
}
