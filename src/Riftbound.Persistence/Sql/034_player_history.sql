-- PostgreSQL, rerunnable. Index the finish time on the player's own rows so
-- keyset pagination does not walk every other player's matches.
alter table match_result_players add column if not exists finished_at timestamptz;
alter table match_result_players add column if not exists history_mode text;

-- Backfill only old result rows. Draft was stored as sealed in match_results.
update match_result_players p
set finished_at = r.finished_at,
    history_mode = case when r.mode = 'sealed' and exists (
        select 1 from matches m
        join state_snapshots s on s.match_id = m.match_id and s.state_tick = m.current_tick
            and s.last_event_sequence = m.last_event_sequence
        where m.match_id = r.match_id and s.payload #>> '{sessionOptions,twoPlayerDraftVersion}' is not null
    ) then 'draft' else r.mode end
from match_results r
where p.match_id = r.match_id and p.finished_at is null;

create index if not exists idx_player_history_page
    on match_result_players (player_id, finished_at desc, match_id collate "C" desc)
    include (history_mode, won);
create index if not exists idx_player_history_opening
    on game_events (match_id) where event_type = 'MATCH_STARTED';
