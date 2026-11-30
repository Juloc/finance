-- The text a contract is found by in the statement is its own field (ARCHITECTURE 14.10, review of D): it followed the editable name, so renaming a contract relinked
-- its payments to something else. provider_key stays what it was, derived from this text when it is set; the name is only what the person calls the contract.
alter table contracts add column match_text text not null default '' check (length(match_text) <= 100);
update contracts set match_text = name;
