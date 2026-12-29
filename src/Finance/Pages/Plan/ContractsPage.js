// Verträge with script: choosing the order sends its form at once, as the filters do. Everything is a page of its own with its address; the search goes on Enter.
document.addEventListener('change', (event) => {
  if (event.target.matches?.('.vt-form select')) event.target.form.requestSubmit();
});
