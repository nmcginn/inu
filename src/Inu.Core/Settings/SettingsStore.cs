using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Inu.Core.Storage;

namespace Inu.Core.Settings;

/// <summary>What the user has chosen in INU's settings. The defaults are what a fresh install does.</summary>
public sealed record AppSettings
{
    public static AppSettings Default { get; } = new();

    /// <summary>
    /// Keep history bodies over 8 MB whole instead of cutting them (PLAN §4.4): the GUI's half of
    /// decision 55. It changes only what history keeps, never what is sent or shown.
    /// </summary>
    public bool KeepFullHistoryBodies { get; init; }

    /// <summary>
    /// The collection folders open in the GUI, in the order they were opened, so they open again
    /// the next time INU starts (decision 84).
    /// </summary>
    public IReadOnlyList<string> OpenCollections { get; init; } = [];

    /// <summary>
    /// The GUI's proxy for every URL, as the user typed it, overriding the proxy variables as
    /// <c>-x</c> does for the CLI (decision 63); empty or blank means "use the environment". It
    /// may hold the proxy's credentials (<c>http://user:password@host:port</c>), like the
    /// variables it stands in for.
    /// </summary>
    public string Proxy { get; init; } = "";
}

/// <summary>The settings, and why the file couldn't be read when it couldn't (the defaults are used then).</summary>
public sealed record SettingsLoadResult(AppSettings Settings, string? Error);

/// <summary>
/// <c>settings.json</c> in INU's data directory, beside the history database (decision 58). One
/// small JSON object, read with <see cref="JsonDocument"/> and written with
/// <see cref="Utf8JsonWriter"/>, so there is no reflection and no generated context to keep in step.
/// </summary>
/// <remarks>
/// Saving keeps every property this version doesn't know, so an older INU never throws away a
/// newer one's settings, and writes to a temporary file that replaces the old one in one step.
/// Expected failures are values.
/// </remarks>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";

    private const string KeepFullHistoryBodiesName = "keepFullHistoryBodies";
    private const string OpenCollectionsName = "openCollections";
    private const string ProxyName = "proxy";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true };

    private readonly string _directory;
    private readonly IFileSystem _fileSystem;

    public SettingsStore(string directory, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(fileSystem);
        _directory = directory;
        _fileSystem = fileSystem;
    }

    public string FilePath => Path.Join(_directory, FileName);

    /// <summary>The saved settings, or the defaults when there is no file yet or it can't be read.</summary>
    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken)
    {
        if (!_fileSystem.FileExists(FilePath))
        {
            return new SettingsLoadResult(AppSettings.Default, null);
        }

        byte[] bytes;
        try
        {
            bytes = await _fileSystem.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(AppSettings.Default, $"couldn't read settings from '{FilePath}': {e.Message} The defaults are in use.");
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Damaged();
            }

            var settings = AppSettings.Default;
            if (document.RootElement.TryGetProperty(KeepFullHistoryBodiesName, out var keep))
            {
                if (keep.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return Damaged();
                }

                settings = settings with { KeepFullHistoryBodies = keep.GetBoolean() };
            }

            if (document.RootElement.TryGetProperty(OpenCollectionsName, out var open))
            {
                if (open.ValueKind != JsonValueKind.Array || open.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
                {
                    return Damaged();
                }

                settings = settings with { OpenCollections = [.. open.EnumerateArray().Select(e => e.GetString()!)] };
            }

            if (document.RootElement.TryGetProperty(ProxyName, out var proxy))
            {
                if (proxy.ValueKind != JsonValueKind.String)
                {
                    return Damaged();
                }

                settings = settings with { Proxy = proxy.GetString()! };
            }

            return new SettingsLoadResult(settings, null);
        }
        catch (JsonException)
        {
            return Damaged();
        }

        SettingsLoadResult Damaged() => new(
            AppSettings.Default,
            $"'{FilePath}' isn't a settings file INU can read, so the defaults are in use. Changing a setting will replace it.");
    }

    /// <summary>Writes <paramref name="settings"/>, keeping anything else in the file. Returns why it failed, or <c>null</c>.</summary>
    public async Task<string?> SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var temp = $"{FilePath}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}.tmp";
        try
        {
            _fileSystem.CreateDirectory(_directory);
            var existing = await ReadOtherPropertiesAsync(cancellationToken).ConfigureAwait(false);

            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer, WriterOptions))
            {
                json.WriteStartObject();
                json.WriteBoolean(KeepFullHistoryBodiesName, settings.KeepFullHistoryBodies);
                json.WriteStartArray(OpenCollectionsName);
                foreach (var path in settings.OpenCollections)
                {
                    json.WriteStringValue(path);
                }

                json.WriteEndArray();
                json.WriteString(ProxyName, settings.Proxy);
                foreach (var (name, value) in existing)
                {
                    json.WritePropertyName(name);
                    value.WriteTo(json);
                }

                json.WriteEndObject();
            }

            await _fileSystem.WriteAllBytesAsync(temp, buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
            _fileSystem.Replace(temp, FilePath);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return $"couldn't save settings to '{FilePath}': {e.Message}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDelete(temp);
            return $"saving settings to '{FilePath}' was cancelled.";
        }
    }

    /// <summary>The properties a newer INU (or the user) put in the file, to write back untouched.</summary>
    private async Task<List<(string Name, JsonElement Value)>> ReadOtherPropertiesAsync(CancellationToken cancellationToken)
    {
        if (!_fileSystem.FileExists(FilePath))
        {
            return [];
        }

        try
        {
            var bytes = await _fileSystem.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            return
            [
                .. document.RootElement.EnumerateObject()
                    .Where(p => p.Name is not (KeepFullHistoryBodiesName or OpenCollectionsName or ProxyName))
                    .Select(p => (p.Name, p.Value.Clone())),
            ];
        }
        catch (JsonException)
        {
            // A damaged file has nothing worth keeping; LoadAsync already said so.
            return [];
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            _fileSystem.DeleteFile(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind: a temporary file nothing reads.
        }
    }
}
