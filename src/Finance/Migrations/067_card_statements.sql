-- A credit card statement as a PDF is an import format of its own ('pdf'), as 044 did for Revolut's.
do $$
declare c record;
begin
  for c in select conname from pg_constraint where conrelid = 'import_runs'::regclass and contype = 'c' and pg_get_constraintdef(oid) like '%finanzguru%'
  loop execute format('alter table import_runs drop constraint %I', c.conname); end loop;
end $$;
alter table import_runs add constraint import_runs_format_check check (format in ('csv','xlsx','mt940','camt','finanzguru','revolut','pdf'));
