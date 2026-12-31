<#
.SYNOPSIS
  Vendor the pinned WebView2 SDK header + loader and verify-build the
  Windows webview shim (via N).

.DESCRIPTION
  Extracts Microsoft.Web.WebView2 (pinned 1.0.2903.40) into
  blood/native/webview/vendor/ (gitignored: the header and
  WebView2Loader.dll are never committed) and, when cl.exe is on PATH,
  compiles blood/native/webview/bs_webview_windows.c to
  blood/native/windows-<arch>/bs_webview_windows.obj (per-target
  layout) as verification. The Blood build compiles the .c source
  itself; packaging copies WebView2Loader.dll next to the exe. If the
  package ships a LICENSE* file at its root, it is vendored to
  vendor/LICENSE-WebView2Loader.txt so packaging can ship the full
  BSD-3-Clause text (otherwise only the notice in
  blood/tools/licenses/WebView2Loader-NOTICE.md travels). See
  docs/WEBVIEW2_BRIDGE.md.

  The .nupkg comes from -WebView2NupkgPath / $env:WEBVIEW2_NUPKG, or
  is downloaded from nuget.org only when -Download is passed. No hash
  is pinned in this script (none was verified when it was written):
  the SHA256 of whatever package is used is always printed, and
  -ExpectedSha256 turns that into a hard check once a known-good hash
  has been recorded.

.EXAMPLE
  blood/tools/build-webview-native.ps1 -Download
  blood/tools/build-webview-native.ps1 -WebView2NupkgPath C:\pkgs\microsoft.web.webview2.1.0.2903.40.nupkg -ExpectedSha256 <hash>
#>
[CmdletBinding()]
param(
    [string]$WebView2NupkgPath = $env:WEBVIEW2_NUPKG,
    [string]$WebView2Version = '1.0.2903.40',
    [ValidateSet('x64', 'arm64', 'x86')]
    [string]$Arch = 'x64',
    [switch]$Download,
    [string]$ExpectedSha256 = ''
)

$ErrorActionPreference = 'Stop'

$BloodDir = Split-Path -Parent $PSScriptRoot
$WebviewDir = Join-Path $BloodDir 'native\webview'
$VendorDir = Join-Path $WebviewDir 'vendor'
$Source = Join-Path $WebviewDir 'bs_webview_windows.c'
$ObjectDir = Join-Path $BloodDir "native\windows-$Arch"
$Object = Join-Path $ObjectDir 'bs_webview_windows.obj'

New-Item -ItemType Directory -Force -Path $VendorDir | Out-Null

if (-not $WebView2NupkgPath) {
    if (-not $Download) {
        throw "No WebView2 package given. Pass -WebView2NupkgPath <path>, set WEBVIEW2_NUPKG, or pass -Download to fetch Microsoft.Web.WebView2 $WebView2Version from nuget.org."
    }
    $cache = Join-Path $VendorDir 'cache'
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    $WebView2NupkgPath = Join-Path $cache "microsoft.web.webview2.$WebView2Version.nupkg"
    if (-not (Test-Path $WebView2NupkgPath)) {
        $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$WebView2Version/microsoft.web.webview2.$WebView2Version.nupkg"
        Write-Host "downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $WebView2NupkgPath
    }
}
if (-not (Test-Path $WebView2NupkgPath)) {
    throw "WebView2 package not found: $WebView2NupkgPath"
}

$hash = (Get-FileHash -Algorithm SHA256 -Path $WebView2NupkgPath).Hash.ToLowerInvariant()
Write-Host "Microsoft.Web.WebView2 package: $WebView2NupkgPath"
Write-Host "SHA256: $hash"
if ($ExpectedSha256) {
    if ($hash -ne $ExpectedSha256.ToLowerInvariant()) {
        throw "SHA256 mismatch: expected $ExpectedSha256, got $hash"
    }
    Write-Host 'SHA256 matches -ExpectedSha256.'
} else {
    Write-Warning 'No -ExpectedSha256 given and none is pinned in this script; record the hash above once verified and pass it on future runs.'
}

$extractDir = Join-Path $VendorDir "Microsoft.Web.WebView2.$WebView2Version"
if (Test-Path $extractDir) { Remove-Item -Recurse -Force $extractDir }
New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
# .nupkg is a zip; Expand-Archive wants a .zip extension.
$zipCopy = Join-Path $VendorDir 'package.zip'
Copy-Item -Force $WebView2NupkgPath $zipCopy
Expand-Archive -Force -Path $zipCopy -DestinationPath $extractDir
Remove-Item -Force $zipCopy

$header = Join-Path $extractDir 'build\native\include\WebView2.h'
$loader = Join-Path $extractDir "build\native\$Arch\WebView2Loader.dll"
if (-not (Test-Path $header)) { throw "WebView2.h not found in package at $header" }
if (-not (Test-Path $loader)) { throw "WebView2Loader.dll ($Arch) not found in package at $loader" }

$includeDir = Join-Path $VendorDir 'include'
$archDir = Join-Path $VendorDir $Arch
New-Item -ItemType Directory -Force -Path $includeDir, $archDir | Out-Null
Copy-Item -Force $header (Join-Path $includeDir 'WebView2.h')
Copy-Item -Force $loader (Join-Path $archDir 'WebView2Loader.dll')
Write-Host "vendored header -> $includeDir\WebView2.h"
Write-Host "vendored loader -> $archDir\WebView2Loader.dll (packaging copies it next to the exe; never commit it)"

# Full BSD-3-Clause text for packaging, if the package ships one. Never
# fabricate it: without a LICENSE* in the package, only the reference
# notice in blood/tools/licenses/ travels (documented gap).
$licenseFile = Get-ChildItem -Path $extractDir -File |
    Where-Object { $_.Name -like 'LICENSE*' } | Select-Object -First 1
if ($licenseFile) {
    Copy-Item -Force $licenseFile.FullName (Join-Path $VendorDir 'LICENSE-WebView2Loader.txt')
    Write-Host "vendored license -> $VendorDir\LICENSE-WebView2Loader.txt (from $($licenseFile.Name) in package)"
} else {
    Write-Warning 'No LICENSE* file at package root; packaging will ship only the BSD-3-Clause reference notice (blood/tools/licenses/WebView2Loader-NOTICE.md).'
}

$cl = Get-Command cl.exe -ErrorAction SilentlyContinue
if (-not $cl) {
    Write-Warning 'cl.exe not on PATH (run from a VS Developer prompt); skipping verification compile. Vendor step is done.'
    return
}
New-Item -ItemType Directory -Force -Path $ObjectDir | Out-Null
Write-Host "compiling $Source with cl /std:c11 ..."
& cl.exe /nologo /std:c11 /W4 /c "/I$includeDir" $Source "/Fo:$Object"
if ($LASTEXITCODE -ne 0) { throw "cl.exe failed with exit code $LASTEXITCODE" }
Write-Host "compiled REAL WebView2 backend -> $Object"
Write-Host 'link libs for package.blood: ole32 uuid user32 (loader DLL is loaded at runtime, not linked)'
