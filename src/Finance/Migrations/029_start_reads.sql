-- Review of milestone 6 (ARCHITECTURE 16.10): the start page and the forecast each read every booking of the person for two things an index answers.
-- What is pending (the rows that are coming: the other half, the days after today, is the timeline index) and which currencies the person booked in (one step per currency, not one per booking).
create index bookings_pending_idx on bookings (user_id, day) where status = 'pending';
create index bookings_currency_idx on bookings (user_id, currency);
