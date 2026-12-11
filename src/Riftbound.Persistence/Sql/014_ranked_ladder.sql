-- Add seasonal ladder standings, player avatars and public match metadata.
alter table match_results add column if not exists mode text;
alter table match_results alter column winner_player_id drop not null;
alter table match_result_players add column if not exists legend_card_no text;
alter table match_result_players add column if not exists rating_change jsonb;

create sequence if not exists ladder_reached_order;

create table if not exists ladder_standings (
    season_id text not null,
    player_id text not null,
    rating integer not null,
    games integer not null,
    wins integer not null,
    losses integer not null,
    reached_order bigint not null,
    primary key (season_id, player_id)
);

create index if not exists idx_ladder_rank on ladder_standings (season_id, rating desc, reached_order);
create index if not exists idx_ladder_player_season on ladder_standings (player_id, season_id desc);

create table if not exists player_avatars (
    player_id text primary key,
    card_no text not null
);
