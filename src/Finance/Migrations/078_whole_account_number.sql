-- The whole IBAN and the BIC of an account, kept only when the person asks for it (keep_iban), so they can be copied. The IBAN is sealed for its row (ARCHITECTURE 1.3); a BIC names a bank and is public.
-- Without keep_iban nothing changes: the token and the last four characters.
alter table accounts add column keep_iban boolean not null default false;
alter table accounts add column iban_sealed bytea;
alter table accounts add column bic text;
alter table accounts add constraint accounts_iban_kept check (keep_iban or iban_sealed is null);
