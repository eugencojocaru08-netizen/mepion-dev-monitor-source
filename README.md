# MEPION Dev Monitor

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Windows x64](https://img.shields.io/badge/platform-Windows_x64-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

A Windows desktop dashboard for Git worktrees, unpublished commits and GitHub pull requests. Open it when you need to decide which checkout to return to, what exists only on your machine, or whether a pull request needs attention.

![Dashboard showing one clean and one modified worktree in two example repositories](docs/images/general.png)

## What you can see

- **General** groups worktrees, branches and pull requests that need attention. Search with **Ctrl+K** and select an item to see the observations behind its status.
- **Git Workspace** maps branches against the default branch and shows which worktree holds each branch. The commit graph shows local and remote-tracking history, with 300 commits initially and up to 1,999 on demand.
- **GitHub** places issue links, pull requests, checks and reviews on a timeline. Closing-issue links come from GitHub. Local branch and worktree associations are calculated on the computer.

![Branch map for the demonstration repositories](docs/images/workspace.png)

A clean checkout can still contain unpublished work. The monitor separates file changes, upstream divergence and the age of the last fetch. This also helps teams reviewing work spread across AI-assisted branches. The app has no AI model, agent integration or orchestration service.

## Run from source

MEPION Dev Monitor runs on Windows x64. Install Git for Windows and the .NET SDK specified in the global.json file at the repository root. The current interface is in Romanian.

1. Clone or download this source repository, open PowerShell in its root directory and run the commands under **Build and test** below.
2. In the app, select **Adaugă repository…** (Add repository) and choose a local Git working tree.
3. Choose that repository or **Toate** (All). Press **F5** to refresh. To update remote-tracking references, run a Git fetch separately.
4. For pull requests and checks, sign in with GitHub CLI outside the app and configure an owner/repository identifier. Leave the GitHub field empty for local-only monitoring.

## Configuration and privacy

Start with [monitor.sample.json](monitor.sample.json). The desktop app accepts `--config <file>`. Otherwise it checks beside the executable and then in `%APPDATA%\MEPION.DevMonitor\monitor.json`. Adding the first repository creates the profile file when no configuration exists. Adding to an existing configuration rewrites its JSON and removes comments. Restart after manual edits. **Recitește monitor.json** reloads a missing or invalid configuration from the setup screen.

Use a configuration that you control. Custom `gitExecutable` and `ghExecutable` paths must be absolute and belong in the profile configuration or a file you select explicitly. The optional CLI uses the profile configuration by default. To read a particular file, pass its path as the first argument.

Each repository has a name, a working tree path and an optional GitHub identifier. Optional project links open on github.com. Lifecycle labels are user-supplied. `refreshIntervalMinutes` defaults to 0 for manual refresh. The sample includes the actual threshold defaults.

Local Git commands use an allowlist and suppress optional locks. The monitor reads existing Git state. It has no buttons to fetch, push, commit or merge. GitHub reads use REST and a fixed GraphQL query. `gh` uses its existing credentials. No administrator or repository write access is needed for routine monitoring. The Windows account needs read access to the selected folders and write access to its own profile.

The app writes configuration and theme settings under `%APPDATA%\MEPION.DevMonitor` and snapshots and a diagnostic log under `%LOCALAPPDATA%\MEPION.DevMonitor`. Snapshots can include paths, file names, authors, commit subjects and private GitHub metadata. They remain readable offline and may persist after GitHub sign-out. Review any data you plan to share. Use a user-controlled installation directory and trusted local checkouts. [Security reporting](SECURITY.md)

## Build and test

On Windows with the SDK selected by `global.json`, run from the repository root:

```powershell
dotnet restore MEPION.DevMonitor.sln
dotnet build MEPION.DevMonitor.sln -c Release --no-restore
dotnet test MEPION.DevMonitor.sln -c Release --no-build
dotnet run --project src/DevMonitor.App
```

For machine-readable local Git observations, run `dotnet run --project src/DevMonitor.Cli -- C:\Demo\monitor.json`. The output is JSON. To build the standalone executable and ZIP, follow the [candidate build instructions](docs/release/v0.1.0.md).

## Architecture and limits

`DevMonitor.Core` owns the command policies, Git and GitHub readers, parsers, evaluation rules, configuration and snapshot cache. `DevMonitor.Presentation` maps observations to view models. `DevMonitor.App` provides the WPF interface and Windows services. `DevMonitor.Cli` shares the core. The test project uses xUnit, temporary Git repositories and synthetic GitHub responses. The application does not require Revit, a network share or a MEPION server.

- Local comparisons depend on existing remote-tracking refs. Git reads taken while another tool is changing the checkout can reflect different instants.
- Bare repositories are unsupported. For a filtered worktree the monitor can skip file status. Nested submodule working-directory changes are omitted. Missing observations are shown as unknown.
- GitHub support targets github.com. Lists are bounded to one page of open pull requests and issues (up to 100 each). Recent closed PRs use the configured limit. Open PRs receive detailed checks and reviews. A full review page or a reported partial checks page yields unavailable evidence. The graph and issue links also have bounded windows.
- The dashboard reports observed evidence. Verify merge eligibility and required checks on GitHub. Large repositories can reach time or output limits. The executable is unsigned.

The first release is under preparation. Priorities are clean-Windows validation, reliable read-only observations and feedback on setup. The disabled sidebar entries are placeholders. [Contributing](CONTRIBUTING.md) · [Test coverage](docs/test-report.md)

## License

The original Dev Monitor code is licensed under the [MIT License](LICENSE), copyright (c) 2026 mepion. Third-party dependencies and Windows runtime components retain their individual terms. [Third-party notices](THIRD-PARTY-NOTICES.md)
