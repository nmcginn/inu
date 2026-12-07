using Inu.Cli;

// The only place the CLI touches the real console. Everything else takes its streams
// as parameters so tests can run it in-process (docs/ARCHITECTURE.md).
using var stdout = Console.OpenStandardOutput();
using var stderr = Console.OpenStandardError();
return CliApp.Run(args, stdout, stderr);
