-- Schema v1: trích nguyên văn từ tài liệu thiết kế FrameLink, mục 7.
CREATE TABLE devices (
  id            INTEGER PRIMARY KEY,
  kind          TEXT NOT NULL CHECK (kind IN ('samsung_tv','lan','bt_classic','ble')),
  display_name  TEXT NOT NULL,
  mac           TEXT,                 -- MAC Wi-Fi hoặc địa chỉ Bluetooth
  ip            TEXT,
  vendor        TEXT,
  icon          TEXT,
  tags          TEXT,                 -- JSON array: ["phong-khach"]
  trust         TEXT NOT NULL DEFAULT 'unknown' CHECK (trust IN ('trusted','unknown','blocked')),
  battery_pct   INTEGER,
  rssi          INTEGER,
  first_seen    TEXT NOT NULL,        -- ISO-8601 UTC
  last_seen     TEXT NOT NULL,
  is_online     INTEGER NOT NULL DEFAULT 0,
  notes         TEXT,
  UNIQUE (kind, mac)
);

CREATE TABLE tv_profiles (
  device_id        INTEGER PRIMARY KEY REFERENCES devices(id) ON DELETE CASCADE,
  model_name       TEXT,
  firmware         TEXT,
  wifi_mac         TEXT,
  token_ref        TEXT,              -- khoá tra trong Credential Locker, KHÔNG phải token
  cert_sha256      TEXT,              -- vân tay chứng chỉ TV (pin lần đầu)
  capabilities     TEXT,              -- JSON: {"art":true,"launch_ws":false,"touchpad":true}
  smartthings_id   TEXT,
  last_cold_reboot TEXT
);

CREATE TABLE tv_apps (
  device_id    INTEGER REFERENCES devices(id) ON DELETE CASCADE,
  app_id       TEXT NOT NULL,
  name         TEXT NOT NULL,
  alias        TEXT,
  icon_path    TEXT,
  is_favorite  INTEGER NOT NULL DEFAULT 0,
  is_hidden    INTEGER NOT NULL DEFAULT 0,
  keep_alive   INTEGER NOT NULL DEFAULT 0,   -- whitelist của TV Boost
  sort_order   INTEGER,
  last_launched TEXT,
  launch_count INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (device_id, app_id)
);

CREATE TABLE app_groups (id INTEGER PRIMARY KEY, name TEXT NOT NULL, icon TEXT, sort_order INTEGER);
CREATE TABLE app_group_items (
  group_id INTEGER REFERENCES app_groups(id) ON DELETE CASCADE,
  device_id INTEGER, app_id TEXT, sort_order INTEGER,
  PRIMARY KEY (group_id, device_id, app_id),
  FOREIGN KEY (device_id, app_id) REFERENCES tv_apps(device_id, app_id) ON DELETE CASCADE
);

CREATE TABLE art_items (
  id           INTEGER PRIMARY KEY,
  local_path   TEXT NOT NULL,
  sha256       TEXT NOT NULL UNIQUE,    -- tránh tải trùng
  width        INTEGER, height INTEGER,
  crop_rect    TEXT,                    -- JSON
  matte        TEXT,                    -- ví dụ "modern_polar"
  added_at     TEXT NOT NULL
);
CREATE TABLE art_on_tv (                -- ảnh nào đã nằm trên TV nào
  art_id INTEGER REFERENCES art_items(id) ON DELETE CASCADE,
  device_id INTEGER REFERENCES devices(id) ON DELETE CASCADE,
  content_id TEXT NOT NULL,             -- ID do TV cấp
  uploaded_at TEXT NOT NULL,
  PRIMARY KEY (art_id, device_id)
);
CREATE TABLE art_collections (id INTEGER PRIMARY KEY, name TEXT NOT NULL, schedule TEXT);  -- schedule: JSON khung giờ
CREATE TABLE art_collection_items (
  collection_id INTEGER REFERENCES art_collections(id) ON DELETE CASCADE,
  art_id INTEGER REFERENCES art_items(id) ON DELETE CASCADE,
  sort_order INTEGER, PRIMARY KEY (collection_id, art_id)
);

CREATE TABLE macros (id INTEGER PRIMARY KEY, name TEXT NOT NULL, steps TEXT NOT NULL, hotkey TEXT); -- steps: JSON [{key,delayMs}]
CREATE TABLE automations (
  id INTEGER PRIMARY KEY, name TEXT NOT NULL, enabled INTEGER NOT NULL DEFAULT 1,
  trigger TEXT NOT NULL,   -- JSON: {"type":"cron","expr":"0 3 * * *"}
  actions TEXT NOT NULL,   -- JSON: [{"type":"tv.boost","deviceId":1}]
  last_run TEXT
);
CREATE TABLE automation_runs (
  id INTEGER PRIMARY KEY, automation_id INTEGER REFERENCES automations(id) ON DELETE CASCADE,
  started_at TEXT NOT NULL, status TEXT NOT NULL, detail TEXT
);
CREATE TABLE device_events (
  id INTEGER PRIMARY KEY, device_id INTEGER REFERENCES devices(id) ON DELETE CASCADE,
  ts TEXT NOT NULL, type TEXT NOT NULL,   -- online, offline, command, error, new_device
  payload TEXT
);
CREATE INDEX ix_events_device_ts ON device_events(device_id, ts);
CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
