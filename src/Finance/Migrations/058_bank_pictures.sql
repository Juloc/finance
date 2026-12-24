-- The pictures of the banks (ARCHITECTURE 13.7): one row per key of the app's table of banks, for the whole installation; no person is in it. A row without a picture is a try that
-- brought nothing: tried_at says when, so it is not asked again soon. The website is never stored as given, only the constant of the table it came from.
create table bank_pictures (
  key text primary key,
  content_type text check (content_type in ('image/png','image/jpeg','image/webp')),
  bytes bytea check (octet_length(bytes) <= 262144),
  sha256 bytea,
  width int check (width between 1 and 1024), height int check (height between 1 and 1024),
  source_host text,
  tried_at timestamptz not null,
  fetched_at timestamptz,
  check (num_nulls(content_type, bytes, sha256, width, height, source_host, fetched_at) in (0, 7))
);
