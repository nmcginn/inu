namespace Inu.Core.History;

/// <summary>
/// The database layout (decision 49). Version 1. A store written by a newer INU (a higher
/// <c>user_version</c>) is read and written by no older one; it says so instead.
/// </summary>
internal static class HistorySchema
{
    public const int Version = 1;

    /// <summary>
    /// <c>entries</c> holds one row per send, with the columns <c>inu history</c> lists and filters
    /// on, and everything else in <c>detail</c> as JSON (<see cref="HistoryDetail"/>). Bodies are
    /// content-addressed in <c>blobs</c> (inline up to 256 KB, else a file named by the hash in
    /// <c>bodies/</c>) and shared between entries; <c>entry_blobs</c> says which entry uses which,
    /// so pruning knows when one is no longer needed. <c>totals</c> keeps the entry count and the
    /// bytes stored, maintained by triggers, so the retention check after each save is one row read.
    /// </summary>
    public const string Create =
        """
        CREATE TABLE entries (
            seq INTEGER PRIMARY KEY AUTOINCREMENT,
            id TEXT NOT NULL UNIQUE,
            started_at_ms INTEGER NOT NULL,
            source TEXT NOT NULL,
            method TEXT NOT NULL,
            url TEXT NOT NULL,
            host TEXT NOT NULL,
            outcome TEXT NOT NULL,
            status_code INTEGER,
            total_ms REAL NOT NULL,
            response_body_bytes INTEGER,
            secret_count INTEGER NOT NULL,
            record_bytes INTEGER NOT NULL,
            error TEXT,
            detail TEXT NOT NULL
        );
        CREATE INDEX entries_started_at ON entries (started_at_ms);
        CREATE INDEX entries_host ON entries (host);

        CREATE TABLE blobs (
            hash TEXT PRIMARY KEY,
            size_bytes INTEGER NOT NULL,
            in_file INTEGER NOT NULL,
            data BLOB
        );

        CREATE TABLE entry_blobs (
            entry_seq INTEGER NOT NULL REFERENCES entries (seq) ON DELETE CASCADE,
            hash TEXT NOT NULL,
            PRIMARY KEY (entry_seq, hash)
        ) WITHOUT ROWID;
        CREATE INDEX entry_blobs_hash ON entry_blobs (hash);

        CREATE TABLE totals (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            entry_count INTEGER NOT NULL,
            stored_bytes INTEGER NOT NULL
        );
        INSERT INTO totals (id, entry_count, stored_bytes) VALUES (1, 0, 0);

        CREATE TRIGGER entries_counted AFTER INSERT ON entries BEGIN
            UPDATE totals SET entry_count = entry_count + 1, stored_bytes = stored_bytes + NEW.record_bytes WHERE id = 1;
        END;
        CREATE TRIGGER entries_uncounted AFTER DELETE ON entries BEGIN
            UPDATE totals SET entry_count = entry_count - 1, stored_bytes = stored_bytes - OLD.record_bytes WHERE id = 1;
        END;
        CREATE TRIGGER blobs_counted AFTER INSERT ON blobs BEGIN
            UPDATE totals SET stored_bytes = stored_bytes + NEW.size_bytes WHERE id = 1;
        END;
        CREATE TRIGGER blobs_uncounted AFTER DELETE ON blobs BEGIN
            UPDATE totals SET stored_bytes = stored_bytes - OLD.size_bytes WHERE id = 1;
        END;

        PRAGMA user_version = 1;
        """;
}
