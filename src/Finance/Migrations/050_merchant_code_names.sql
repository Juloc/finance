-- A merchant that the file import named (every one of its bookings has merchant_source 'import': nobody chose it by hand; merchants have no column of their own that tells who named them)
-- and whose name is only a reference code ("A-1a2b3c4d5e6f": every word has a digit in it, or is a letter, a dash and a run of letters and digits) gets the name the bank's texts give, as
-- CounterpartyName.Display reads a text with a star: the part before the star ("Beispielgrab* A-1a2b3c4d5e6f" is "Beispielgrab"). Its bookings stay linked; the old name stays a spelling and the new name is added
-- as one. A name another merchant of the person already has is not taken (the person merges them). A merchant with no text that has a star is left as it is. Running it again changes nothing.
with coded as (
  select m.id, m.user_id from merchants m
  where not exists (select 1 from regexp_split_to_table(btrim(m.name), '\s+') t where t <> '' and t !~ '[0-9]' and t !~ '^[A-Za-z]-[A-Za-z0-9]{4,}$')
    and exists (select 1 from bookings b where b.user_id = m.user_id and b.merchant_id = m.id)
    and not exists (select 1 from bookings b where b.user_id = m.user_id and b.merchant_id = m.id and b.merchant_source is distinct from 'import')
), texts as (
  select c.id, c.user_id, btrim(split_part(b.counterparty, '*', 1)) as word, count(*) as n
  from coded c join bookings b on b.user_id = c.user_id and b.merchant_id = c.id
  where position('*' in b.counterparty) > 1
  group by c.id, c.user_id, btrim(split_part(b.counterparty, '*', 1))
), best as (
  select distinct on (id) id, user_id,
         case when word = upper(word) then initcap(lower(word)) else word end as new_name
  from texts
  where length(word) between 2 and 100 and word ~ '[[:alpha:]]{2}' and word !~ '^[A-Za-z]-[A-Za-z0-9]{4,}$'
  order by id, n desc, word
), named as (
  select b.id, b.user_id, b.new_name, btrim(regexp_replace(upper(b.new_name), '[^[:alnum:]]+', ' ', 'g')) as new_norm from best b
), one as (
  select distinct on (user_id, new_norm) * from named n
  where new_norm <> '' and not exists (select 1 from merchants o where o.user_id = n.user_id and o.name_norm = n.new_norm)
  order by user_id, new_norm, id
), moved as (
  update merchants m set name = o.new_name, name_norm = o.new_norm, updated_at = now()
  from one o where m.user_id = o.user_id and m.id = o.id
  returning m.id, m.user_id, m.name_norm
)
insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at)
select gen_random_uuid(), user_id, id, name_norm, now() from moved
on conflict (user_id, spelling_norm) do nothing;
