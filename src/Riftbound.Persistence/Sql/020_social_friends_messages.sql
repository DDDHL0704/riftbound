-- Stores friendships, requests, direct messages, read markers and send receipts.
create table if not exists friends (
    player_id text not null,
    handle text not null,
    created_at timestamptz not null default now(),
    primary key (player_id, handle),
    check (player_id collate "C" < handle collate "C")
);
create index if not exists idx_friends_handle on friends(handle);
create table if not exists friend_requests (
    player_id text not null,
    handle text not null,
    created_at timestamptz not null default now(),
    primary key (player_id, handle),
    check (player_id <> handle)
);
create index if not exists idx_friend_requests_handle on friend_requests(handle, created_at);
create table if not exists direct_messages (
    message_id bigserial primary key,
    player_id text not null,
    handle text not null,
    text text not null,
    sent_at timestamptz not null,
    read_at timestamptz null
);
create index if not exists idx_direct_messages_pair on direct_messages(player_id, handle, message_id desc);
create index if not exists idx_direct_messages_unread on direct_messages(handle, player_id) where read_at is null;
create table if not exists direct_message_receipts (
    player_id text not null,
    handle text not null,
    client_message_id text not null,
    message_id bigint not null,
    primary key (player_id, handle, client_message_id)
);
