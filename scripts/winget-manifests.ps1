<#
.SYNOPSIS
    Writes the winget manifests for a release, in the folder layout winget-pkgs uses.

.DESCRIPTION
    Installs the self-contained zip as a portable app (a "windowscatter" command
    and a Start menu-free exe under winget's packages folder). The hash comes from
    -ZipPath, or from the zip on the GitHub release if it's left out.

    Check the result with:  winget validate --manifest <folder>
    Try it locally with:    winget install --manifest <folder>
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$ZipPath,
    [string]$ReleaseDate = (Get-Date -Format 'yyyy-MM-dd')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$id = 'miguelo96.WindowScatter'
$repo = 'https://github.com/miguelo96/WindowScatter'
$tag = "v$Version"
$url = "$repo/releases/download/$tag/WindowScatter-$tag.zip"

if (-not $ZipPath) {
    $ZipPath = Join-Path ([IO.Path]::GetTempPath()) "WindowScatter-$tag.zip"
    Invoke-WebRequest $url -OutFile $ZipPath -UseBasicParsing
}
$sha = (Get-FileHash $ZipPath -Algorithm SHA256).Hash

$dir = Join-Path $root "packaging/winget/manifests/m/miguelo96/WindowScatter/$Version"
New-Item -ItemType Directory -Force $dir | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding $false
$header = '# yaml-language-server: $schema=https://aka.ms/winget-manifest.{0}.1.28.0.schema.json'

function Write-Manifest([string]$file, [string]$kind, [string]$body) {
    $text = ($header -f $kind) + "`n`n" + $body.Trim() + "`nManifestType: $kind`nManifestVersion: 1.28.0`n"
    [IO.File]::WriteAllText((Join-Path $dir $file), $text.Replace("`r`n", "`n"), $utf8)
}

Write-Manifest "$id.yaml" 'version' @"
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
"@

Write-Manifest "$id.installer.yaml" 'installer' @"
PackageIdentifier: $id
PackageVersion: $Version
InstallerType: zip
NestedInstallerType: portable
NestedInstallerFiles:
- RelativeFilePath: WindowScatter.exe
  PortableCommandAlias: windowscatter
ReleaseDate: $ReleaseDate
Installers:
- Architecture: x64
  InstallerUrl: $url
  InstallerSha256: $sha
"@

Write-Manifest "$id.locale.en-US.yaml" 'defaultLocale' @"
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: miguelo96
PublisherUrl: https://github.com/miguelo96
PublisherSupportUrl: $repo/issues
PackageName: WindowScatter
PackageUrl: $repo
License: MIT
LicenseUrl: $repo/blob/main/LICENSE
ShortDescription: A Mission Control / Exposé style window overview for Windows.
Description: |-
  Press a shortcut or push the mouse into a screen corner and every open window
  spreads out as a live thumbnail. Click one to switch to it, type to filter, or
  close windows right from the overview. Runs in the notification area.
Moniker: windowscatter
Tags:
- expose
- mission-control
- overview
- productivity
- task-switcher
- window-manager
ReleaseNotesUrl: $repo/releases/tag/$tag
"@

Write-Host "Wrote $dir"
