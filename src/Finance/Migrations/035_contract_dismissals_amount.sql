-- "Nein" to a contract proposal is per size (ARCHITECTURE 14.2): one provider can have two plans, and a "no" to one is no "no" to the other.
-- 0 is every size: the rows from before keep meaning what they meant, and a request that names no amount still says no to the provider as a whole (a proposal's amount is always above 0).
alter table contract_dismissals add column amount numeric not null default 0;
alter table contract_dismissals alter column amount drop default;
alter table contract_dismissals drop constraint contract_dismissals_pkey;
alter table contract_dismissals add primary key (user_id, provider_key, currency, amount);
