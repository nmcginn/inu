# BodyPresenterBenchmarks: M5 baseline

`make bench BENCH='*BodyPresenter*'` on the nightly container (linux-x64, so indicative only), committed with M5 (decision 68). PLAN §4.9 allows 1.5 s from a 20 MB JSON body's last byte to its first visible preview; `PreviewOf20MBJson` is Core's share of that.

```

BenchmarkDotNet v0.15.8, Linux Ubuntu 24.04.5 LTS (Noble Numbat)
Intel Xeon Processor 2.10GHz, 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.115
  [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  DefaultJob : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4


```
| Method                     | Mean      | Error     | StdDev    | Ratio | RatioSD | Gen0     | Gen1     | Gen2     | Allocated | Alloc Ratio |
|--------------------------- |----------:|----------:|----------:|------:|--------:|---------:|---------:|---------:|----------:|------------:|
| PreviewOf20MBJson          | 76.897 ms | 3.1617 ms | 9.1725 ms |  1.01 |    0.16 |        - |        - |        - |      6 MB |        1.00 |
| RawPreviewOf20MBJson       |  3.175 ms | 0.0838 ms | 0.2391 ms |  0.04 |    0.01 | 105.4688 | 105.4688 | 105.4688 |      8 MB |        1.33 |
| AllOf20MBJsonPrettyPrinted | 80.188 ms | 2.5803 ms | 7.5269 ms |  1.06 |    0.15 |        - |        - |        - |   18.6 MB |        3.10 |
| PreviewOfShiftJisText      |  8.958 ms | 0.1784 ms | 0.4884 ms |  0.12 |    0.01 |        - |        - |        - |   2.12 MB |        0.35 |
| AllOf20MBText              | 33.521 ms | 0.6666 ms | 1.8693 ms |  0.44 |    0.05 | 133.3333 | 133.3333 | 133.3333 |  38.15 MB |        6.36 |
| HexOf20MBBinary            |  1.295 ms | 0.0308 ms | 0.0898 ms |  0.02 |    0.00 |   9.7656 |   9.7656 |   9.7656 |   1.24 MB |        0.21 |
