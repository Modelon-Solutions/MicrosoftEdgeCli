<#
.SYNOPSIS
  Fills the winget manifest templates for a release (portable zip installers for x64 and arm64).

.OUTPUTS
  $OutDir\manifests\m\ModelonSolutions\EdgeCli\<version>\*.yaml, laid out as in microsoft/winget-pkgs.
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $RepoUrl,
    [Parameter(Mandatory)] [string] $X64Zip,
    [Parameter(Mandatory)] [string] $Arm64Zip,
    [Parameter(Mandatory)] [string] $OutDir
)

$ErrorActionPreference = 'Stop'
$downloadBase = "$RepoUrl/releases/download/v$Version"
$values = @{
    '{{VERSION}}'      = $Version
    '{{REPO_URL}}'     = $RepoUrl
    '{{X64_URL}}'      = "$downloadBase/$(Split-Path $X64Zip -Leaf)"
    '{{X64_SHA256}}'   = (Get-FileHash $X64Zip -Algorithm SHA256).Hash
    '{{ARM64_URL}}'    = "$downloadBase/$(Split-Path $Arm64Zip -Leaf)"
    '{{ARM64_SHA256}}' = (Get-FileHash $Arm64Zip -Algorithm SHA256).Hash
}

$target = Join-Path $OutDir "manifests\m\ModelonSolutions\EdgeCli\$Version"
New-Item -ItemType Directory -Force $target | Out-Null

foreach ($template in Get-ChildItem (Join-Path $PSScriptRoot 'winget') -Filter '*.yaml') {
    $content = Get-Content $template.FullName -Raw
    foreach ($key in $values.Keys) { $content = $content.Replace($key, $values[$key]) }
    $content = ($content -split "`n" | Where-Object { $_ -notmatch '^# Template filled in' }) -join "`n"
    Set-Content (Join-Path $target $template.Name) $content -Encoding utf8NoBOM -NoNewline
}

Write-Host "winget manifests written to $target"
