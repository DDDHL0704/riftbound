-- Store daily rating suppression and administrator voids for ranked results.
alter table match_results add column if not exists rating_suppressed_reason text;
alter table match_results add column if not exists voided boolean not null default false;
alter table match_results add column if not exists void_reason text;
alter table match_results add column if not exists voided_by text;
alter table match_results add column if not exists voided_at timestamptz;
alter table player_identity add column if not exists ban_until_utc timestamptz;
alter table player_identity add column if not exists ban_set_by text;

create table if not exists anti_cheat_admin_audit (
    id bigserial primary key,
    action text not null,
    actor text not null,
    target text not null,
    reason text not null,
    created_at timestamptz not null default now()
);
