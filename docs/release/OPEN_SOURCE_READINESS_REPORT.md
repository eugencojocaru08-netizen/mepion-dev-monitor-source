# Source edition and test coverage

This repository publishes the source of MEPION Dev Monitor under the MIT license. It includes the Windows desktop app, the local Git command-line tool, automated tests and screenshots from synthetic repositories. [Project license](../../LICENSE) · [Component inventory](DEPENDENCIES.md) · [Third-party notices](../../THIRD-PARTY-NOTICES.md)

The application and test sources passed 503 automated tests on a Windows development machine with .NET SDK 10.0.404. Desktop checks covered initial setup, invalid configuration and reopening the app. A fresh Windows installation and live access to both public and private repositories with a dedicated read-only GitHub identity still need validation.

To run this version, build it from source on Windows. The continuous integration workflow builds the solution and runs the tests. The Microsoft terms for redistributing the Windows runtime apply separately to a self-contained executable. [Getting started](../../README.md) · [Microsoft component licensing](https://github.com/dotnet/core/blob/main/license-information-windows.md)
