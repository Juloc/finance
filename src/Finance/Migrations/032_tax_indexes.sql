-- The foreign keys of tax_candidates cascade (a booking or a split line that goes takes its cases along); without an index on the referencing columns every such delete scanned the whole table
-- (ARCHITECTURE 20.1). Not partial: the cascade looks a booking up whether or not it has a line.
create index tax_candidates_booking_idx on tax_candidates (user_id, booking_id);
create index tax_candidates_line_idx on tax_candidates (line_id);
-- The same for three pointers that cascade (on delete set null) or are looked up from the booking side, so deleting a booking or a person (AUTH-12) and a rollback do not scan:
create index bookings_refund_of_idx on bookings (user_id, refund_of_id) where refund_of_id is not null;     -- set null of refund_of_id; the refunds of a booking
create index bookings_ended_by_idx on bookings (user_id, ended_by_id) where ended_by_id is not null;       -- set null of ended_by_id: the pending row's successor
create index booking_successors_new_idx on booking_successors (user_id, new_id) where new_id is not null;  -- set null of new_id
create index import_effects_booking_idx on import_effects (user_id, booking_id);                           -- a rollback and the keeping of a decided booking look an effect up by its booking
