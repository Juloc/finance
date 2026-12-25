// The row and the chip of "the same payment?" open their window over Start: the base's list row and chip only know links, so the mark is set as the link is pressed, before the dialog's own listener reads it.
// Without script the address is a page of the shell.
document.addEventListener('click', (e) => {
  const a = e.target instanceof Element ? e.target.closest('a[href^="/bookings/same/"]') : null;
  if (a) a.setAttribute('data-dialog', '');
}, true);
