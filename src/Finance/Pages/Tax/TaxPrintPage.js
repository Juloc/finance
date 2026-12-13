// The print button of the tax print view: the browser makes the PDF. Without script the person uses the browser's own print command.
document.addEventListener('click', function (e) {
  var t = e.target instanceof Element ? e.target.closest('[data-print]') : null;
  if (t) { e.preventDefault(); window.print(); }
});
