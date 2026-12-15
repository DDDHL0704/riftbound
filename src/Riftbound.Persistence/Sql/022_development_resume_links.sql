create table if not exists development_resume_links (
    source_room_id text primary key,
    resumed_room_id text not null unique references matches(match_id) on delete cascade,
    created_at timestamptz not null default now()
);
