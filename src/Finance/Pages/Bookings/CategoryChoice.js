// The choice of a category begins in its search field; a finger gets no keyboard over the list (the base's windows tell the two apart the same way).
if (!matchMedia('(pointer: coarse)').matches) document.querySelector('.cp-search input[name=q]')?.focus({ preventScroll: true });
