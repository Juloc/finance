-- The latest day of every (account, currency) of a person is read by a group-by over this index (ARCHITECTURE 4): one pass over the person's rows, then one probe per pair.
create index balances_latest_idx on balances (user_id, account_id, currency, as_of desc);
