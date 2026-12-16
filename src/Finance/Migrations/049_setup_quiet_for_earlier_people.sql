-- A person who used Finanzen before this change but never opened the old setup was never led there; keep it so: begun and hidden, so no first-visit
-- redirect and no banner surprise them. /setup/steps stays open to them. Only people who come after this script start the setup on their first visit.
insert into user_settings (user_id, key, value)
select u.id, 'base.setup', jsonb_build_object('started', true, 'dismissed', true, 'skipped', '[]'::jsonb, 'confirmed', '[]'::jsonb)
from users u
on conflict (user_id, key) do nothing;
