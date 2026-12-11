-- Stores symmetric friendships, requests, direct messages and read markers.
create table if not exists friends (
    player_id text not null,
    friend_player_id text not null,
    created_at timestamptz not null default now(),
    primary key (player_id, friend_player_id),
    check (player_id < friend_player_id)
);
create table if not exists friend_requests (
    from_player_id text not null,
    to_player_id text not null,
    created_at timestamptz not null default now(),
    primary key (from_player_id, to_player_id),
    check (from_player_id <> to_player_id)
);
create index if not exists idx_friend_requests_to on friend_requests(to_player_id, created_at);
create table if not exists direct_messages (
    message_id bigserial primary key,
    from_player_id text not null,
    to_player_id text not null,
    client_message_id text not null,
    text text not null,
    sent_at timestamptz not null,
    read_at timestamptz null,
    unique (from_player_id, to_player_id, client_message_id)
);
create index if not exists idx_direct_messages_pair on direct_messages(from_player_id, to_player_id, message_id desc);
create index if not exists idx_direct_messages_unread on direct_messages(to_player_id, from_player_id, read_at);
