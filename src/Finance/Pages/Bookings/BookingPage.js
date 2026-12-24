// The note of a booking saves when the field is left: the form posts to its own page, and the new version of the row is taken from the answer, so a second change is not refused as "changed by somebody".
const form = document.getElementById('bp-note-form');
const note = form?.querySelector('textarea');
if (note) {
  let saved = note.value;
  note.addEventListener('change', async () => {
    if (note.value === saved) return;
    const value = note.value;
    const answer = await fetch(form.action, { method: 'post', body: new URLSearchParams(new FormData(form)) }).catch(() => null);
    const page = answer?.ok ? new DOMParser().parseFromString(await answer.text(), 'text/html') : null;
    const after = page?.querySelector('#bp-note-form textarea');
    // not stored (no network, somebody else changed it): send the form the plain way, so the page says why
    if (!after || after.value.trim() !== value.trim()) { form.requestSubmit(); return; }
    saved = value;
    form.querySelector('input[name=version]').value = page.querySelector('#bp-note-form input[name=version]').value;
  });
}
