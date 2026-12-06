# Dependency inventory

This inventory covers the .NET 10 Windows x64 WPF application and its .NET test project. Package versions were read from the resolved NuGet graphs and checked against the single-file application's embedded dependency manifest. The CLI and core library have no direct third-party NuGet package references. The CLI is built separately from the desktop application.

## Packages included with the application

| Package | Version | Relationship | License scope |
| --- | --- | --- | --- |
| CommunityToolkit.Mvvm | 8.4.2 | Direct in the desktop app and presentation library. Supplies a runtime assembly and build-time source generators. | MIT plus upstream notices |
| WPF-UI | 4.3.0 | Direct in the desktop app. Supplies WPF controls, resources and icons. | MIT plus upstream notices |
| WPF-UI.Abstractions | 4.3.0 | Transitive via WPF-UI. | MIT plus upstream notices |
| Microsoft.NETCore.App.Runtime.win-x64 | 10.0.15 | .NET runtime pack for the self-contained Windows executable. The SDK also uses its installed Microsoft.NETCore.App.Host.win-x64 10.0.15 single-file host. | MIT with component-specific Microsoft terms and third-party notices |
| Microsoft.WindowsDesktop.App.Runtime.win-x64 | 10.0.15 | Runtime pack for the WPF framework reference. | MIT with component-specific Microsoft terms and third-party notices |

The single-file dependency manifest also lists the application's own desktop, presentation and core assemblies. Native content includes the WPF drawing stack and the D3D compiler. Git and the optional GitHub CLI are separate executables installed by the user. Release notices and Microsoft terms are listed in [third-party notices](../../THIRD-PARTY-NOTICES.md).

## Build and test dependencies

The build examined used SDK 10.0.404. The SDK selection policy requests 10.0.404 with `latestPatch` roll-forward. The Windows x64 single-file restore selects Microsoft.NET.ILLink.Tasks 10.0.15 (MIT) for SDK build tooling and also requests Microsoft.AspNetCore.App.Runtime.win-x64 10.0.15 for download. The published app's embedded dependency manifest contains neither package. The desktop app uses the two runtime packs listed above.

The test project's resolved NuGet dependencies follow. The direct application dependency CommunityToolkit.Mvvm 8.4.2 also reaches the tests through their presentation-library reference. Test and coverage packages are absent from the desktop bundle.

| Package | Version | Relationship in tests | Declared package license |
| --- | --- | --- | --- |
| coverlet.collector | 6.0.4 | Direct coverage collector | MIT |
| Microsoft.NET.Test.Sdk | 17.14.1 | Direct test SDK | MIT |
| xunit | 2.9.3 | Direct test framework | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Direct test adapter | Apache-2.0 |
| Microsoft.CodeCoverage | 17.14.1 | Via Microsoft.NET.Test.Sdk | MIT |
| Microsoft.TestPlatform.TestHost | 17.14.1 | Via Microsoft.NET.Test.Sdk | MIT |
| Microsoft.TestPlatform.ObjectModel | 17.14.1 | Via Microsoft.TestPlatform.TestHost | MIT |
| Newtonsoft.Json | 13.0.3 | Via Microsoft.TestPlatform.TestHost | MIT |
| xunit.analyzers | 1.18.0 | Via xunit | Apache-2.0 |
| xunit.assert | 2.9.3 | Via xunit | Apache-2.0 |
| xunit.core | 2.9.3 | Via xunit | Apache-2.0 |
| xunit.extensibility.core | 2.9.3 | Via xunit.core and xunit.extensibility.execution | Apache-2.0 |
| xunit.extensibility.execution | 2.9.3 | Via xunit.core | Apache-2.0 |
| xunit.abstractions | 2.0.3 | Via xunit.extensibility.core | Apache-2.0. This legacy package uses a license URL. [Upstream license](https://github.com/xunit/abstractions.xunit/blob/main/license.txt) |

CI uses GitHub's checkout, .NET setup and artifact upload actions. They run in the build environment. The application's own repository contains project references and package declarations. Its SDK `.editorconfig` template and adapted `.gitignore` template are covered in the notices.

## Embedded resources

The WPF-UI DLL carries 22 control bitmap resources and two TrueType fonts in its compiled WPF resources. Their SHA-256 digests identify the actual fonts included in the inspected library.

| Resource | SHA-256 |
| --- | --- |
| `resources/fonts/fluentsystemicons-filled.ttf` | `299bbcd4786071a9eb1696129f0b6e148b02548e9318bf0c849f09875d257131` |
| `resources/fonts/fluentsystemicons-regular.ttf` | `4cde6c7c681332455c680cda7e8088c2c7826152b9f0cffb02f5f8773b8986bb` |

The WPF-UI notices also attribute VirtualizingWrapPanel, dotnet/wpf and Microsoft UI XAML. The toolkit's notices cover the upstream contributions named in its package. Project-wide upstream notices can describe components from a broader set of targets or tools. For a different target, runtime patch or dependency version, inspect the new publish graph and its corresponding upstream notices.
