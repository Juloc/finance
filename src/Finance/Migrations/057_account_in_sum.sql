-- Whether an account counts in the sum on top of Konten (the check mark of its card). A thing of its own: it changes nothing in the net worth (in_net_worth).
-- What a person pays with day by day counts from the start (current accounts, credit cards, cash, wallets); what is put aside or owed does not (savings, depots, loans, the rest).
alter table accounts add column in_sum boolean not null default true;
update accounts set in_sum = kind in ('current', 'credit_card', 'cash', 'wallet');
