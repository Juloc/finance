-- Sharing a single account with another person of the installation (ARCHITECTURE 17, DATA-03). A share names one account and one person; the owner is
-- accounts.user_id and is never copied, so the two cannot drift. Nothing is readable through a share until the invited person has accepted.
create table account_shares (
  account_id  uuid not null references accounts (id) on delete cascade,
  person_id   uuid not null references users (id) on delete cascade,     -- the person it is shared WITH
  mode        text not null check (mode in ('viewer','editor')),
  state       text not null check (state in ('invited','active')),
  invited_at  timestamptz not null,
  accepted_at timestamptz,
  primary key (account_id, person_id),
  check ((state = 'active') = (accepted_at is not null))
);
create index account_shares_person_idx on account_shares (person_id, state);

-- a share with its own owner makes no sense and no CHECK can see across tables, so a trigger says no
create function account_shares_not_owner() returns trigger language plpgsql as $$
begin
  if new.person_id = (select user_id from accounts where id = new.account_id) then raise exception 'share.self'; end if;
  return new;
end $$;
create trigger account_shares_not_owner before insert or update of person_id, account_id on account_shares
  for each row execute function account_shares_not_owner();

-- who made a booking when it was not the owner (a person who may change a shared account): the booking belongs to the account all the same
alter table bookings add column made_by uuid references users (id) on delete set null;

-- the ONE place that says who may reach which account: the owner, and every person with an ACTIVE share
create view account_access as
  select a.id as account_id, a.user_id as owner_id, a.user_id as person_id, 'owner'::text as access from accounts a
  union all
  select s.account_id, a.user_id, s.person_id, s.mode from account_shares s join accounts a on a.id = s.account_id where s.state = 'active';

-- What a person who is shared with sees: one view per kind of row, with the columns they may see and no others. Each has person_id and is read with
-- "where person_id = @me"; nothing reads a shared row's table through any other door.
create view shared_accounts as   -- no iban_token, no group, no in_net_worth, no counts_as_id, no connection: those are the owner's
  select x.person_id, x.owner_id, x.access, a.id, a.kind, a.name, a.institution, a.currency, a.iban_last4, a.source, a.is_active
  from account_access x join accounts a on a.id = x.account_id where x.access <> 'owner';

create view shared_balances as
  select x.person_id, b.id, b.account_id, b.amount, b.currency, b.type, b.source, b.as_of, b.captured_at
  from account_access x join balances b on b.account_id = x.account_id and b.user_id = x.owner_id where x.access <> 'owner';

create view shared_bookings as   -- no raw, no key, no counter_iban_token, no contract link, no first_seen_at; a refund points only at a booking that is shared, too
  select x.person_id, x.owner_id, x.access, b.id, b.account_id, b.status, b.day, b.booking_day, b.value_day, b.amount, b.currency,
         b.counterparty, b.purpose, b.mcc, b.note, b.is_ignored, b.is_transfer, b.category_id, b.category_source, b.merchant_id, b.updated_at, b.ended_at,
         (left(b.key, 7) = 'manual:') as is_manual, coalesce(b.made_by = x.person_id, false) as made_by_me,
         case when exists (select 1 from bookings o join account_access y on y.account_id = o.account_id and y.person_id = x.person_id and y.access <> 'owner'
                           where o.id = b.refund_of_id and o.user_id = b.user_id) then b.refund_of_id end as refund_of_id,
         exists (select 1 from booking_lines l where l.booking_id = b.id and l.user_id = b.user_id) as has_lines
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id where x.access <> 'owner';

create view shared_booking_lines as
  select x.person_id, l.id, l.booking_id, l.amount, l.note, l.sort, l.category_id
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id
  join booking_lines l on l.booking_id = b.id and l.user_id = b.user_id where x.access <> 'owner';

-- a merchant is read through a booking that names it: its name, its colour and symbol, the version of its picture (never its spellings or its rules)
create view shared_merchants as
  select distinct x.person_id, m.id, m.name, m.color, m.icon,
         (select encode(substring(p.sha256 from 1 for 4), 'hex') from merchant_pictures p where p.user_id = m.user_id and p.merchant_id = m.id) as picture_version
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id
  join merchants m on m.id = b.merchant_id and m.user_id = b.user_id where x.access <> 'owner';

-- the owner's categories as the guest's picker: the ones his shared bookings and lines use, with their ancestors; a person who may change also gets the whole tree
-- (he cannot pick a category he cannot see), not the archived ones
create view shared_categories as
  with recursive seed as (
    select x.person_id, x.owner_id, b.category_id as id from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id
      where x.access <> 'owner' and b.category_id is not null
    union
    select x.person_id, x.owner_id, l.category_id from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id
      join booking_lines l on l.booking_id = b.id and l.user_id = b.user_id where x.access <> 'owner' and l.category_id is not null
    union
    select x.person_id, x.owner_id, c.id from account_access x join categories c on c.user_id = x.owner_id where x.access = 'editor' and c.archived_at is null
  ), tree as (
    select person_id, owner_id, id from seed
    union
    select t.person_id, t.owner_id, c.parent_id from tree t join categories c on c.id = t.id and c.user_id = t.owner_id where c.parent_id is not null
  )
  select distinct t.person_id, t.owner_id, c.id, c.key, c.parent_id, c.name, c.color, c.icon, c.sort, c.archived_at is not null as archived
  from tree t join categories c on c.id = t.id and c.user_id = t.owner_id;

-- Budgets and contracts of the owner, as far as a guest may see them (ARCHITECTURE 17.4): full when everything they count lies in accounts shared with the person,
-- partial when some of it does (no figure: a figure from half the data is a wrong figure), nothing otherwise. Only ids and the verdict: what is shown is read by the store.
create view shared_budgets as
  select s.person_id, s.owner_id, s.id, case when s.shared_n = s.total_n then 'full' else 'partial' end as visibility
  from (select ba.user_id as owner_id, ba.budget_id as id, x.person_id, count(*) as shared_n,
               (select count(*) from budget_accounts t where t.budget_id = ba.budget_id and t.user_id = ba.user_id) as total_n
        from budget_accounts ba join account_access x on x.account_id = ba.account_id and x.access <> 'owner'
        group by ba.user_id, ba.budget_id, x.person_id) s;

create view shared_contracts as   -- by the bookings of the last twelve months that are linked to the contract
  select s.person_id, s.owner_id, s.id, case when s.shared_n = s.total_n then 'full' else 'partial' end as visibility
  from (select o.user_id as owner_id, o.contract_id as id, x.person_id, count(*) as shared_n,
               (select count(*) from bookings t where t.contract_id = o.contract_id and t.user_id = o.user_id and t.day >= current_date - 365) as total_n
        from bookings o join account_access x on x.account_id = o.account_id and x.access <> 'owner'
        where o.contract_id is not null and o.day >= current_date - 365
        group by o.user_id, o.contract_id, x.person_id) s;
