-- Stores account-owned editable decks and their timestamps.
create table if not exists account_decks (
    account_handle text not null references player_identity(handle) on delete cascade,
    deck_id text not null,
    name text not null,
    legend_card_no text not null,
    champion_card_no text not null,
    battlefields text[] not null,
    rune_deck text[] not null,
    main_deck text[] not null,
    sideboard text[] not null,
    additional_legend_card_nos text[],
    updated_at timestamptz not null,
    primary key (account_handle, deck_id)
);
create index if not exists account_decks_updated_idx on account_decks(account_handle, updated_at desc, deck_id);
