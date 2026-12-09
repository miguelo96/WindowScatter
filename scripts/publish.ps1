<#
.SYNOPSIS
    Builds the two release zips and the winget manifests for one version.

.DESCRIPTION
    - WindowScatter-v<Version>.zip: self-contained single exe (~65 MB), runs anywhere.
    - WindowScatter-v<Version>-framework-dependent.zip: single exe of a few hundred KB
      that needs the .NET 10 Desktop Runtime (Windows offers the download if it's missing).
    - packaging/winget/manifests/...: manifests for winget-pkgs, pointing at the
      self-contained zip on the GitHub release for v<Version>.

    Upload both zips to the release before submitting the manifests.

.EXAMPLE
    ./scripts/publish.ps1                 # version from src/WindowScatter/WindowScatter.csproj
    ./scripts/publish.ps1 -Version 3.2.0
#>
param(
    [string]$Version,
    [string]$OutDir
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/WindowScatter/WindowScatter.csproj'

if (-not $Version) {
    $Version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) { throw 'No <Version> in src/WindowScatter/WindowScatter.csproj; pass -Version.' }
}
if (-not $OutDir) { $OutDir = Join-Path $root 'artifacts' }
$tag = "v$Version"
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Publish-Zip([string]$name, [string[]]$extra) {
    $dir = Join-Path $OutDir "publish-$name"
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    & dotnet publish $project -c Release -r win-x64 -p:PublishSingleFile=true "-p:Version=$Version" -o $dir @extra | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish ($name) failed" }

    $zip = Join-Path $OutDir $(if ($name -eq 'full') { "WindowScatter-$tag.zip" } else { "WindowScatter-$tag-$name.zip" })
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Compress-Archive -Path (Join-Path $dir 'WindowScatter.exe') -DestinationPath $zip
    Remove-Item -Recurse -Force $dir
    $zip
}

$full = Publish-Zip 'full' @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
$small = Publish-Zip 'framework-dependent' @('--self-contained', 'false')

& (Join-Path $PSScriptRoot 'winget-manifests.ps1') -Version $Version -ZipPath $full

Write-Host ''
foreach ($z in $full, $small) {
    $item = Get-Item $z
    Write-Host ('{0,-48} {1,8:N1} MB  {2}' -f $item.Name, ($item.Length / 1MB), (Get-FileHash $z -Algorithm SHA256).Hash)
}
