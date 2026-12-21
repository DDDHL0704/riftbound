-- PostgreSQL, rerunnable. Existing accounts display their handle without a backfill.
alter table player_identity add column if not exists display_name text;
alter table player_identity add column if not exists display_name_key text;

-- The application normalizes both name keys identically, independently of the database locale.
create unique index if not exists ux_player_identity_display_name_key
    on player_identity (display_name_key) where display_name_key is not null;
