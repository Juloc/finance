-- The ways of the built-in catalogue are told apart (ARCHITECTURE 13.2): 'chain' (a known chain), 'word' (a trade word in the name), 'mcc' (the card's merchant code); 'catalog' stays for its purpose words and for what it decided before. 'ai' is kept for a category the AI gives.
alter table bookings drop constraint bookings_category_source_check;
alter table bookings add constraint bookings_category_source_check check (category_source in ('manual','import','rule','learned','catalog','contract','chain','word','mcc','ai'));

-- The day the category was decided, shown with its source. Rows from before have none. A trigger keeps it, so no writer can forget it; a writer that brings the day itself (a restore, a way back) keeps its own.
alter table bookings add column category_decided_on date;

create function booking_category_day() returns trigger language plpgsql as $$
begin
  if tg_op = 'INSERT' then
    if new.category_source is not null and new.category_decided_on is null then new.category_decided_on := current_date; end if;
  elsif (new.category_id, new.category_source) is distinct from (old.category_id, old.category_source) and new.category_decided_on is not distinct from old.category_decided_on then
    new.category_decided_on := case when new.category_source is null then null else current_date end;
  end if;
  return new;
end $$;
create trigger booking_category_day before insert or update of category_id, category_source on bookings for each row execute function booking_category_day();
