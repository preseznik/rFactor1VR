CREATE TABLE IF NOT EXISTS rooms (
    ip TEXT NOT NULL,
    port INTEGER NOT NULL,
    owner TEXT NOT NULL,
    advert TEXT NOT NULL,
    expires INTEGER NOT NULL,
    PRIMARY KEY (ip, port)
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS room_lookup ON rooms(json_extract(advert, '$.Id'));

CREATE TABLE IF NOT EXISTS directory_sessions (
    token_hash TEXT PRIMARY KEY,
    public_key TEXT NOT NULL,
    expires INTEGER NOT NULL,
    sequence INTEGER NOT NULL DEFAULT 0
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS session_expiry ON directory_sessions(expires);

CREATE TABLE IF NOT EXISTS revoked_keys (
    public_key TEXT PRIMARY KEY
) WITHOUT ROWID;

CREATE TABLE IF NOT EXISTS daily_stats (
    day TEXT NOT NULL,
    version TEXT NOT NULL,
    list_refreshes INTEGER NOT NULL,
    servers_hosted INTEGER NOT NULL,
    PRIMARY KEY (day, version)
) WITHOUT ROWID;
