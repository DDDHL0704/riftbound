-- Account privacy for new and existing players. Safe to apply on every startup.
alter table player_identity
    add column if not exists allow_friend_spectators boolean not null default true,
    add column if not exists invite_policy text not null default 'all' check (invite_policy in ('all', 'friends')),
    add column if not exists show_in_online_list boolean not null default true;
