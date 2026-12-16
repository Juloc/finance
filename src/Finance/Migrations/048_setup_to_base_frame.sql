-- The guided setup runs on the base's frame (/setup/steps), whose state is the person setting base.setup. Copy what each person marked in the old setup, so nobody starts again:
-- a row means the setup was begun; the steps confirmed or put off keep their marks (the base ignores a mark of a step it does not allow); a dismissed reminder is a hidden banner (no dismissedKeys: hidden for every step).
-- The way stays in setup_progress.way (the step Wie reads it); marks and dismissed are not read any more.
insert into user_settings (user_id, key, value)
select p.user_id, 'base.setup',
       jsonb_build_object(
         'started', true,
         'dismissed', p.dismissed,
         'skipped', coalesce((select jsonb_agg(m.key order by m.key) from jsonb_each_text(p.marks) m where m.value = 'skipped'), '[]'::jsonb),
         'confirmed', coalesce((select jsonb_agg(m.key order by m.key) from jsonb_each_text(p.marks) m where m.value = 'confirmed'), '[]'::jsonb))
from setup_progress p
on conflict (user_id, key) do nothing;
