-- Distinguishes registered accounts from legacy practice identities.
-- Existing rows had no account type. A successful SignIn classifies those rows.
alter table player_identity add column if not exists is_registered boolean;
alter table player_identity alter column is_registered set default false;
