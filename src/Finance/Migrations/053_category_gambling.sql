-- Freizeit › Glücksspiel (key leisure.gambling, ARCHITECTURE 13.2) for the people who were seeded before the key existed: under their Freizeit when they still have it and have no such key yet, named in the
-- language of their seed. A person without Freizeit (deleted or never seeded) gets nothing; the catalogue then falls up to what they have. Additive.
insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at)
select gen_random_uuid(), p.user_id, 'leisure.gambling', p.id, case when s.language = 'en' then 'Gambling' else 'Glücksspiel' end, null, 'star', 104, true, now(), now()
from categories p join category_seeds s on s.user_id = p.user_id
where p.key = 'leisure' and not exists (select 1 from categories x where x.user_id = p.user_id and x.key = 'leisure.gambling');
