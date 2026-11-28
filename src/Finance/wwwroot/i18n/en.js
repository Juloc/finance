/* English texts of this app. The same keys as de.js, one entry per line (I18N-01). */
export default {
  'nav.start': 'Finances',
  'start.title': 'Finances',
  'start.soon.title': 'The pages are coming soon',
  'start.soon.text': 'Accounts, bookings and import are being built. Until then there is nothing to see here yet.',
  // the codes the server answers with (I18N-02); a field shows the text of its code
  'err.money.currency_invalid': 'A currency is three capital letters, for example EUR.',
  'err.money.currency_unknown': 'The app does not know this currency.',
  'err.money.too_many_digits': 'The amount has more decimals than the currency has.',
  'err.balance.future': 'A balance cannot lie in the future.',
  'err.group.default': 'The default group cannot be deleted.',
  'err.account.not_manual': 'Only a manual account can be deleted. You can hide this one.',
  'err.account.has_bookings': 'An account with bookings cannot be deleted.',
  'err.booking.account_not_manual': 'Bookings by hand exist only on manual accounts.',
  'err.booking.not_manual': 'Only a booking made by hand can be deleted. You can ignore this one.',
  'err.booking.zero': 'A booking of 0 moves no money.',
  'err.booking.future': 'A booking by hand cannot lie in the future.',
};
