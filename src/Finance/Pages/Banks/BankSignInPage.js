import { busy } from './BankScript.js';

// The sign-in of a bank: with script only the fields of the chosen way show (without script all do, and the server reads the chosen way's).
busy();
const choice = document.querySelector('select[name="auth_method"]');
const groups = [...document.querySelectorAll('.sign-method[data-method]')];
// a hidden way's fields are switched off, so they neither stop the form nor are sent; the shown way's fields are asked for
function show() {
  for (const g of groups) {
    const off = choice !== null && g.dataset.method !== choice.value;
    g.hidden = off;
    for (const input of g.querySelectorAll('input')) {
      input.disabled = off;
      input.required = !off && input.dataset.required === '1';
    }
  }
}
choice?.addEventListener('change', show);
show();
