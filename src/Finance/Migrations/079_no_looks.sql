-- What was offered in two or three looks has one now: no choice of a look is kept
delete from user_settings where key in ('looks', 'cards.plans');
