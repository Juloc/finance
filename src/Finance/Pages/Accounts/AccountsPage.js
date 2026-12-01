// Remembers which groups of Konten are folded. The browser folds a group by itself (a details element); this only tells the server, so every device shows the same. Without script the button of each group does it.
const template = document.querySelector('.group-tools form');
if (template) {
  for (const group of document.querySelectorAll('details.group-card[data-group]')) {
    group.dataset.was = String(group.open);
    group.addEventListener('toggle', () => {
      if (String(group.open) === group.dataset.was) return;
      group.dataset.was = String(group.open);
      const data = new FormData(template);
      // a group whose key says "open" lists its open state (the group that starts folded)
      const folded = 'inverse' in group.dataset ? group.open : !group.open;
      data.set('group', group.dataset.group);
      data.set('folded', folded ? '1' : '0');
      fetch(template.action, { method: 'POST', body: data, redirect: 'manual', credentials: 'same-origin' }).catch(() => {});
    });
  }
}
