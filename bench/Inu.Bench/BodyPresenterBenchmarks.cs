using System.Text;
using BenchmarkDotNet.Attributes;
using Inu.Core.Bodies;

namespace Inu.Bench;

/// <summary>
/// The response pane's body pipeline (M5, PLAN §4.5), which runs off the UI thread between the last
/// byte arriving and the preview appearing. PLAN §4.9 allows 1.5 s for a 20 MB minified JSON body
/// from last byte to first visible preview; <see cref="PreviewOf20MBJson"/> is the Core half of that,
/// and the GUI adds building the first part of the document and laying it out (decision 67).
/// </summary>
[MemoryDiagnoser]
public class BodyPresenterBenchmarks
{
    private const int TwentyMB = 20 * 1024 * 1024;

    private byte[] _json = [];
    private byte[] _shiftJis = [];
    private byte[] _binary = [];
    private byte[] _text = [];

    [GlobalSetup]
    public void SetUp()
    {
        var json = new StringBuilder(TwentyMB + 200).Append('[');
        for (var i = 0; json.Length < TwentyMB; i++)
        {
            json.Append(i > 0 ? "," : "").Append("{\"id\":").Append(i).Append(",\"name\":\"shiba ").Append(i)
                .Append("\",\"tags\":[\"good\",\"dog\"],\"weight\":10.5,\"adopted\":null}");
        }

        _json = Encoding.UTF8.GetBytes(json.Append(']').ToString());
        _shiftJis = CodePagesEncodingProvider.Instance.GetEncoding("shift_jis")!.GetBytes(string.Concat(Enumerable.Repeat("柴犬はかわいい。\n", 150_000)));
        _binary = new byte[TwentyMB];
        new Random(5).NextBytes(_binary);
        _binary[3] = 0;
        _text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("2026-12-08T04:07:17Z INFO request served in 12 ms\n", 400_000)));
    }

    /// <summary>The default view of a 20 MB single-line JSON body: formatted whole, the first 2 MB decoded.</summary>
    [Benchmark(Baseline = true)]
    public BodyView PreviewOf20MBJson() => Present(_json, "application/json", BodyViewOptions.Default);

    /// <summary>"Raw" on the same body: its first 2 MB, one line cut to 4,000 characters.</summary>
    [Benchmark]
    public BodyView RawPreviewOf20MBJson() => Present(_json, "application/json", BodyViewOptions.Default with { Format = false });

    /// <summary>"Load full" on the same body: all of it formatted and decoded.</summary>
    [Benchmark]
    public BodyView AllOf20MBJsonPrettyPrinted() => Present(_json, "application/json", BodyViewOptions.Default with { Full = true });

    /// <summary>A 3.6 MB Shift_JIS page: the charset found, the first 2 MB decoded.</summary>
    [Benchmark]
    public BodyView PreviewOfShiftJisText() => Present(_shiftJis, "text/html; charset=Shift_JIS", BodyViewOptions.Default);

    /// <summary>A 20 MB log: plain UTF-8 text, all of it, in short lines.</summary>
    [Benchmark]
    public BodyView AllOf20MBText() => Present(_text, "text/plain", BodyViewOptions.Default with { Full = true });

    /// <summary>A 20 MB binary body: found binary, the first 64 KB as hex.</summary>
    [Benchmark]
    public BodyView HexOf20MBBinary() => Present(_binary, "application/octet-stream", BodyViewOptions.Default);

    private static BodyView Present(byte[] body, string contentType, BodyViewOptions options) =>
        BodyPresenter.Present(body, body.Length, contentType, options, CancellationToken.None);
}
