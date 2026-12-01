-- The balance at the end of a day (Logic/DayEnds, the head of a day in Buchungen) sums the booked rows of one account and currency over a range of days: an index with the amount in it
-- answers that without touching the rows (index-only), which is the difference between 45 ms and 15 ms for the far pages of a list of 100 000 bookings.
create index bookings_day_end_idx on bookings (user_id, account_id, currency, day) include (amount) where status = 'booked';
