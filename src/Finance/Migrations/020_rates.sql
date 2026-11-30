-- Exchange rates (ARCHITECTURE 15.1, 15.2): the ECB's daily reference rates, the same for everyone. The one table of the app (besides job_state) that
-- belongs to no person and says nothing about what a person holds: the fetch asks for every currency.
create table fx_rates (
  day date not null,
  currency char(3) not null check (currency ~ '^[A-Z]{3}$' and currency <> 'EUR'),    -- EUR is never stored: its rate is 1
  rate numeric not null check (rate > 0),                                              -- the value of 1 EUR in this currency on that day (the ECB's own form)
  fetched_at timestamptz not null,
  primary key (day, currency)
);
