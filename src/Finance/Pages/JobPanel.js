// A job's panel with script. The live region swaps the panel's markup when the registry says a step moved; this reads the page again when the job is done (the page then shows the next step, or the result), and asks the panel
// again every few seconds while it runs, so a stream that is late or lost costs a few seconds and nothing else. Without script the panel's own refresh does the same, slower (JobPanel.cs).
const region = document.querySelector('b-region[data-region="job"]');
if (region) {
  const state = () => region.querySelector('[data-job]')?.dataset.job;
  // the stream and this asking write into one region: the asking only runs when the stream was silent for a while, so an older answer never lands on a newer one (the numbers would jump back)
  let changed = Date.now();
  new MutationObserver(() => { changed = Date.now(); if (state() === 'done') location.reload(); }).observe(region, { childList: true, subtree: true });
  const tick = setInterval(() => {
    if (!region.isConnected || state() !== 'running') { clearInterval(tick); return; }
    if (Date.now() - changed > 6000) region.refresh();
  }, 3000);
}
