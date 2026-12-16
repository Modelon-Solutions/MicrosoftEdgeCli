<#
.SYNOPSIS
  Builds signed x64 + arm64 MSIX packages from published binaries and bundles them into an .msixbundle.

.DESCRIPTION
  Expects $PublishRoot\win-x64\edgecli.exe and $PublishRoot\win-arm64\edgecli.exe.
  Signs with the PFX in $CertificateBase64 when given (the manifest publisher is taken from it);
  otherwise creates a self-signed certificate for $Publisher and writes its .cer next to the bundle,
  which users must trust before installing.
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $PublishRoot,
    [Parameter(Mandatory)] [string] $OutDir,
    [string] $Publisher = 'CN=Modelon Solutions',
    [string] $CertificateBase64,
    [string] $CertificatePassword
)

$ErrorActionPreference = 'Stop'
$msixVersion = "$Version.0"
$here = $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) "edgecli-msix-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force $OutDir, $work | Out-Null

# --- Windows SDK tools ----------------------------------------------------------------------
$sdkBin = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*" -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'x64\makeappx.exe') } |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1
if (-not $sdkBin) { throw 'Windows SDK (makeappx.exe) not found.' }
$makeappx = Join-Path $sdkBin.FullName 'x64\makeappx.exe'
$signtool = Join-Path $sdkBin.FullName 'x64\signtool.exe'
Write-Host "Using Windows SDK $($sdkBin.Name)"

function Invoke-Tool([string] $exe, [string[]] $arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $exe -Leaf) failed with exit code $LASTEXITCODE" }
}

# --- signing certificate --------------------------------------------------------------------
$pfxPath = Join-Path $work 'signing.pfx'
$timestamp = $true
if ($CertificateBase64) {
    [IO.File]::WriteAllBytes($pfxPath, [Convert]::FromBase64String($CertificateBase64))
    $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($pfxPath, $CertificatePassword)
    $Publisher = $cert.Subject
    Write-Host "Signing with provided certificate: $Publisher"
}
else {
    Write-Host "No certificate provided; creating a self-signed certificate for '$Publisher'."
    $timestamp = $false
    $CertificatePassword = [guid]::NewGuid().ToString()
    $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature `
        -FriendlyName 'edgecli MSIX signing' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $secure = ConvertTo-SecureString $CertificatePassword -AsPlainText -Force
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $secure | Out-Null
    Export-Certificate -Cert $cert -FilePath (Join-Path $OutDir 'edgecli-signing.cer') | Out-Null
}

function Invoke-Sign([string] $file) {
    $signArgs = @('sign', '/fd', 'SHA256', '/f', $pfxPath, '/p', $CertificatePassword)
    if ($timestamp) { $signArgs += @('/tr', 'http://timestamp.digicert.com', '/td', 'SHA256') }
    Invoke-Tool $signtool ($signArgs + $file)
}

# --- per-architecture packages ----------------------------------------------------------------
$escapedPublisher = [Security.SecurityElement]::Escape($Publisher)
$template = Get-Content (Join-Path $here 'msix\AppxManifest.xml') -Raw
$packagesDir = Join-Path $work 'packages'
New-Item -ItemType Directory -Force $packagesDir | Out-Null

try {
    foreach ($arch in 'x64', 'arm64') {
        $exe = Join-Path $PublishRoot "win-$arch\edgecli.exe"
        if (-not (Test-Path $exe)) { throw "Missing $exe" }

        $layout = Join-Path $work "layout-$arch"
        New-Item -ItemType Directory -Force $layout | Out-Null
        Copy-Item $exe $layout
        Copy-Item (Join-Path $here 'msix\Assets') $layout -Recurse

        $template.Replace('{{VERSION}}', $msixVersion).Replace('{{ARCH}}', $arch).Replace('{{PUBLISHER}}', $escapedPublisher) |
            Set-Content (Join-Path $layout 'AppxManifest.xml') -Encoding utf8

        $package = Join-Path $packagesDir "edgecli_${Version}_$arch.msix"
        Invoke-Tool $makeappx @('pack', '/d', $layout, '/p', $package, '/o')
        Invoke-Sign $package
    }

    $bundle = Join-Path $OutDir "edgecli_$Version.msixbundle"
    Invoke-Tool $makeappx @('bundle', '/d', $packagesDir, '/p', $bundle, '/bv', $msixVersion, '/o')
    Invoke-Sign $bundle
    Write-Host "Created $bundle"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $CertificateBase64 -and $cert) { Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue }
}
