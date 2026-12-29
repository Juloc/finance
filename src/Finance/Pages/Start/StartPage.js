// Start itself: the card that was changed has the focus, and "Anpassen" opens the width of this window. The window that puts a card together has its own script (StartWindow.js).
// the card that was added or changed has the focus (its address names it once)
function focusCard() {
  if (!location.search.includes('focus=')) return;
  const url = new URL(location.href);
  const card = document.querySelector(`.ge-card[data-id="${CSS.escape(url.searchParams.get('focus') || '')}"]`);
  if (!card) return;
  url.searchParams.delete('focus');
  history.replaceState(history.state, '', url);
  card.focus({ preventScroll: true });
  card.scrollIntoView({ block: 'center' });
}
new MutationObserver(focusCard).observe(document.body, { childList: true, subtree: true });
requestAnimationFrame(focusCard);

// "Anpassen" opens the cards of this window's width; without script the computer's, and the page has the keys for both
document.addEventListener('click', (e) => { const a = e.target.closest?.('a[href="/?edit=1"]'); if (a && innerWidth < 900) a.href = '/?edit=1&device=phone'; }, true);
