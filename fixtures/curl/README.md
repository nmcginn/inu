# curl fixtures

Golden cases for `inu send`'s curl-subset parser (M2). Each `*.json` file is one command line:

- `shell`: where it was typed: `bash`, `pwsh-7.3` (PowerShell 7.3 or later), `windows-powershell-5.1`, or `cmd`.
- `commandLine`: the command as a user would type it in that shell.
- `argv`: the arguments `inu` receives from that shell, after its quoting rules. Tests start here, at the argv level, so the quoting differences between shells are explicit rather than simulated.
- `files` and `stdin`: inputs for `@file` and `@-`, created in a temporary working directory.
- `expect`: the request `inu send` must build: `method`, `url`, `headers` (each line exactly as it goes on the wire, in wire order; `{version}` is INU's version), `body` (text), the send options that differ from the defaults (`followRedirects`, `keepMethodOnRedirect`, `allowInvalidCertificates`, `timeoutMs`, `decodeContent`), and `warnings`, text each stderr warning must contain (none if absent).

`Inu.Cli.Tests` checks every `bash` fixture's `argv` against what bash itself produces from `commandLine`. The PowerShell and cmd fixtures record those shells' documented behaviour; no shell but bash runs in CI.
