-- A budget's scope must not widen silently (ARCHITECTURE 14.10, review of D): deleting an account, a merchant or a collection that a budget names was a cascade, which took the
-- row out of the scope and left a budget that counted more than the person meant. It is refused now, like a category in a scope already was; a merge moves the scope instead.
alter table budget_accounts    drop constraint budget_accounts_account_id_user_id_fkey,       add foreign key (account_id, user_id)       references accounts (id, user_id)    on delete restrict;
alter table budget_merchants   drop constraint budget_merchants_merchant_id_user_id_fkey,     add foreign key (merchant_id, user_id)      references merchants (id, user_id)   on delete restrict;
alter table budget_collections drop constraint budget_collections_collection_id_user_id_fkey, add foreign key (collection_id, user_id)    references collections (id, user_id) on delete restrict;
