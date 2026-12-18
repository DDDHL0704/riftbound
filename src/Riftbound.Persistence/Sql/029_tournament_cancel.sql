-- PostgreSQL: allow Cancelled (3) without renumbering existing states. Safe to rerun.
alter table tournaments
    drop constraint if exists tournaments_status_check,
    add constraint tournaments_status_check check (status between 0 and 3);
