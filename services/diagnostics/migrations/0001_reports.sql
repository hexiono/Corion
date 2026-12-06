CREATE TABLE reports (
  receipt_hash TEXT PRIMARY KEY,
  created_at INTEGER NOT NULL,
  app_version TEXT NOT NULL,
  runtime_version TEXT NOT NULL,
  category TEXT NOT NULL CHECK(category IN ('startup','renderer','network','storage','unknown')),
  platform TEXT NOT NULL CHECK(platform = 'windows-x64'),
  consent_version TEXT NOT NULL CHECK(consent_version = '2026-11-08')
);
CREATE INDEX reports_created_at ON reports(created_at);
CREATE TABLE daily_budget (
  day INTEGER PRIMARY KEY,
  received INTEGER NOT NULL
);
