-- Stores published deck snapshots, publication receipts, and deck usage counters.
create table if not exists published_decks (
    id bigint generated always as identity primary key,
    account_handle text not null references player_identity(handle) on delete cascade deferrable initially deferred,
    client_id text not null,
    title text not null,
    description text not null,
    legend_card_no text not null,
    main_colors text[] not null,
    fingerprint text not null,
    deck jsonb not null,
    published_at timestamptz not null,
    withdrawn boolean not null default false,
    unique (account_handle, client_id)
);
create index if not exists published_decks_author_time_idx on published_decks(account_handle, published_at desc);
create index if not exists published_decks_new_idx on published_decks(published_at desc, id desc) where not withdrawn;
create index if not exists published_decks_legend_idx on published_decks(legend_card_no, published_at desc, id desc)
    where not withdrawn;

create table if not exists deck_usage (
    fingerprint text primary key,
    matches integer not null,
    wins integer not null
);
