-- A step of "Aufräumen" that said "these are transfers" instead of a category (ARCHITECTURE 13.12): only for the chosen bookings, or for this payee from now on too.
alter table tidy_steps add column transfer text check (transfer in ('once', 'always'));

-- The AI can propose the same: money between the person's own accounts, no category.
alter table tidy_offers add column transfer boolean not null default false;
alter table tidy_offers add constraint tidy_offers_one check (not transfer or category_id is null);
