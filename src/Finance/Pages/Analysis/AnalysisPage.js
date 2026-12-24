// The twelve months with a finger: sliding over them shows the month under it (the pointer and the keyboard do that with CSS alone). A tap stays what it is, a link to the month; a slide that ends on another month opens nothing.
let hot = null, slid = false;

function show(month) {
  if (month === hot) return;
  hot?.classList.remove('an-hot');
  hot = month;
  hot?.classList.add('an-hot');
}

const monthAt = (event) => document.elementFromPoint(event.clientX, event.clientY)?.closest('.an-month') ?? null;

document.addEventListener('pointerdown', (event) => {
  if (event.pointerType === 'mouse') return;
  slid = false;
  show(event.target.closest('.an-month'));
});
document.addEventListener('pointermove', (event) => {
  if (event.pointerType === 'mouse' || !hot) return;
  const month = monthAt(event);
  if (!month || month === hot) return;
  slid = true;
  show(month);
});
document.addEventListener('click', (event) => {
  if (slid && event.target.closest('.an-month')) event.preventDefault();
  slid = false;
});
