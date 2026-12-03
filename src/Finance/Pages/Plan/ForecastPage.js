// Prognose with script: a tap or a click on the chart chooses the day under it (the page of that day is the same forecast with the day in its address). Without script the form under the moves does the same.
const plot = document.querySelector('.plan-chart .ch-plot[data-from]');
const state = document.querySelector('.plan-day input[name="state"]');

function choose(event) {
  const days = Number(plot.dataset.days);
  if (!days) return;
  const box = plot.getBoundingClientRect();
  const at = Math.min(Math.max((event.clientX - box.left) / box.width, 0), 1);
  const day = new Date(plot.dataset.from + 'T00:00:00Z');
  day.setUTCDate(day.getUTCDate() + Math.round(at * (days - 1)));
  const parts = (state?.value ?? '').split('&').filter((p) => p && !p.startsWith('day='));
  parts.push('day=' + day.toISOString().slice(0, 10));
  location.assign('/forecast/' + encodeURIComponent(parts.join('&')));
}

if (plot) plot.addEventListener('click', choose);
