import { busy } from './BankScript.js';

// The sign-in of a bank: with script only the fields of the chosen way show (without script all do, and the server reads the chosen way's).
busy();
const choice = document.querySelector('select[name="auth_method"]');
const groups = [...document.querySelectorAll('.sign-method[data-method]')];
function show() {
  for (const g of groups) g.hidden = choice !== null && g.dataset.method !== choice.value;
}
choice?.addEventListener('change', show);
show();
