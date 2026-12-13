-- v2: nhóm app mặc định và cài đặt mặc định.
INSERT INTO app_groups (name, icon, sort_order) VALUES ('Phim', 'movie', 1), ('Nhạc', 'music', 2), ('Trẻ em', 'kids', 3);
INSERT OR IGNORE INTO settings (key, value) VALUES
  ('events_retention_days', '90'),
  ('boost_schedule', '03:00'),
  ('boost_cold_reboot', 'false'),
  ('lan_scan_enabled', 'false'),
  ('start_with_windows', 'false');
CREATE INDEX IF NOT EXISTS ix_devices_last_seen ON devices(last_seen);
