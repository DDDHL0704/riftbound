-- Lobby feedback has no room, event position or player prompt.
alter table issue_reports
    alter column room_id drop not null,
    alter column event_sequence drop not null,
    alter column prompt_json drop not null;
