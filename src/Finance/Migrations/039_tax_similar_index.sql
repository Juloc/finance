-- "Immer so zuordnen" counts, for a tax case without a merchant, the year's bookings with the same normalised counterparty (TaxStore.SimilarAsync); without this index every such count read all of the person's bookings.
create index bookings_counterparty_idx on bookings (user_id, counterparty_norm, day) where merchant_id is null and counterparty_norm <> '';
