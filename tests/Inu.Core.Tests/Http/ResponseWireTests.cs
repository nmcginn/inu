using System.Security.Cryptography;
using System.Text;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>What is captured is exactly what came back: status line, header lines, and body bytes.</summary>
public sealed class ResponseWireTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task Response_headers_keep_their_case_order_and_duplicates()
    {
        await using var server = RawServer.Responding(
            "HTTP/1.1 200 OK\r\nset-cookie: a=1\r\nX-Trace: 1\r\nSet-Cookie: b=2\r\nx-trace: 2\r\nCONTENT-LENGTH: 2\r\n\r\nok");

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal(
            [new("set-cookie", "a=1"), new("X-Trace", "1"), new("Set-Cookie", "b=2"), new("x-trace", "2"), new HttpHeader("CONTENT-LENGTH", "2")],
            result.Response!.Headers);
        Assert.Equal("ok", result.BodyText());
    }

    [Fact]
    public async Task The_status_line_is_kept_as_sent_including_an_unusual_reason_phrase()
    {
        await using var server = RawServer.Responding("HTTP/1.0 418 I'm a teapot, short and stout\r\nContent-Length: 0\r\n\r\n");

        var response = (await Send.Async(Send.Request("GET", server.Url("/")))).Response!;

        Assert.Equal(("HTTP/1.0", 418, "I'm a teapot, short and stout"), (response.HttpVersion, response.StatusCode, response.ReasonPhrase));
    }

    [Fact]
    public async Task A_status_line_without_a_reason_phrase_is_accepted()
    {
        await using var server = RawServer.Responding("HTTP/1.1 200\r\nContent-Length: 0\r\n\r\n");

        var response = (await Send.Async(Send.Request("GET", server.Url("/")))).Response!;

        Assert.Equal((200, ""), (response.StatusCode, response.ReasonPhrase));
    }

    [Fact]
    public async Task Bare_LF_line_endings_are_tolerated()
    {
        await using var server = RawServer.Responding("HTTP/1.1 200 OK\nContent-Length: 3\nX-A: b\n\nabc");

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal("abc", result.BodyText());
        Assert.Equal([new("Content-Length", "3"), new HttpHeader("X-A", "b")], result.Response!.Headers);
    }

    [Fact]
    public async Task Non_UTF8_header_bytes_are_kept_one_character_per_byte()
    {
        var head = Encoding.Latin1.GetBytes("HTTP/1.1 200 OK\r\nX-Name: café\r\nContent-Length: 0\r\n\r\n");

        await using var server = RawServer.Responding(head);
        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal("café", result.Response!.HeaderValues("X-Name").Single());
    }

    [Fact]
    public async Task A_chunked_body_is_reassembled_and_its_trailers_kept()
    {
        await using var server = RawServer.Responding(
            "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5;ext=1\r\nhello\r\n1\r\n \r\n5\r\nworld\r\n0\r\nX-Checksum: abc\r\n\r\n");

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal("hello world", result.BodyText());
        Assert.Equal([new HttpHeader("X-Checksum", "abc")], result.Response!.Trailers);
    }

    [Fact]
    public async Task A_body_with_no_length_is_read_until_the_server_closes()
    {
        await using var server = RawServer.Responding("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\nall of this until close");

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal("all of this until close", result.BodyText());
    }

    [Fact]
    public async Task Interim_100_Continue_responses_are_recorded_and_the_final_response_returned()
    {
        await using var server = RawServer.Responding(
            "HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 103 Early Hints\r\nLink: </a.css>\r\n\r\nHTTP/1.1 201 Created\r\nContent-Length: 2\r\n\r\nok");

        var result = await Send.Async(Send.Request("POST", server.Url("/"), "x"u8.ToArray(), ("Content-Length", "1"), ("Expect", "100-continue")));

        Assert.Equal(201, result.Response!.StatusCode);
        Assert.Equal([100, 103], result.Response.Interim.Select(i => i.StatusCode));
        Assert.Equal("</a.css>", result.Response.Interim[1].Headers.Single().Value);
        Assert.Equal("ok", result.BodyText());
    }

    [Fact]
    public async Task A_HEAD_response_has_no_body_whatever_its_Content_Length_says()
    {
        await using var server = RawServer.Responding("HTTP/1.1 200 OK\r\nContent-Length: 12345\r\n\r\n");

        var result = await Send.Async(Send.Request("HEAD", server.Url("/")));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(0, result.Response!.Body.Length);
        Assert.Equal("12345", result.Response.HeaderValues("content-length").Single());
    }

    [Theory]
    [InlineData(204)]
    [InlineData(304)]
    [InlineData(200)]
    public async Task Empty_responses_complete_with_a_zero_byte_body(int status)
    {
        var result = await Send.Async(Send.Request("GET", Server.Url($"/status/{status}"), ("Host", "localhost")));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(status, result.Response!.StatusCode);
        Assert.Equal(0, result.Response.Body.Length);
        Assert.Equal(0, result.Response.EncodedSizeBytes);
    }

    [Fact]
    public async Task A_304_with_a_Content_Length_has_no_body_and_does_not_hang()
    {
        // A 304 may describe the cached body's length; reading that many bytes would wait forever.
        await using var server = RawServer.Start(async c =>
        {
            await c.ReadRequestHeadAsync();
            await c.WriteAsync("HTTP/1.1 304 Not Modified\r\nContent-Length: 500\r\nETag: \"v1\"\r\n\r\n");
            await Task.Delay(Timeout.Infinite, c.Stopping);
        });

        var result = await Send.Async(Send.Request("GET", server.Url("/")), new SendOptions { TimeoutMs = 2000 });

        Assert.Equal(SendOutcome.Completed, result.Outcome);
        Assert.Equal(304, result.Response!.StatusCode);
        Assert.Equal(0, result.Response.Body.Length);
    }

    public static TheoryData<string, byte[]> AwkwardBodies() => new()
    {
        { "latin1", Encoding.Latin1.GetBytes("Grüße aus Köln, © 2026") },
        { "shift_jis", [0x93, 0xFA, 0x96, 0x7B, 0x8C, 0xEA, 0x82, 0xC5, 0x82, 0xB7] },
        { "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0xFF, 0x00] },
        { "nul-and-crlf", [0x00, 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0xFF] },
        { "empty", [] },
    };

    [Theory]
    [MemberData(nameof(AwkwardBodies))]
    public async Task Body_bytes_arrive_exactly_as_sent_whatever_they_are(string name, byte[] body)
    {
        Server.RouteBytes($"/awkward/{name}", body, ("Content-Type", "application/json"));

        var result = await Send.Async(Send.Request("GET", Server.Url($"/awkward/{name}"), ("Host", "localhost")));

        Assert.Equal(body, result.BodyBytes());
        Assert.Equal(ContentDecoding.NotEncoded, result.Response!.Decoding);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_20_MB_single_line_minified_JSON_body_arrives_intact(bool chunked)
    {
        var json = LargeJson.Bytes;
        var path = chunked ? "/large/chunked" : "/large/length";
        Server.Route(path, async context =>
        {
            context.Response.ContentType = "application/json";
            if (!chunked)
            {
                context.Response.ContentLength = json.Length;
            }

            // Uneven writes, so chunk boundaries fall mid-token.
            for (var offset = 0; offset < json.Length; offset += 777_777)
            {
                await context.Response.Body.WriteAsync(json.AsMemory(offset, Math.Min(777_777, json.Length - offset)));
            }
        });

        var result = await Send.Async(Send.Request("GET", Server.Url(path), ("Host", "localhost")));

        var body = result.BodyBytes();
        Assert.Equal(json.Length, body.Length);
        Assert.Equal(SHA256.HashData(json), SHA256.HashData(body));
        Assert.Equal(chunked, result.Response!.HeaderValues("Transfer-Encoding").Contains("chunked"));
    }

    [Fact]
    public async Task A_slowly_trickling_chunked_body_is_read_to_the_end_and_its_download_time_measured()
    {
        Server.Route("/trickle", async context =>
        {
            await context.Response.StartAsync();
            for (var i = 0; i < 6; i++)
            {
                await context.Response.Body.WriteAsync(Encoding.ASCII.GetBytes($"part{i};"));
                await context.Response.Body.FlushAsync();
                await Task.Delay(50);
            }
        });

        var result = await Send.Async(Send.Request("GET", Server.Url("/trickle"), ("Host", "localhost")));

        Assert.Equal("part0;part1;part2;part3;part4;part5;", result.BodyText());
        Assert.True(result.Exchanges.Single().Timings.Download >= TimeSpan.FromMilliseconds(200), $"Download was {result.Exchanges.Single().Timings.Download}.");
    }

    [Theory]
    [InlineData("SSH-2.0-OpenSSH_9.6\r\n", "status line")]
    [InlineData("HTTP/2 200\r\n\r\n", "status line")]
    [InlineData("HTTP/1.1 abc OK\r\n\r\n", "status line")]
    [InlineData("HTTP/1.1 200 OK\r\nno colon here\r\n\r\n", "without a name and colon")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nContent-Length: 3\r\n\r\nabc", "disagree")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: -1\r\n\r\n", "isn't a whole number")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\n", "chunk size")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nabc\r\n0\r\n\r\n", "longer than its size")]
    public async Task A_malformed_response_is_a_protocol_error_that_says_what_was_wrong(string response, string expected)
    {
        await using var server = RawServer.Responding(response);

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal(SendOutcome.ProtocolError, result.Outcome);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(result.Response);
    }

    [Theory]
    [InlineData("", "without sending a response")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Le", "middle of a response line")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 10\r\n", "middle of the response headers")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc", "after 3 of 10 body bytes")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nabc\r\n", "before its last chunk")]
    public async Task A_response_cut_short_by_the_server_is_a_lost_connection_that_says_how_far_it_got(string response, string expected)
    {
        await using var server = RawServer.Responding(response);

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal(SendOutcome.ConnectionLost, result.Outcome);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_response_head_that_never_ends_is_refused_at_1_MB()
    {
        await using var server = RawServer.Start(async c =>
        {
            await c.ReadRequestHeadAsync();
            await c.WriteAsync("HTTP/1.1 200 OK\r\n");
            var filler = Encoding.ASCII.GetBytes("X-Filler: " + new string('a', 1000) + "\r\n");
            for (var i = 0; i < 1100; i++)
            {
                await c.WriteAsync(filler);
            }
        });

        var result = await Send.Async(Send.Request("GET", server.Url("/")));

        Assert.Equal(SendOutcome.ProtocolError, result.Outcome);
        Assert.Contains("1 MB", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>One 20 MB single-line minified JSON document, built once for the test run.</summary>
    private static class LargeJson
    {
        public static byte[] Bytes { get; } = Build();

        private static byte[] Build()
        {
            var builder = new StringBuilder(21 * 1024 * 1024);
            builder.Append("{\"items\":[");
            for (var i = 0; builder.Length < 20 * 1024 * 1024; i++)
            {
                builder.Append(i == 0 ? "" : ",")
                    .Append("{\"id\":").Append(i)
                    .Append(",\"name\":\"shiba-").Append(i)
                    .Append("\",\"tags\":[\"good\",\"dog\"],\"score\":").Append(i % 97).Append(".5}");
            }

            return Encoding.UTF8.GetBytes(builder.Append("]}").ToString());
        }
    }
}
