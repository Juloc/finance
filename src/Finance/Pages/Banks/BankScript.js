// What the bank pages share (PAGE-01: each page works without it).

// Runs `run` once for each element of the page that matches, also for one that comes later: the card of a window is put into the page after its script was loaded.
export function shown(selector, run) {
  const seen = new WeakSet();
  const look = () => { for (const el of document.querySelectorAll(selector)) if (!seen.has(el)) { seen.add(el); run(el); } };
  look();
  new MutationObserver(look).observe(document.body, { childList: true, subtree: true });
}

// A wait shows (P-05): the button that was pressed becomes its spinner and a notice that already holds its room says what is being waited for.
export function busy() {
  shown('main form[method="post"], dialog form[method="post"], form[id="dialog-form"], form[id="confirm-form"], form[id="callback"]', (form) => {
    form.addEventListener('submit', (e) => {
      (e.submitter ?? document.querySelector(`button[form="${form.id}"]`) ?? form.querySelector('button[type="submit"]'))?.classList.add('busy');
      form.classList.add('asking');
    });
  });
}
