-- Store the reasons for ranked game losses and for rooms closed without a result.
alter table match_results add column if not exists finish_reason text;
alter table development_removed_rooms add column if not exists reason text;
