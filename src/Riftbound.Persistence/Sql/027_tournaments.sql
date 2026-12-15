create table if not exists tournaments (
    id uuid primary key,
    organizer_handle text not null references player_identity(handle) on update cascade,
    settings jsonb not null,
    created_at timestamptz not null,
    status integer not null check (status between 0 and 2),
    version bigint not null check (version >= 0),
    seed bigint,
    total_rounds integer not null check (total_rounds between 0 and 4),
    finished_at timestamptz
);
create index if not exists tournaments_status_created_idx on tournaments(status, created_at desc, id);
create index if not exists tournaments_organizer_idx on tournaments(organizer_handle);

create table if not exists tournament_entries (
    tournament_id uuid not null references tournaments(id) on delete cascade,
    id uuid not null,
    position integer not null,
    account_handle text not null references player_identity(handle) on update cascade,
    active boolean not null,
    -- Registration time, private deck/pool, withdrawal, seed and final place.
    data jsonb not null,
    primary key (tournament_id, id),
    unique (tournament_id, position)
);
create unique index if not exists tournament_entries_active_account_idx on tournament_entries(account_handle) where active;
create index if not exists tournament_entries_account_idx on tournament_entries(account_handle);

create table if not exists tournament_rounds (
    tournament_id uuid not null references tournaments(id) on delete cascade,
    number integer not null check (number between 1 and 4),
    data jsonb not null,
    primary key (tournament_id, number)
);

create table if not exists tournament_pairings (
    tournament_id uuid not null,
    round integer not null,
    table_number integer not null check (table_number between 1 and 8),
    first_entry_id uuid,
    second_entry_id uuid,
    data jsonb not null,
    primary key (tournament_id, round, table_number),
    foreign key (tournament_id, round) references tournament_rounds(tournament_id, number) on delete cascade,
    -- Check after the aggregate's cascades have removed both pairings and entrants.
    foreign key (tournament_id, first_entry_id) references tournament_entries(tournament_id, id) deferrable initially deferred,
    foreign key (tournament_id, second_entry_id) references tournament_entries(tournament_id, id) deferrable initially deferred,
    check (first_entry_id is distinct from second_entry_id or first_entry_id is null)
);

create table if not exists tournament_pairing_rooms (
    tournament_id uuid not null,
    round integer not null,
    table_number integer not null,
    attempt integer not null check (attempt >= 1),
    room_id text not null unique,
    -- Opened/entered times and deadlines.
    data jsonb not null,
    primary key (tournament_id, round, table_number, attempt),
    foreign key (tournament_id, round, table_number) references tournament_pairings on delete cascade
);

create table if not exists tournament_results (
    tournament_id uuid not null,
    round integer not null,
    table_number integer not null,
    -- Result, actual game score, points, reason and originating log position.
    data jsonb not null,
    primary key (tournament_id, round, table_number),
    foreign key (tournament_id, round, table_number) references tournament_pairings on delete cascade
);
