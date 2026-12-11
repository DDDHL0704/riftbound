-- Adds account bans and retains the original name used to derive an account key.
alter table player_identity add column if not exists banned boolean not null default false;
alter table player_identity add column if not exists ban_reason text;
alter table player_identity add column if not exists key_salt_handle text;
update player_identity set key_salt_handle=handle where key_salt_handle is null;

-- Replay keeps the original player IDs used to derive object IDs and shuffle seeds.
alter table match_players add column if not exists replay_player_id text;
alter table command_log add column if not exists replay_player_id text;
alter table snapshots add column if not exists replay_player_id text;
alter table action_prompts add column if not exists replay_player_id text;
create index if not exists idx_match_players_player on match_players(player_id, match_id);
