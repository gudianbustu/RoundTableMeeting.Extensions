PRAGMA journal_mode=WAL;
CREATE TABLE IF NOT EXISTS tables (
    room TEXT NOT NULL, generation TEXT NOT NULL, state TEXT NOT NULL,
    PRIMARY KEY(room,generation)
);
CREATE TABLE IF NOT EXISTS receipts (
    room TEXT NOT NULL, generation TEXT NOT NULL, actor TEXT NOT NULL, operation TEXT NOT NULL,
    request TEXT NOT NULL, result TEXT NOT NULL,
    PRIMARY KEY(room,generation,actor,operation)
);
CREATE TABLE IF NOT EXISTS events (
    id TEXT PRIMARY KEY, room TEXT NOT NULL, generation TEXT NOT NULL, recipient TEXT NOT NULL,
    epoch INTEGER NOT NULL, purpose INTEGER NOT NULL, guide TEXT NOT NULL, data TEXT NOT NULL,
    welcome INTEGER NOT NULL, acknowledged INTEGER NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX IF NOT EXISTS one_welcome ON events(room,generation,recipient,epoch) WHERE welcome=1;
