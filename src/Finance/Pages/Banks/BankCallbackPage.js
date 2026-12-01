import { busy } from './BankScript.js';

// The bank sent the browser back: what it said is in the form, and sending it makes the connection. With script it is sent at once; without, the button is.
busy();
document.querySelector('form#callback')?.requestSubmit();
