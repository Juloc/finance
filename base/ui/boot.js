/* Runs before the first paint (a plain script in the head, not a module): applies the person's choice of light or dark and their colour from
 * the last visit, so the page does not flash in the wrong scheme or colour. Everything else waits for base.js. */
(function () {
  try {
    var scheme = localStorage.getItem('base.scheme');
    if (scheme === 'light' || scheme === 'dark') document.documentElement.dataset.scheme = scheme;
    // the person's own colour (0.5.1, COLOR-01): wins over the app's colour; every token derives from it
    var accent = localStorage.getItem('base.accent');
    if (/^#[0-9a-f]{6}$/.test(accent || '')) document.documentElement.style.setProperty('--accent-person', accent);
  } catch (e) { /* no storage: the device decides */ }
})();
