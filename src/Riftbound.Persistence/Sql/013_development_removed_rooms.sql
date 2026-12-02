-- JoinRoom can create rooms with caller supplied IDs. Keep only the deleted code
-- so an old invite cannot create a fresh match at that address after a restart.
create table if not exists development_removed_rooms (
    room_id text primary key
);
