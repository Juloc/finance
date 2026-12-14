-- ORDNEN-6: a transfer mark taken away by hand holds. 'none' is the person's decision "this is not a transfer" (like contract_source 'none'):
-- is_transfer stays false, and no rule, detection, link suggestion or file marks the booking again; marking it by hand is still possible.
alter table bookings drop constraint bookings_transfer_source_check;
alter table bookings add constraint bookings_transfer_source_check check (transfer_source in ('auto','rule','manual','import','none'));
alter table bookings drop constraint bookings_transfer_flag;
alter table bookings add constraint bookings_transfer_flag check ((transfer_id is null or is_transfer) and (is_transfer = (transfer_source is not null and transfer_source <> 'none')));
