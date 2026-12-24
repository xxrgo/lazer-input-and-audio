# Build a Windows playtest ZIP. The installed client supplies third-party DLLs and game resources.
[CmdletBinding()]
param([string] $Output = (Join-Path $PSScriptRoot '..\artifacts\playtest'))

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $Output 'publish'
$package = Join-Path $Output 'package'
$archive = Join-Path $Output 'InputAudio-win-x64.zip'

if (Test-Path -LiteralPath $Output) {
    throw "Use a new output directory. $Output already exists."
}

# The compiler maps source paths, but Sentry also writes ProjectDir directly to assembly metadata.
# Use fresh intermediates so the package cannot reuse metadata from a local development build.
dotnet publish (Join-Path $root 'osu.Desktop\osu.Desktop.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishProfile=InputAudio -p:DebugType=none -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true `
    "-p:PathMap=$root\=/_/" -p:ProjectDir=/_/ --artifacts-path (Join-Path $Output 'build') -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
$runtime = Get-Content -LiteralPath (Join-Path $publish 'InputAudio.runtimeconfig.json') -Raw | ConvertFrom-Json
if ($runtime.runtimeOptions.configProperties.'InputAudio.ManualUpdates' -ne $true) {
    throw 'Expected the manually updated playtest profile.'
}

# Keep the package list explicit. In particular, osu.Game.Resources.dll contains separately licensed fonts.
$files = @(
    'InputAudio.exe', 'InputAudio.dll', 'InputAudio.deps.json', 'InputAudio.runtimeconfig.json',
    'osu.Framework.dll', 'osu.Framework.dll.config', 'osu.Game.dll', 'osu.Game.Tournament.dll',
    'osu.Game.Rulesets.Catch.dll', 'osu.Game.Rulesets.Mania.dll', 'osu.Game.Rulesets.Osu.dll', 'osu.Game.Rulesets.Taiko.dll'
)
$notices = Join-Path $package 'Licences'
New-Item -ItemType Directory -Path $notices | Out-Null
foreach ($file in $files) {
    Copy-Item -LiteralPath (Join-Path $publish $file) -Destination $package
}

$prefix = (Get-Item -LiteralPath $publish).FullName + '\'
$dependencies = Get-ChildItem -LiteralPath $publish -Recurse -File -Filter '*.dll' | ForEach-Object {
    $relative = $_.FullName.Substring($prefix.Length)
    if ($relative -notin $files) {
        if ($relative -notmatch '^([A-Za-z0-9-]+\\)?[A-Za-z0-9._-]+\.dll$') {
            throw "Unexpected library name $relative"
        }
        $relative
    }
}
$dependencies | Sort-Object | Set-Content -LiteralPath (Join-Path $package 'dependencies.txt') -Encoding ASCII
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Prepare.cmd') -Destination $package
Copy-Item -LiteralPath (Join-Path $root 'PLAYTEST.md') -Destination (Join-Path $package 'Readme.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Credits.txt') -Destination $notices
Copy-Item -LiteralPath (Join-Path $root 'LICENCE') -Destination (Join-Path $notices 'game.txt')
Copy-Item -LiteralPath (Join-Path $root 'osu-framework\LICENCE') -Destination (Join-Path $notices 'framework.txt')
Copy-Item -LiteralPath (Join-Path $root 'osu-framework\osu.Framework\Resources\Fonts\Roboto\LICENSE.txt') -Destination (Join-Path $notices 'Roboto.txt')

$dotnet = Split-Path -Parent (Get-Command dotnet.exe).Source
Copy-Item -LiteralPath (Join-Path $dotnet 'LICENSE.txt') -Destination (Join-Path $notices 'dotnet.txt')
Copy-Item -LiteralPath (Join-Path $dotnet 'ThirdPartyNotices.txt') -Destination $notices

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($package, $archive)
Get-FileHash -Algorithm SHA256 -LiteralPath $archive
