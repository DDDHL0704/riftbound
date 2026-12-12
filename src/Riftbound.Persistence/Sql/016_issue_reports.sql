-- Stores authenticated in-match issue reports and the server-side prompt projection.
create table if not exists issue_reports (
 id bigserial primary key,
 room_id text not null,
 reporter text not null,
 event_sequence bigint not null,
 prompt_json jsonb not null,
 text text not null,
 client_version text not null,
 client_report_id text not null,
 created_at timestamptz not null default now(),
 resolved boolean not null default false,
 resolved_by text null,
 resolution text null,
 unique (reporter, client_report_id)
);
create index if not exists idx_issue_reports_created_id on issue_reports(created_at desc, id desc);
create index if not exists idx_issue_reports_reporter_created on issue_reports(reporter, created_at desc);
create index if not exists idx_issue_reports_open_created_id on issue_reports(created_at desc, id desc) where not resolved;
