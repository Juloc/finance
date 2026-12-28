-- "Frei bis zum Gehalt" and what is still owed stood over the start page for everybody; now they are cards of the board like the others: a person who arranged their page finds both at the same place, on top of both devices
update user_settings set value = jsonb_set(jsonb_set(value,
    '{pc}', '[{"id":"free","kind":"free","width":4,"settings":{"parts":"closed"}},{"id":"owed","kind":"owed","width":4}]'::jsonb || (value -> 'pc')),
    '{phone}', '[{"id":"free","kind":"free","width":2,"settings":{"parts":"closed"}},{"id":"owed","kind":"owed","width":2}]'::jsonb || (value -> 'phone'))
where key = 'start.board' and jsonb_typeof(value -> 'pc') = 'array' and jsonb_typeof(value -> 'phone') = 'array'
  and jsonb_array_length(value -> 'pc') <= 22 and jsonb_array_length(value -> 'phone') <= 22;
-- there is one look of the card now, nothing to choose
delete from user_settings where key = 'free.version';
