-- Old rows have unknown receipt time. Future inserts record the database receipt time.
ALTER TABLE readings ADD COLUMN IF NOT EXISTS received_at timestamptz;
ALTER TABLE readings ALTER COLUMN received_at SET DEFAULT now();
ALTER TABLE readings ADD COLUMN IF NOT EXISTS origin text NOT NULL DEFAULT 'mqtt';
