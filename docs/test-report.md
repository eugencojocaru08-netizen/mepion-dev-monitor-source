# Test coverage

The Windows suite exercises Core and Presentation. It creates temporary repositories and linked worktrees, uses controlled GitHub responses and compares before/after fingerprints of test repositories. It covers configuration discovery, setup errors, allowlisted commands, filters, parsers, local status and upstream evaluation, cache fallback, branch maps, commit graphs and issue/PR associations.

Run `dotnet test MEPION.DevMonitor.sln -c Release` on Windows with Git and the .NET 10 SDK. To retain machine-readable evidence add `--logger trx --results-directory artifacts/validation`. These tests do not require a GitHub token. The live WPF checks and the coverage gaps for this candidate are listed in the [readiness report](release/OPEN_SOURCE_READINESS_REPORT.md).
