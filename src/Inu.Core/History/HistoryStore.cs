using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inu.Core.Http;
using Inu.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Inu.Core.History;

/// <summary>
/// The history both front ends share (PLAN §4.4): one SQLite database in WAL mode, with large
/// bodies stored as files beside it (decisions 48 to 51). Requests are kept exactly as sent,
/// sensitive header values included (decision 51). Any number of processes may use one directory at once: every write is one short
/// <c>BEGIN IMMEDIATE</c> transaction that waits out the others, and a read never blocks a writer.
/// </summary>
/// <remarks>
/// Every expected failure (an unwritable directory, a full disk, a database locked past the
/// timeout, a damaged file) comes back as a value whose message says what failed. The store
/// holds no open connection between calls.
/// </remarks>
public sealed class HistoryStore
{
    private const int IdAttempts = 3;
    private const string TempSuffix = ".tmp";

    private readonly HistoryStoreOptions _options;

    public HistoryStore(HistoryStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <summary>The directory holding the database and its body files.</summary>
    public string Directory => _options.Directory;

    public string DatabasePath => Path.Join(_options.Directory, HistoryLocation.DatabaseFileName);

    private string BodiesDirectory => Path.Join(_options.Directory, HistoryLocation.BodiesDirectoryName);

    /// <summary>Saves one send and applies the retention caps. Never throws for an expected failure.</summary>
    public async Task<HistorySaveResult> SaveAsync(HistoryRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        var tempFiles = new List<string>();
        try
        {
            // Inside the try: hashing a body in a temporary file reads the disk (decision 69).
            var bodies = PrepareBodies(record);
            _options.FileSystem.CreateDirectory(_options.Directory);

            // Body files are written to a temporary name before the database is locked, and only
            // renamed into place inside the transaction, so a large body never holds the lock and
            // no reader ever sees half a file.
            var pendingFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var body in bodies.All.Where(IsFileBody).DistinctBy(b => b.Hash))
            {
                var final = BodyPath(body.Hash);
                if (_options.FileSystem.FileExists(final))
                {
                    continue;
                }

                _options.FileSystem.CreateDirectory(BodiesDirectory);
                var temp = $"{final}.{RandomHex(4)}{TempSuffix}";
                tempFiles.Add(temp);
                await WriteBodyFileAsync(temp, body, cancellationToken).ConfigureAwait(false);
                pendingFiles[body.Hash] = temp;
            }

            await using var connection = await OpenAsync(create: true, cancellationToken).ConfigureAwait(false);
            for (var attempt = 1; ; attempt++)
            {
                var id = _options.NewId?.Invoke() ?? RandomHex(4);
                if (await TryInsertAsync(connection, id, record, bodies, pendingFiles, cancellationToken).ConfigureAwait(false))
                {
                    return new HistorySaveResult(id, null);
                }

                // Another entry already has this id: draw again.
                if (attempt == IdAttempts)
                {
                    return HistorySaveResult.Failed($"couldn't save to history in '{_options.Directory}': no unused entry id after {IdAttempts} tries.");
                }
            }
        }
        catch (Exception e) when (IsStoreFailure(e))
        {
            return HistorySaveResult.Failed($"couldn't save to history in '{_options.Directory}': {Describe(e)}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return HistorySaveResult.Failed($"saving to history in '{_options.Directory}' was cancelled.");
        }
        finally
        {
            // A body already renamed into place is no longer at its temporary name, so this only
            // removes files the failed save never used.
            foreach (var temp in tempFiles)
            {
                TryDelete(temp);
            }
        }
    }

    /// <summary>A watcher that says when this store has changed, for a front end that keeps a list on screen (decision 11).</summary>
    public HistoryWatcher Watch() => new(this);

    /// <summary>Entries matching <paramref name="filter"/>, oldest first. A store that doesn't exist yet is empty.</summary>
    public async Task<HistoryListResult> ListAsync(HistoryFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        try
        {
            await using var connection = await OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            if (connection is null)
            {
                return new HistoryListResult([], null);
            }

            await using var command = connection.CreateCommand();
            var sql = new StringBuilder(
                "SELECT id, started_at_ms, source, method, url, host, outcome, status_code, total_ms, response_body_bytes");
            if (filter.WithRequestBody)
            {
                // The record's own body object, as HistoryDetail wrote it: null for no body.
                sql.Append(", json_extract(detail, '$.request.body.hash'), json_extract(detail, '$.request.body.originalSizeBytes'), json_extract(detail, '$.request.body.truncated')");
            }

            sql.Append(" FROM entries WHERE 1 = 1");
            if (filter.Id is { } id)
            {
                sql.Append(" AND id = $id");
                command.Parameters.AddWithValue("$id", id);
            }

            if (filter.Host is { } host)
            {
                sql.Append(" AND host = $host");
                command.Parameters.AddWithValue("$host", NormaliseHost(host));
            }

            if (filter.Status is { } status)
            {
                sql.Append(" AND status_code BETWEEN $min AND $max");
                command.Parameters.AddWithValue("$min", status.Min);
                command.Parameters.AddWithValue("$max", status.Max);
            }

            if (filter.Since is { } since)
            {
                sql.Append(" AND started_at_ms >= $since");
                command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
            }

            if (filter.Until is { } until)
            {
                sql.Append(" AND started_at_ms < $until");
                command.Parameters.AddWithValue("$until", until.ToUnixTimeMilliseconds());
            }

            sql.Append(" ORDER BY started_at_ms DESC, seq DESC");
            if (filter.Limit is { } limit)
            {
                sql.Append(" LIMIT $limit");
                command.Parameters.AddWithValue("$limit", Math.Max(0, limit));
            }

            command.CommandText = sql.ToString();
            var entries = new List<HistorySummary>();
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var requestBody = filter.WithRequestBody && !await reader.IsDBNullAsync(10, cancellationToken).ConfigureAwait(false)
                        ? new HistoryBodyReference(reader.GetString(10), reader.GetInt64(11), reader.GetInt64(12) != 0)
                        : null;
                    entries.Add(new HistorySummary(
                        Id: reader.GetString(0),
                        StartedAt: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                        Source: HistoryNames.Source(reader.GetString(2)),
                        Method: reader.GetString(3),
                        Url: reader.GetString(4),
                        Host: reader.GetString(5),
                        Outcome: HistoryNames.Outcome(reader.GetString(6)),
                        StatusCode: await reader.IsDBNullAsync(7, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt32(7),
                        Total: TimeSpan.FromMilliseconds(reader.GetDouble(8)),
                        ResponseBodySizeBytes: await reader.IsDBNullAsync(9, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt64(9))
                    {
                        RequestBody = requestBody,
                    });
                }
            }

            entries.Reverse();
            return new HistoryListResult(entries, null);
        }
        catch (Exception e) when (IsStoreFailure(e) || e is FormatException)
        {
            return new HistoryListResult([], $"couldn't read history in '{_options.Directory}': {Describe(e)}");
        }
    }

    /// <summary>
    /// The bodies kept under <paramref name="hashes"/> that are no larger than
    /// <paramref name="maxSizeBytes"/>, whole, and whose start passes <paramref name="worthReading"/>
    /// (its first <paramref name="startBytes"/>): for telling one kind of body from another across a
    /// list without opening each entry (M31). Bodies in the database are tested on their start
    /// before they are read; one in a file is read whole and then tested. A hash that is gone, too
    /// large, or turned away is simply not in the result.
    /// </summary>
    public async Task<HistoryBodiesResult> ReadBodiesAsync(
        IReadOnlyCollection<string> hashes, long maxSizeBytes, int startBytes, BodyStartTest worthReading, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        ArgumentNullException.ThrowIfNull(worthReading);
        var bodies = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        if (hashes.Count == 0)
        {
            return new HistoryBodiesResult(bodies, null);
        }

        try
        {
            await using var connection = await OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            if (connection is null)
            {
                return new HistoryBodiesResult(bodies, null);
            }

            // One JSON array parameter, rather than a parameter per hash, which SQLite caps.
            // Only hashes the store has reach a file name: those it lists back below.
            var list = JsonArray(hashes);
            var inDatabase = new List<string>();
            var inFiles = new List<string>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT hash, in_file, substr(data, 1, $start) FROM blobs WHERE hash IN (SELECT value FROM json_each($hashes)) AND size_bytes <= $max";
                command.Parameters.AddWithValue("$hashes", list);
                command.Parameters.AddWithValue("$max", maxSizeBytes);
                command.Parameters.AddWithValue("$start", Math.Max(1, startBytes));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var hash = reader.GetString(0);
                    if (reader.GetInt64(1) != 0)
                    {
                        inFiles.Add(hash);
                    }
                    else if (await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) || worthReading(((byte[])reader.GetValue(2)).AsSpan()))
                    {
                        inDatabase.Add(hash);
                    }
                }
            }

