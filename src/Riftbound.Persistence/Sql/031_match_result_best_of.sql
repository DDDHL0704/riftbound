-- Older results can lack format information. Never infer it from the numeric score.
alter table match_results add column if not exists best_of integer;
