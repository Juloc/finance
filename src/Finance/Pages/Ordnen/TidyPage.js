// "Alle abwählen" and back: the boxes of the open payee, or of the proposals. The page works without it, box by box.
document.addEventListener('click', e => {
  const key = e.target.closest?.('#tu-all');
  if (!key) return;
  const boxes = [...document.querySelectorAll('.tu-rows input[type=checkbox], .tu-list input[type=checkbox]')], on = !boxes.some(b => b.checked);
  for (const b of boxes) b.checked = on;
});
