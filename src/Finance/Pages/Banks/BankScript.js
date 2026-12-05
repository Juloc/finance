// What the bank pages share (PAGE-01: each page works without it). A wait shows (P-05): the button that was pressed becomes its spinner and a notice that already holds its room says what is being waited for.
export function busy() {
  for (const form of document.querySelectorAll('main form[method="post"], dialog form[method="post"], form[id="dialog-form"], form[id="confirm-form"], form[id="callback"]')) {
    form.addEventListener('submit', (e) => {
      (e.submitter ?? document.querySelector(`button[form="${form.id}"]`) ?? form.querySelector('button[type="submit"]'))?.classList.add('busy');
      form.classList.add('asking');
    });
  }
}
