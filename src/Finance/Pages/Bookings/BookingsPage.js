// Buchungen opens at today (PAGES.md): the future days stand above it, so with script the first page scrolls to the head of the first day that is not in the future (it holds the anchor #today, which a link can carry
// for a page without script). Only the first page, only when the address names no place of its own, and only when there is a future above.
const mark = document.getElementById('today');
const params = new URLSearchParams(location.search);
if (mark && !location.hash && !params.has('after') && !params.has('before') && document.querySelector('.day.future')) {
  mark.scrollIntoView({ block: 'start' });
}
