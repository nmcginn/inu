using BenchmarkDotNet.Running;

// `make bench` runs every benchmark; pass BenchmarkDotNet's own arguments through ARGS
// (for example ARGS="--filter *Save*") to run fewer.
BenchmarkSwitcher.FromAssembly(typeof(Inu.Bench.HistoryWriteBenchmarks).Assembly).Run(args);
