-- Index ranked results by finish time for the public season statistics.
create index if not exists idx_match_results_ranked_finished
    on match_results (finished_at desc, match_id collate "C")
    where mode = 'ranked';
