-- The Revolut statement is an import format of its own ('revolut'): the check of 004_imports.sql (carrying a generated name) is found by what it says and replaced.
do $$
declare c record;
begin
  for c in select conname from pg_constraint where conrelid = 'import_runs'::regclass and contype = 'c' and pg_get_constraintdef(oid) like '%finanzguru%'
  loop execute format('alter table import_runs drop constraint %I', c.conname); end loop;
end $$;
alter table import_runs add constraint import_runs_format_check check (format in ('csv','xlsx','mt940','camt','finanzguru','revolut'));
