-- Room locks are deliberately outside the serialized match state. Safe on repeated startup.
alter table matches add column if not exists room_password_hash text;
