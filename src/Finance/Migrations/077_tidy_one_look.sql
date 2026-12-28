-- "Aufräumen" has one look now, laid out by the width of the window: nothing to choose
delete from user_settings where key = 'tidy.version';
