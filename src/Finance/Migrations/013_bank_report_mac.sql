-- Review of phase B: the sameness of a depot report is told by an HMAC with a key outside the database (ContentMac), not by a plain SHA-256 that confirms a guess.
-- The reports kept so far were hashed the old way and cannot be hashed the new way without opening them; they are only a raw copy that nothing reads, and the next read of
-- the depot keeps its report again, so they are dropped.
delete from bank_raw_reports;
alter table bank_raw_reports rename column body_sha256 to body_mac;
