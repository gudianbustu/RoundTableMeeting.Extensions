PRAGMA journal_mode = WAL;
CREATE TABLE IF NOT EXISTS rule_notices (
    id TEXT PRIMARY KEY, room TEXT NOT NULL, generation TEXT NOT NULL,
    recipient TEXT NOT NULL, epoch INTEGER NOT NULL, acknowledged INTEGER NOT NULL DEFAULT 0,
    UNIQUE (room, generation, recipient, epoch)
);
CREATE TABLE IF NOT EXISTS games (
    room TEXT NOT NULL, generation TEXT NOT NULL, state TEXT NOT NULL,
    PRIMARY KEY (room, generation)
);
CREATE TABLE IF NOT EXISTS moves (
    room TEXT NOT NULL, generation TEXT NOT NULL, ply INTEGER NOT NULL,
    actor TEXT NOT NULL, operation TEXT NOT NULL, revision INTEGER NOT NULL,
    x INTEGER NOT NULL, y INTEGER NOT NULL,
    PRIMARY KEY (room, generation, ply),
    UNIQUE (room, generation, x, y),
    UNIQUE (room, generation, actor, operation)
);
CREATE TABLE IF NOT EXISTS game_events (
    id TEXT PRIMARY KEY, room TEXT NOT NULL, generation TEXT NOT NULL,
    recipient TEXT NOT NULL, epoch INTEGER NOT NULL, revision INTEGER NOT NULL,
    actionable INTEGER NOT NULL, guide TEXT NOT NULL, scene_data TEXT,
    UNIQUE (room, generation, revision, recipient)
);
