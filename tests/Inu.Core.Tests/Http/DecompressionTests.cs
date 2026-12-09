using System.IO.Compression;
using System.Text;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>gzip, deflate, and br bodies are decoded, both sizes are reported, and anything else is left exactly as received.</summary>
public sealed class DecompressionTests(ServerFixture fixture)
{
    private static readonly byte[] Original = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"dog\":\"shiba\",\"good\":true}", 400)));

    private LoopbackServer Server => fixture.Server;

    public static TheoryData<string, string> Codings() => new()
    {
        { "gzip", "gzip" },
        { "x-gzip", "gzip" },
        { "GZIP", "gzip" },
        { "br", "br" },
        { "deflate", "zlib" },
        { "deflate", "raw-deflate" },
    };

    [Theory]
    [MemberData(nameof(Codings))]
    public async Task An_encoded_body_is_decoded_and_both_sizes_reported(string contentEncoding, string format)
    {
        var encoded = Compress(Original, format);
        var path = $"/compressed/{contentEncoding}/{format}";
        Server.RouteBytes(path, encoded, ("Content-Encoding", contentEncoding));

        var result = await Send.Async(Send.Request("GET", Server.Url(path), ("Host", "localhost"), ("Accept-Encoding", "gzip, deflate, br")));

        Assert.Equal(Original, result.BodyBytes());
        Assert.Equal(ContentDecoding.Decoded, result.Response!.Decoding);
        Assert.Equal(encoded.Length, result.Response.EncodedSizeBytes);
        Assert.Equal(Original.Length, result.Response.DecodedSizeBytes);
        Assert.True(result.Response.EncodedSizeBytes < result.Response.DecodedSizeBytes);
    }

    [Fact]
    public async Task A_chunked_gzip_body_is_de_chunked_then_decoded()
    {
        var encoded = Compress(Original, "gzip");
        Server.Route("/compressed/chunked", async context =>
        {
            context.Response.Headers.ContentEncoding = "gzip";
            for (var offset = 0; offset < encoded.Length; offset += 100)
            {
                await context.Response.Body.WriteAsync(encoded.AsMemory(offset, Math.Min(100, encoded.Length - offset)));
                await context.Response.Body.FlushAsync();
            }
        });

        var result = await Send.Async(Send.Request("GET", Server.Url("/compressed/chunked"), ("Host", "localhost")));

        Assert.Equal(Original, result.BodyBytes());
        Assert.Equal(encoded.Length, result.Response!.EncodedSizeBytes);
    }

    [Fact]
    public async Task Stacked_codings_are_undone_in_reverse_order()
    {
        var encoded = Compress(Compress(Original, "zlib"), "gzip");
        Server.RouteBytes("/compressed/stacked", encoded, ("Content-Encoding", "deflate, gzip"));

        var result = await Send.Async(Send.Request("GET", Server.Url("/compressed/stacked"), ("Host", "localhost")));

        Assert.Equal(Original, result.BodyBytes());
    }

    [Fact]
    public async Task With_decoding_off_the_body_is_the_bytes_as_received()
    {
        var encoded = Compress(Original, "gzip");
        Server.RouteBytes("/compressed/raw", encoded, ("Content-Encoding", "gzip"));

        var result = await Send.Async(
            Send.Request("GET", Server.Url("/compressed/raw"), ("Host", "localhost")),
            new SendOptions { DecodeContent = false });

        Assert.Equal(encoded, result.BodyBytes());
        Assert.Equal(ContentDecoding.Skipped, result.Response!.Decoding);
        Assert.Equal(result.Response.EncodedSizeBytes, result.Response.DecodedSizeBytes);
    }

    [Fact]
    public async Task An_encoding_INU_cannot_decode_is_left_as_received_with_a_note()
    {
        var bytes = new byte[] { 0x28, 0xB5, 0x2F, 0xFD, 0x00, 0x01, 0x02 };
        Server.RouteBytes("/compressed/zstd", bytes, ("Content-Encoding", "zstd"));

        var result = await Send.Async(Send.Request("GET", Server.Url("/compressed/zstd"), ("Host", "localhost")));

        Assert.Equal(bytes, result.BodyBytes());
        Assert.Equal(ContentDecoding.Unsupported, result.Response!.Decoding);
        Assert.Contains("zstd", result.Response.DecodingNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_that_claims_gzip_but_is_not_is_kept_as_received_with_a_note()
    {
        var bytes = Encoding.UTF8.GetBytes("{\"not\":\"gzip at all\"}");
        Server.RouteBytes("/compressed/liar", bytes, ("Content-Encoding", "gzip"));

        var result = await Send.Async(Send.Request("GET", Server.Url("/compressed/liar"), ("Host", "localhost")));

        Assert.Equal(SendOutcome.Completed, result.Outcome);
        Assert.Equal(bytes, result.BodyBytes());
        Assert.Equal(ContentDecoding.Failed, result.Response!.Decoding);
        Assert.Contains("didn't decode", result.Response.DecodingNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gzip_bytes_without_a_Content_Encoding_header_are_not_decoded()
    {
        // gzip served as application/json, no Content-Encoding: the body is what the server said it is.
        var encoded = Compress(Original, "gzip");
        Server.RouteBytes("/compressed/unlabelled", encoded, ("Content-Type", "application/json"));

        var result = await Send.Async(Send.Request("GET", Server.Url("/compressed/unlabelled"), ("Host", "localhost")));

        Assert.Equal(encoded, result.BodyBytes());
        Assert.Equal(ContentDecoding.NotEncoded, result.Response!.Decoding);
    }

    [Fact]
    public async Task Identity_is_not_an_encoding()
    {
        Server.RouteBytes("/compressed/identity", Original, ("Content-Encoding", "identity"));

        var result = await Send.Async(Send.Request("GET", Server.Url("/compressed/identity"), ("Host", "localhost")));

        Assert.Equal(Original, result.BodyBytes());
        Assert.Equal(ContentDecoding.NotEncoded, result.Response!.Decoding);
    }

    [Fact]
    public async Task The_engine_never_asks_for_compression_on_its_own()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/echo"), ("Host", "localhost")));

        Assert.DoesNotContain("Accept-Encoding", result.BodyText(), StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] Compress(byte[] data, string format)
    {
        using var output = new MemoryStream();
        using (Stream compressor = format switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "br" => new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "zlib" => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "raw-deflate" => new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        })
        {
            compressor.Write(data);
        }

        return output.ToArray();
    }
}

public sealed class ContentDecoderLimitTests
{
    [Fact]
    public async Task A_body_that_inflates_past_the_limit_is_kept_as_received_instead_of_exhausting_memory()
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            await gzip.WriteAsync(new byte[10 * 1024 * 1024], TestContext.Current.CancellationToken);
        }

        var encoded = compressed.ToArray();
        var response = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = 200,
            ReasonPhrase = "OK",
            Headers = [new("Content-Encoding", "gzip")],
            Body = MessageBody.FromBytes(encoded),
            EncodedSizeBytes = encoded.Length,
        };

        var decoded = await ContentDecoder.DecodeAsync(response, enabled: true, spill: null, TestContext.Current.CancellationToken, maxDecodedBytes: 1024 * 1024);

        Assert.Equal(ContentDecoding.Failed, decoded.Decoding);
        Assert.Equal(encoded, decoded.Body.ToArray());
        Assert.Contains("more than 1048576 bytes", decoded.DecodingNote, StringComparison.Ordinal);
    }
}
