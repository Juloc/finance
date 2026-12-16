// The guided setup, step "Enable Banking": every ten seconds the page asks again (the same post the button of the check makes) and swaps the list of checks in place, so the person keeps their place. Without script the button does the same and the page loads again.
const find = () => document.querySelector('[data-setup-live]');
const formOf = (box) => [...box.querySelectorAll('form')].find((f) => f.querySelector('input[name="do"][value="recheck"]'));
if (find() && formOf(find())) {
  let busy = false;
  window.setInterval(async () => {
    const box = find();
    if (busy || document.hidden || !box || !formOf(box) || box.dataset.setupLive === 'ok') return;
    busy = true;
    try {
      const form = formOf(box);
      const answer = await fetch(form.action, { method: 'POST', body: new URLSearchParams(new FormData(form)), credentials: 'same-origin' });
      const fresh = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('[data-setup-live]');
      if (fresh && fresh.dataset.setupLive === 'ok') location.reload();
      else if (fresh) box.replaceWith(document.importNode(fresh, true));
    } catch { /* the next round tries again */ }
    busy = false;
  }, 10000);
}
