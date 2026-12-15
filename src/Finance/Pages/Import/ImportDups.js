// Doppelte with script: a tile takes effect at once (the form is posted as "Auswahl übernehmen" would, so the field choices of "Dieselbe" open right away),
// and the page comes back to where it was. Without script the button "Auswahl übernehmen" does the same (ImportUploadPage.Doubles).
const form = document.getElementById('dups');
if (form) {
  const save = form.querySelector('button[name="pick"][value="save"]');
  const key = 'dups-y:' + location.pathname;
  const y = sessionStorage.getItem(key);
  if (y !== null) { sessionStorage.removeItem(key); requestAnimationFrame(() => window.scrollTo(0, +y)); }
  save?.closest('.form-actions')?.setAttribute('hidden', '');
  form.addEventListener('change', e => {
    const t = e.target;
    if (!(t instanceof HTMLInputElement) || t.type !== 'radio') return;
    sessionStorage.setItem(key, String(window.scrollY));
    form.requestSubmit(save ?? undefined);
  });
}
