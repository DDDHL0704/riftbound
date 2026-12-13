-- Index expiry filtering for public announcements while retaining the separate unexpired-page order.
create index if not exists idx_announcements_visible_expiry_created
    on announcements (expires_at, created_at desc, id desc)
    where not deleted and expires_at is not null;
