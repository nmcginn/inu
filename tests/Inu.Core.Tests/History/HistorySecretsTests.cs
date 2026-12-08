using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// Sensitive header values never reach the database or a body file in plain text (PLAN §4.3,
/// decision 51). Each test scans every byte written under the history directory.
/// </summary>
public sealed class HistorySecretsTests
{
    private const string Bearer = "Bearer s3cr3t-t0ken-4f9a";
    private const string Cookie = "session=c00kie-value-77e1";
    private const string ProxyAuth = "Basic cHJveHk6cGFzc3dvcmQ=";

    private static HistoryRecord WithSecrets(byte[]? largeBody = null) => Record(
        method: "POST",
        requestBody: largeBody,
        responseBody: largeBody,
        headers:
        [
            new("Host", "api.test"),
            new("authorization", Bearer),
            new("Cookie", Cookie),
            new("Proxy-Authorization", ProxyAuth),
            new("X-Visible", "fine"),
        ]);

    [Fact]
    public async Task With_no_secret_store_no_sensitive_value_is_written_anywhere()
    {
        var directory = NewDirectory();
        var store = Store(directory);

        var saved = await store.SaveAsync(WithSecrets(largeBody: HistoryRoundTripTests.Filled(300 * 1024, 0x41)), Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.NotEmpty(BodyFiles(directory));
        Assert.False(AnyFileContains(directory, "s3cr3t-t0ken-4f9a"));
        Assert.False(AnyFileContains(directory, "c00kie-value-77e1"));
        Assert.False(AnyFileContains(directory, "cHJveHk6cGFzc3dvcmQ="));
        Assert.True(AnyFileContains(directory, "fine"), "The scan should see the database's ordinary contents.");
        Assert.Equal(["authorization", "Cookie", "Proxy-Authorization"], saved.WithheldHeaderNames);
    }

    [Fact]
    public async Task A_withheld_header_reads_back_by_name_with_no_value_and_the_request_cant_be_resent_as_is()
    {
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(WithSecrets());
        var request = (await store.GetAsync(id)).Request;

        var authorization = request.Headers[1];
        Assert.Equal(("authorization", "", true), (authorization.Header.Name, authorization.Header.Value, authorization.Withheld));
        Assert.Equal(new StoredHeader(new HttpHeader("X-Visible", "fine"), false), request.Headers[4]);
        Assert.False(request.IsComplete);
        Assert.Null(request.ToRequestSpec());
    }

    [Fact]
    public async Task With_a_secret_store_the_values_come_back_and_still_never_touch_the_disk()
    {
        var directory = NewDirectory();
        var secrets = new InMemorySecretStore();
        var store = Store(directory, secrets);

        var saved = await store.SaveAsync(WithSecrets(), Token);
        var request = (await store.GetAsync(saved.Id!)).Request;

        Assert.Empty(saved.WithheldHeaderNames);
        Assert.False(AnyFileContains(directory, "s3cr3t-t0ken-4f9a"));
        Assert.False(AnyFileContains(directory, "c00kie-value-77e1"));
        Assert.True(request.IsComplete);
        Assert.Equal(WithSecrets().Request.Headers, request.ToRequestSpec()!.Headers);
        // Keyed by the entry's id (PLAN §4.3).
        Assert.All(secrets.Contents.Keys, key => Assert.StartsWith($"history/{saved.Id}/", key, StringComparison.Ordinal));
        Assert.Equal(3, secrets.Contents.Count);
    }

    [Fact]
    public async Task The_same_secret_sent_on_every_redirect_hop_is_stored_once()
    {
        var secrets = new InMemorySecretStore();
        var store = Store(NewDirectory(), secrets);
        var record = WithSecrets();
        var hop = record.Result.Exchanges[0];
        record = record with { Result = record.Result with { Exchanges = [hop, hop, hop] } };

        var id = await store.SaveAsync(record);
        var entry = await store.GetAsync(id);

        Assert.Equal(3, secrets.Contents.Count);
        Assert.All(entry.Exchanges, e => Assert.Equal(Bearer, e.Request.Headers[1].Header.Value));
    }

    [Fact]
    public async Task A_secret_store_that_refuses_withholds_the_value_rather_than_writing_it()
    {
        var directory = NewDirectory();
        var store = Store(directory, new InMemorySecretStore { Refuse = true });

        var saved = await store.SaveAsync(WithSecrets(), Token);

        Assert.True(saved.Saved);
        Assert.Equal(3, saved.WithheldHeaderNames.Count);
        Assert.False(AnyFileContains(directory, "s3cr3t-t0ken-4f9a"));
    }

    [Fact]
    public async Task A_secret_missing_from_the_store_later_reads_back_as_withheld()
    {
        var secrets = new InMemorySecretStore();
        var store = Store(NewDirectory(), secrets);
        var id = await store.SaveAsync(WithSecrets());

        await secrets.DeleteAsync($"history/{id}/0", Token);
        var request = (await store.GetAsync(id)).Request;

        Assert.True(request.Headers[1].Withheld);
        Assert.False(request.Headers[2].Withheld);
    }

    [Fact]
    public async Task Headers_the_user_marks_sensitive_are_kept_out_too()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions
        {
            Directory = directory,
            SensitiveHeaderNames = new HashSet<string>(["X-Api-Key"], StringComparer.OrdinalIgnoreCase),
        });

        var saved = await store.SaveAsync(Record(headers: [new("x-api-key", "k3y-0f-the-user")]), Token);

        Assert.Equal(["x-api-key"], saved.WithheldHeaderNames);
        Assert.False(AnyFileContains(directory, "k3y-0f-the-user"));
    }

    [Fact]
    public async Task Pruning_an_entry_deletes_its_secrets()
    {
        var secrets = new InMemorySecretStore();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = NewDirectory(), Secrets = secrets, MaxEntries = 1 });

        var first = await store.SaveAsync(WithSecrets());
        var second = await store.SaveAsync(WithSecrets());

        Assert.DoesNotContain(secrets.Contents.Keys, k => k.StartsWith($"history/{first}/", StringComparison.Ordinal));
        Assert.Equal(3, secrets.Contents.Keys.Count(k => k.StartsWith($"history/{second}/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_failed_save_never_puts_a_secret_in_its_message()
    {
        var blocker = Path.Combine(NewDirectory(), "file");
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        await File.WriteAllTextAsync(blocker, "not a directory", Token);
        var store = Store(Path.Combine(blocker, "history"));

        var saved = await store.SaveAsync(WithSecrets(), Token);

        Assert.False(saved.Saved);
        Assert.DoesNotContain("s3cr3t", saved.Error, StringComparison.Ordinal);
    }
}
