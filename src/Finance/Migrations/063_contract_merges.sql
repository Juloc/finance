-- Two contracts of one provider can both be found by another one after a merge (ARCHITECTURE 14.2): an alias belongs to a contract, not to the person alone.
alter table contract_aliases drop constraint contract_aliases_pkey;
alter table contract_aliases add primary key (user_id, contract_id, provider_key);
