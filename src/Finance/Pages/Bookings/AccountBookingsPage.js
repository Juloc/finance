// Buchungen opens at today (PAGES.md, the owner's order of 2026-12-14, as in Finanzguru): the future days are ordinary day cards ABOVE today, so with script the first page scrolls to the first day that is not in the future
// (its head holds the anchor #today, which a link can carry for a page without script). No smooth scroll, and the module runs before the first paint, so the reader never sees the farthest future day.
// Not when the reader comes back or reloads (the browser restores the place itself), not when the address names a place (a fragment, or a cursor of Earlier / Later), not when there is no future above, and not while the notice of the fill (#fill-notice) is on the page: the page then opens at its top so the reader sees it.
// The same lines are in AccountBookingsPage.js (a page's script is found by its class name).
const params = new URLSearchParams(location.search);
const arrived = performance.getEntriesByType('navigation')[0]?.type === 'navigate';
const mark = document.getElementById('today');
if (mark && arrived && !location.hash && !params.has('after') && !params.has('before') && document.querySelector('.day.future') && !document.getElementById('fill-notice')) {
  const day = mark.closest('.day') ?? mark;
  const bar = document.querySelector('.list-bar');
  day.scrollIntoView({ block: 'start', behavior: 'instant' });
  // the search bar is sticky too, under the top bar: the day must start under it, not behind it (two passes, the bar changes its look while the page moves)
  for (let i = 0; bar && i < 2; i++) {
    const gap = day.getBoundingClientRect().top - bar.getBoundingClientRect().bottom;
    if (Math.abs(gap) > 1) scrollBy({ top: gap, behavior: 'instant' });
  }
}
