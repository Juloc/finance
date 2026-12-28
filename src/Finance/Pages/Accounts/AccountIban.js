// The IBAN on an account's card: a tap copies it and says so in its place for a moment. The eye is a check box and needs no script.
import { announce } from '../c/dom.js';

document.addEventListener('click', async (e) => {
  const key = e.target.closest?.('[data-iban]');
  if (!key || key.classList.contains('done')) return;
  try { await navigator.clipboard.writeText(key.dataset.iban); } catch { key.parentElement.querySelector('input').checked = true; return; }
  key.classList.add('done');
  announce(key.dataset.done);
  setTimeout(() => key.classList.remove('done'), 1600);
});