            if (inDatabase.Count > 0)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT hash, data FROM blobs WHERE hash IN (SELECT value FROM json_each($hashes))";
                command.Parameters.AddWithValue("$hashes", JsonArray(inDatabase));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    bodies[reader.GetString(0)] = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? ReadOnlyMemory<byte>.Empty : (byte[])reader.GetValue(1);
                }
            }

            foreach (var hash in inFiles)
            {
                if (await TryReadBodyFileAsync(hash, cancellationToken).ConfigureAwait(false) is { } bytes
                    && bytes.Length <= maxSizeBytes
                    && worthReading(bytes.Span[..Math.Min(bytes.Length, startBytes)]))
                {
                    bodies[hash] = bytes;
                }
            }

            return new HistoryBodiesResult(bodies, null);
        }
        catch (Exception e) when (IsStoreFailure(e))
        {
            return new HistoryBodiesResult(new Dictionary<string, ReadOnlyMemory<byte>>(), $"couldn't read history in '{_options.Directory}': {Describe(e)}");
        }
    }

    private static string JsonArray(IEnumerable<string> values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var value in values)
            {
                json.WriteStringValue(value);
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>One entry, with its bodies.</summary>
    public async Task<HistoryGetResult> GetAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        try
        {
            await using var connection = await OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            if (connection is null)
            {
                return new HistoryGetResult(null, null);
            }

            long seq;
            DateTimeOffset startedAt;
            HistorySource source;
            SendOutcome outcome;
            string? error;
            string detailText;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT seq, started_at_ms, source, outcome, error, detail FROM entries WHERE id = $id";
                command.Parameters.AddWithValue("$id", id);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return new HistoryGetResult(null, null);
                }

                seq = reader.GetInt64(0);
                startedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1));
                source = HistoryNames.Source(reader.GetString(2));
                outcome = HistoryNames.Outcome(reader.GetString(3));
                error = await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(4);
                detailText = reader.GetString(5);
            }

            var blobs = new Dictionary<string, MessageBody?>(StringComparer.Ordinal);
            var opened = new List<MessageBody>();
            try
            {
                await using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT b.hash, b.in_file, b.data, b.size_bytes FROM entry_blobs e JOIN blobs b ON b.hash = e.hash WHERE e.entry_seq = $seq";
                    command.Parameters.AddWithValue("$seq", seq);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var hash = reader.GetString(0);
                        if (reader.GetInt64(1) == 0)
                        {
                            blobs[hash] = await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? MessageBody.Empty : MessageBody.FromBytes((byte[])reader.GetValue(2));
                        }
                        else if (reader.GetInt64(3) <= _options.MemoryBodyLimitBytes)
                        {
                            blobs[hash] = await TryReadBodyFileAsync(hash, cancellationToken).ConfigureAwait(false) is { } bytes ? MessageBody.FromBytes(bytes) : null;
                        }
                        else if (TryOpenBodyFile(hash) is { } file)
                        {
                            blobs[hash] = file;
                            opened.Add(file);
                        }
                        else
                        {
                            blobs[hash] = null;
                        }
                    }
                }

                using var detail = JsonDocument.Parse(detailText);
                var (options, request, exchanges) = HistoryDetail.Read(detail.RootElement, hash => blobs.GetValueOrDefault(hash));

                return new HistoryGetResult(
                    new HistoryEntry
                    {
                        Id = id,
                        StartedAt = startedAt,
                        Source = source,
                        Outcome = outcome,
                        ErrorMessage = error,
                        Request = request,
                        Options = options,
                        Exchanges = exchanges,
                        OpenBodies = opened,
                    },
                    null);
            }
            catch
            {
                foreach (var body in opened)
                {
                    body.Dispose();
                }

                throw;
            }
        }
        catch (Exception e) when (IsStoreFailure(e))
        {
            return new HistoryGetResult(null, $"couldn't read history in '{_options.Directory}': {Describe(e)}");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new HistoryGetResult(null, $"history entry {id} in '{_options.Directory}' is damaged and can't be read.");
        }
    }

    /// <summary>
    /// Whether saving <paramref name="record"/> would cut a body to its first
    /// <see cref="HistoryStoreOptions.TruncateBodiesOverBytes"/> unless
    /// <see cref="HistoryStoreOptions.KeepFullBodies"/> is set: the only sends the keep-full-bodies
    /// setting changes, so the CLI reads <c>settings.json</c> for these and no others (decision 97).
    /// It walks the bodies <see cref="PrepareBodies"/> stores.
    /// </summary>
    public bool HasBodyOverCut(HistoryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        long limit = _options.TruncateBodiesOverBytes;
        if (record.Request.Body.Length > limit)
        {
            return true;
        }

        foreach (var exchange in record.Result.Exchanges)
        {
            if (exchange.Request.Body.Length > limit
                || exchange.Response?.Body.Length > limit
                || exchange.Tunnel?.Response?.Body.Length > limit)
            {
                return true;
            }
        }

        return false;
    }

    private PreparedBodies PrepareBodies(HistoryRecord record)
    {
        var bodies = new PreparedBodies();
        void AddRequest(ReadOnlyMemory<byte> body)
        {
            if (!body.IsEmpty && !bodies.Requests.ContainsKey(body))
            {
                bodies.Requests[body] = Prepare(MessageBody.FromBytes(body));
            }
        }

        void AddResponse(MessageBody body)
        {
            if (!body.IsEmpty && !bodies.Responses.ContainsKey(body))
            {
                bodies.Responses[body] = Prepare(body);
            }
        }

        AddRequest(record.Request.Body);
        foreach (var exchange in record.Result.Exchanges)
        {
            AddRequest(exchange.Request.Body);
            if (exchange.Response is { } response)
            {
                AddResponse(response.Body);
            }

            if (exchange.Tunnel?.Response is { } answer)
            {
                AddResponse(answer.Body);
            }
        }

        return bodies;
    }

    private PreparedBody Prepare(MessageBody body)
    {
        var truncated = !_options.KeepFullBodies && body.Length > _options.TruncateBodiesOverBytes;
        var stored = truncated ? _options.TruncateBodiesOverBytes : body.Length;
        return new PreparedBody(Hash(body, stored), body, stored, body.Length, truncated);
    }

    /// <summary>The SHA-256 of the first <paramref name="count"/> bytes, read a part at a time from a body in a file.</summary>
    private static string Hash(MessageBody body, long count)
    {
        if (body.TryGetMemory(out var bytes))
        {
            return Convert.ToHexStringLower(SHA256.HashData(bytes.Span[..(int)count]));
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            for (long offset = 0; offset < count;)
            {
                var read = body.Read(offset, buffer.AsSpan(0, (int)Math.Min(buffer.Length, count - offset)));
                if (read == 0)
                {
                    throw new IOException("The response body's temporary file ended early.");
                }

                hash.AppendData(buffer, 0, read);
                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Copies the stored part of a body to a new file, a part at a time, so a 200 MB body never sits in memory.</summary>
    private async Task WriteBodyFileAsync(string path, PreparedBody body, CancellationToken cancellationToken)
    {
        var file = _options.FileSystem.CreateFile(path);
        await using (file.ConfigureAwait(false))
        {
            await body.Source.CopyToAsync(file, cancellationToken, body.StoredSizeBytes).ConfigureAwait(false);
        }
    }

    private bool IsFileBody(PreparedBody body) => body.StoredSizeBytes > _options.InlineBodyLimitBytes;

    private string BodyPath(string hash) => Path.Join(BodiesDirectory, hash);

    /// <summary>
    /// One transaction: the bodies, the entry, then retention. False when the id is already taken.
    /// </summary>
    private async Task<bool> TryInsertAsync(
        SqliteConnection connection,
        string id,
        HistoryRecord record,
        PreparedBodies bodies,
        Dictionary<string, string> pendingFiles,
        CancellationToken cancellationToken)
    {
        var detail = HistoryDetail.Write(record, bodies);
        var detailText = Encoding.UTF8.GetString(detail);

        var final = record.Result.Response;
        var url = record.Request.Url;
        var host = RequestUrl.TryParse(url, out var parsed, out _) ? parsed.Host.ToLowerInvariant() : "";
        var totalMs = record.Result.Exchanges.Sum(e => e.Timings.Total.TotalMilliseconds);

        // BEGIN IMMEDIATE: take the write lock now, waiting out other writers, rather than
        // upgrading a read lock later, which in WAL mode can fail at once with SQLITE_BUSY.
        await using var transaction = connection.BeginTransaction(deferred: false);

        await using (var taken = Command(connection, transaction, "SELECT 1 FROM entries WHERE id = $id"))
        {
            taken.Parameters.AddWithValue("$id", id);
            if (await taken.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                return false;
            }
        }

        long seq;
        await using (var insert = Command(
            connection,
            transaction,
            """
            INSERT INTO entries (id, started_at_ms, source, method, url, host, outcome, status_code, total_ms,
                                 response_body_bytes, record_bytes, error, detail)
            VALUES ($id, $started, $source, $method, $url, $host, $outcome, $status, $total,
                    $responseBytes, $recordBytes, $error, $detail)
            RETURNING seq
            """))
        {
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$started", record.StartedAt.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$source", HistoryNames.Of(record.Source));
            insert.Parameters.AddWithValue("$method", record.Request.Method);
            insert.Parameters.AddWithValue("$url", url);
            insert.Parameters.AddWithValue("$host", host);
            insert.Parameters.AddWithValue("$outcome", HistoryNames.Of(record.Result.Outcome));
            insert.Parameters.AddWithValue("$status", final is null ? DBNull.Value : final.StatusCode);
            insert.Parameters.AddWithValue("$total", totalMs);
            insert.Parameters.AddWithValue("$responseBytes", final is null ? DBNull.Value : final.DecodedSizeBytes);
            insert.Parameters.AddWithValue("$recordBytes", detail.Length + Encoding.UTF8.GetByteCount(url) + 128);
            insert.Parameters.AddWithValue("$error", (object?)record.Result.ErrorMessage ?? DBNull.Value);
            insert.Parameters.AddWithValue("$detail", detailText);
            seq = (long)(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        foreach (var body in bodies.All.DistinctBy(b => b.Hash))
        {
            var inFile = IsFileBody(body);
            await using (var blob = Command(
                connection,
                transaction,
                "INSERT OR IGNORE INTO blobs (hash, size_bytes, in_file, data) VALUES ($hash, $size, $inFile, $data)"))
            {
                blob.Parameters.AddWithValue("$hash", body.Hash);
                blob.Parameters.AddWithValue("$size", body.StoredSizeBytes);
                blob.Parameters.AddWithValue("$inFile", inFile ? 1 : 0);
                blob.Parameters.AddWithValue("$data", inFile ? DBNull.Value : body.Source.ReadPrefix((int)body.StoredSizeBytes).ToArray());
                await blob.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var link = Command(connection, transaction, "INSERT INTO entry_blobs (entry_seq, hash) VALUES ($seq, $hash)"))
            {
                link.Parameters.AddWithValue("$seq", seq);
                link.Parameters.AddWithValue("$hash", body.Hash);
                await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Placed while holding the write lock, so pruning in another process can't delete the
            // file between this check and the commit.
            if (inFile && !_options.FileSystem.FileExists(BodyPath(body.Hash)))
            {
                if (pendingFiles.TryGetValue(body.Hash, out var temp))
                {
                    _options.FileSystem.Move(temp, BodyPath(body.Hash));
                }
                else
                {
                    // It existed when this save began, and another process pruned it since. Rare
                    // enough to write it here, under the lock, rather than start over.
                    _options.FileSystem.CreateDirectory(BodiesDirectory);
                    var late = $"{BodyPath(body.Hash)}.{RandomHex(4)}{TempSuffix}";
                    await WriteBodyFileAsync(late, body, cancellationToken).ConfigureAwait(false);
                    _options.FileSystem.Move(late, BodyPath(body.Hash));
                }
            }
        }

        await PruneAsync(connection, transaction, seq, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Deletes the oldest entries until the store is within both caps (PLAN §4.4), never the entry
    /// just saved, then any body no remaining entry uses. Runs inside the save's transaction.
    /// </summary>
    private async Task PruneAsync(SqliteConnection connection, SqliteTransaction transaction, long newSeq, CancellationToken cancellationToken)
    {
        while (true)
        {
            long count, bytes;
            await using (var totals = Command(connection, transaction, "SELECT entry_count, stored_bytes FROM totals WHERE id = 1"))
            await using (var reader = await totals.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                count = reader.GetInt64(0);
                bytes = reader.GetInt64(1);
            }

            var excessEntries = Math.Max(0, count - _options.MaxEntries);
            var excessBytes = Math.Max(0, bytes - _options.MaxTotalBytes);
            if (excessEntries == 0 && excessBytes == 0)
            {
                return;
            }

            // Oldest first, each with what deleting it would roughly free (a body another entry
            // shares is counted here but freed only with its last user, hence the outer loop).
            var victims = new List<long>();
            await using (var oldest = Command(
                connection,
                transaction,
                """
                SELECT e.seq,
                       e.record_bytes + COALESCE((SELECT SUM(b.size_bytes) FROM entry_blobs l JOIN blobs b ON b.hash = l.hash WHERE l.entry_seq = e.seq), 0)
                FROM entries e WHERE e.seq <> $new ORDER BY e.started_at_ms, e.seq LIMIT 256
                """))
            {
                oldest.Parameters.AddWithValue("$new", newSeq);
                await using var reader = await oldest.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                long freed = 0;
                while ((victims.Count < excessEntries || freed < excessBytes) && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    victims.Add(reader.GetInt64(0));
                    freed += reader.GetInt64(1);
                }
            }

            if (victims.Count == 0)
            {
                // Only the new entry is left; it stays even if it alone is over the size cap.
                return;
            }

            foreach (var victim in victims)
            {
                await using var delete = Command(connection, transaction, "DELETE FROM entries WHERE seq = $seq");
                delete.Parameters.AddWithValue("$seq", victim);
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var unused = new List<(string Hash, bool InFile)>();
            await using (var orphans = Command(
                connection,
                transaction,
                "SELECT hash, in_file FROM blobs WHERE NOT EXISTS (SELECT 1 FROM entry_blobs l WHERE l.hash = blobs.hash)"))
            await using (var reader = await orphans.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    unused.Add((reader.GetString(0), reader.GetInt64(1) != 0));
                }
            }

            foreach (var (hash, inFile) in unused)
            {
                await using var delete = Command(connection, transaction, "DELETE FROM blobs WHERE hash = $hash");
                delete.Parameters.AddWithValue("$hash", hash);
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (inFile)
                {
                    // Deleted before the commit, while the lock keeps any other writer from adopting
                    // this file. If the commit then fails, a reader reports the body as missing.
                    TryDelete(BodyPath(hash));
                }
            }
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private async Task<SqliteConnection> OpenAsync(bool create, CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            // One connection per call, closed with it: the CLI runs once, and pooled connections
            // would keep files open after a test (or the GUI) is done with a directory.
            Pooling = false,
            // Microsoft.Data.Sqlite retries a busy database for this many seconds on top of
            // SQLite's own busy_timeout below; keep it to the same budget.
            DefaultTimeout = Math.Max(1, (_options.BusyTimeoutMs + 999) / 1000),
        };

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(
                connection,
                $"PRAGMA busy_timeout = {_options.BusyTimeoutMs.ToString(CultureInfo.InvariantCulture)}; PRAGMA foreign_keys = ON; PRAGMA synchronous = NORMAL;",
                cancellationToken).ConfigureAwait(false);

            var version = await UserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
            if (version > HistorySchema.Version)
            {
                throw new NewerStoreException();
            }

            if (version < HistorySchema.Version && create)
            {
                // WAL lets the GUI read while a CLI writes. The setting is stored in the file, so
                // only the process that creates the store needs to make it.
                await ExecuteAsync(connection, "PRAGMA journal_mode = WAL;", cancellationToken).ConfigureAwait(false);
                await using var transaction = connection.BeginTransaction(deferred: false);
                // Another process may have created it while this one waited for the lock.
                if (await UserVersionAsync(connection, cancellationToken, transaction).ConfigureAwait(false) == 0)
                {
                    await using var schema = Command(connection, transaction, HistorySchema.Create);
                    await schema.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// A connection for writing, creating the directory and the database as a save would. For the
    /// settings that live in the same database (decision 100).
    /// </summary>
    internal Task<SqliteConnection> OpenForWriteAsync(CancellationToken cancellationToken)
    {
        _options.FileSystem.CreateDirectory(_options.Directory);
        return OpenAsync(create: true, cancellationToken);
    }

    /// <summary>A connection for reading, or <c>null</c> when there is no history yet.</summary>
    internal async Task<SqliteConnection?> OpenForReadAsync(CancellationToken cancellationToken)
    {
        if (!_options.FileSystem.FileExists(DatabasePath))
        {
            return null;
        }

        var connection = await OpenAsync(create: false, cancellationToken).ConfigureAwait(false);
        if (await UserVersionAsync(connection, cancellationToken).ConfigureAwait(false) < HistorySchema.Version)
        {
            // Created by a process that hasn't finished making the tables: nothing saved yet.
            await connection.DisposeAsync().ConfigureAwait(false);
            return null;
        }

        return connection;
    }

    private static async Task<long> UserVersionAsync(SqliteConnection connection, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReadOnlyMemory<byte>?> TryReadBodyFileAsync(string hash, CancellationToken cancellationToken)
    {
        try
        {
            return await _options.FileSystem.ReadAllBytesAsync(BodyPath(hash), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return null;
        }
    }

    /// <summary>A body file opened to be read as it is needed, or <c>null</c> when it is gone or unreadable.</summary>
    private MessageBody? TryOpenBodyFile(string hash)
    {
        try
        {
            return MessageBody.FromFile(_options.FileSystem.OpenRead(BodyPath(hash)));
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return null;
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            _options.FileSystem.DeleteFile(path);
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            // Left behind; it is either a temporary file or a body nothing refers to any more.
        }
    }

    private static string NormaliseHost(string host)
    {
        var trimmed = host.Trim().TrimStart('[').TrimEnd(']');
        try
        {
            return new IdnMapping().GetAscii(trimmed).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            // Not a valid IDN host (an IPv6 literal, say): compare it as typed.
            return trimmed.ToLowerInvariant();
        }
    }

    private static string RandomHex(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));

    internal static bool IsStoreFailure(Exception e) =>
        e is SqliteException or NewerStoreException || FileFailure.IsExpected(e) || IsSqliteMissing(e);

    /// <summary>
    /// The native SQLite library (e_sqlite3) that ships beside each binary couldn't be loaded: a
    /// broken install, not a bug. Microsoft.Data.Sqlite loads it in a type initializer, so it
    /// arrives wrapped, and every later use rethrows the same wrapper.
    /// </summary>
    private static bool IsSqliteMissing(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is DllNotFoundException)
            {
                return true;
            }

            if (e is not (TypeInitializationException or System.Reflection.TargetInvocationException))
            {
                return false;
            }
        }

        return false;
    }

    internal string Describe(Exception e) => e switch
    {
        NewerStoreException => "it was written by a newer version of INU. Update inu, or move the directory aside to start a new history.",
        SqliteException { SqliteErrorCode: 5 or 6 } =>
            $"the database stayed locked by another process for over {(_options.BusyTimeoutMs / 1000.0).ToString("0.#", CultureInfo.InvariantCulture)} s.",
        SqliteException { SqliteErrorCode: 13 } => "the disk is full.",
        SqliteException { SqliteErrorCode: 3 or 8 or 14 or 23 } => $"'{DatabasePath}' can't be opened for writing. Check the directory exists and you can write to it.",
        SqliteException { SqliteErrorCode: 11 or 26 } => $"'{DatabasePath}' isn't a readable history database. It may be damaged; move it aside to start a new history.",
        SqliteException sqlite => sqlite.Message,
        _ when IsSqliteMissing(e) => "the SQLite library that ships beside INU (e_sqlite3) couldn't be loaded. The installation looks incomplete; reinstalling INU should fix it.",
        _ => e.Message,
    };

    /// <summary>The database's <c>user_version</c> is from a newer schema than this INU knows.</summary>
    private sealed class NewerStoreException : Exception
    {
    }
}
