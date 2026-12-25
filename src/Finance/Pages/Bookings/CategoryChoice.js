// The choice of a category begins in its search field where there is a mouse; a finger gets no keyboard over the list.
if (matchMedia('(pointer: fine)').matches) document.querySelector('.cp-search input[name=q]')?.focus({ preventScroll: true });
