[CmdletBinding()]
param(
    [string]$Executable = 'artifacts/publish/MEPION.DevMonitor.exe',
    [string]$OutputDirectory = 'artifacts/release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$exe = Get-Item -LiteralPath $Executable
$version = $exe.VersionInfo.ProductVersion.Split('+')[0]
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a semantic version in the Windows executable.' }
$files = [ordered]@{'MEPION.DevMonitor.exe' = $exe.FullName}
$required = @(
    'LICENSE', 'THIRD-PARTY-NOTICES.md', 'docs/release/DEPENDENCIES.md', 'docs/release/v0.1.0.md',
    'docs/release/notices/communitytoolkit-mvvm-LICENSE.md',
    'docs/release/notices/communitytoolkit-mvvm-ThirdPartyNotices.txt',
    'docs/release/notices/dotnet-runtime-LICENSE.txt',
    'docs/release/notices/dotnet-runtime-THIRD-PARTY-NOTICES.txt',
    'docs/release/notices/dotnet-sdk-template-LICENSE.txt',
    'docs/release/notices/dotnet-windowsdesktop-LICENSE.txt',
    'docs/release/notices/dotnet-winforms-THIRD-PARTY-NOTICES.txt',
    'docs/release/notices/dotnet-wpf-THIRD-PARTY-NOTICES.txt',
    'docs/release/notices/wpf-ui-LICENSE.md',
    'docs/release/notices/wpf-ui-ThirdPartyNotices.txt'
)

foreach ($name in $required) {
    $file = Get-Item -LiteralPath (Join-Path $root $name)
    if ($file.Length -eq 0) { throw "Required document is empty: $name" }
    $files[$name] = $file.FullName
}

$out = [IO.Directory]::CreateDirectory($OutputDirectory)
$zipName = "MEPION.DevMonitor-v$version-win-x64.zip"
$zip = Join-Path $out.FullName $zipName
$temp = Join-Path $out.FullName ([Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $archive = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $files.Keys) {
            $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $inputFile = [IO.File]::OpenRead($files[$name])
            try {
                $destination = $entry.Open()
                try { $inputFile.CopyTo($destination) } finally { $destination.Dispose() }
            } finally { $inputFile.Dispose() }
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($temp, $zip, $true)
} finally {
    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
}
@(
    ((Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant() + '  ' + $zipName)
    ((Get-FileHash -LiteralPath $exe.FullName).Hash.ToLowerInvariant() + '  MEPION.DevMonitor.exe')
) | Set-Content -LiteralPath (Join-Path $out.FullName 'SHA256SUMS.txt') -Encoding ascii
