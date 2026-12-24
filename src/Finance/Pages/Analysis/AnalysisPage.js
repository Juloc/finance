// A press on a column of the twelve months opens that month, by the link beside the chart. A finger that slides over the columns only reads them (the base's chart shows the month under it).
let from = null;

document.addEventListener('pointerdown', (event) => { from = { x: event.clientX, y: event.clientY }; });
document.addEventListener('click', (event) => {
  const flow = event.target.closest('.an-flow');
  if (!flow || event.target.closest('a, button') || (from && Math.hypot(event.clientX - from.x, event.clientY - from.y) > 10)) return;
  const columns = [...flow.querySelectorAll('.ch-col')];
  const at = columns.findIndex((column) => { const box = column.getBoundingClientRect(); return event.clientX >= box.left && event.clientX <= box.right && event.clientY >= box.top && event.clientY <= box.bottom; });
  flow.querySelector(`a[data-month="${at}"]`)?.click();
});
