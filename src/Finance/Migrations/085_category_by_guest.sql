-- Who set a booking's category by hand: true is a person with a write share, false the owner, null nobody said (every row before this one, a file's and the app's). Only what is not a guest's teaches the owner
-- (LearnedHistory). Safe to run twice.
alter table bookings add column if not exists category_by_guest boolean;
