# Makes release\WiiU-Unity-Tools-<version>-win-x64.zip: one self-contained exe, the README, the license and docs.
# The version is <Version> in App\WiiUUnityTools.csproj.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'App\WiiUUnityTools.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project" }

$out = Join-Path $root 'release'
$publish = Join-Path $out "publish-$version"
$zip = Join-Path $out "WiiU-Unity-Tools-$version-win-x64.zip"
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }

# App\NuGet.Config clears all package sources (the app has no packages), but a self-contained
# publish needs the .NET runtime packs, so nuget.org is given here for them.
dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish `
    --source https://api.nuget.org/v3/index.json `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') $publish
Copy-Item -Recurse (Join-Path $root 'docs') (Join-Path $publish 'docs')
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
Write-Host "Made $zip"
