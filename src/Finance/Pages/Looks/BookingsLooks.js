// The looks of the list (this branch only): the cursor stands in a search that was just opened. Everything else is the server's and the base's.
for (const find of document.querySelectorAll('.fin-find')) find.addEventListener('toggle', () => { if (find.open) find.querySelector('input[type="search"]').focus(); });
