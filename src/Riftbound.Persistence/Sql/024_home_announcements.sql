-- Persist home announcements and their original publish receipts across restarts.
create table if not exists announcements (
    id bigint generated always as identity primary key,
    client_id text not null unique,
    text text not null,
    created_at timestamptz not null,
    expires_at timestamptz,
    deleted boolean not null default false
);

create index if not exists idx_announcements_visible_created
    on announcements (created_at desc, id desc) where not deleted;
