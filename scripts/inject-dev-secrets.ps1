param(
    [Parameter(Mandatory = $true)][string]$RepoRoot,
    [Parameter(Mandatory = $true)][string]$KeyFile,
    [Parameter(Mandatory = $true)][string]$OutputDatPath
)

$ErrorActionPreference = "Stop"

function Resolve-MainRepoRoot([string]$Dir) {
    $dotGit = Join-Path $Dir ".git"
    if (Test-Path $dotGit -PathType Leaf) {
        $line = (Get-Content $dotGit -TotalCount 1).Trim()
        if ($line -match '^gitdir:\s*(.+)$') {
            $gitDir = $Matches[1].Trim()
            if (-not [System.IO.Path]::IsPathRooted($gitDir)) {
                $gitDir = [System.IO.Path]::GetFullPath((Join-Path $Dir $gitDir))
            }
            $wtParent = Split-Path $gitDir -Parent
            if ($wtParent -and (Split-Path $wtParent -Leaf) -ieq "worktrees") {
                $commonGit = Split-Path $wtParent -Parent
                if ($commonGit -and (Split-Path $commonGit -Leaf) -ieq ".git") {
                    return Split-Path $commonGit -Parent
                }
            }
        }
    }
    return $null
}

$searchDirs = @($RepoRoot)
$mainRoot = Resolve-MainRepoRoot $RepoRoot
if ($mainRoot -and ($mainRoot -notin $searchDirs)) {
    $searchDirs += $mainRoot
}

$resolvedApiKey = $env:BLUESTAR_DEPOTBOX_API_KEY
if ([string]::IsNullOrWhiteSpace($resolvedApiKey)) { $resolvedApiKey = $env:DEPOTBOX_API_KEY }

$modKeys = [ordered]@{
    curseForge = $null
    nexusMods = $null
    modIo = $null
    thunderstore = $null
    modIoApiUrl = $null
}

foreach ($dir in $searchDirs) {
    if ([string]::IsNullOrWhiteSpace($resolvedApiKey)) {
        $depotJson = Join-Path $dir "depotkey.json"
        if (Test-Path $depotJson) {
            try {
                $parsed = Get-Content $depotJson -Raw | ConvertFrom-Json
                $k = if ($parsed.DepotBox) { $parsed.DepotBox } else { $parsed.defaultApiKey }
                if ($k -and $k.Trim() -and $k.Trim() -ne "YOUR-API-KEY") { $resolvedApiKey = $k.Trim() }
            } catch { }
        }
    }
    if ([string]::IsNullOrWhiteSpace($resolvedApiKey)) {
        $depotKeyFile = Join-Path $dir "depotbox.key"
        if (Test-Path $depotKeyFile) {
            $k = (Get-Content $depotKeyFile -Raw).Trim()
            if ($k -and $k -ne "YOUR-API-KEY") { $resolvedApiKey = $k }
        }
    }

    $modKeysPath = Join-Path $dir "modkeys.json"
    if (Test-Path $modKeysPath) {
        try {
            $parsedMods = Get-Content $modKeysPath -Raw | ConvertFrom-Json
            foreach ($name in @("curseForge", "nexusMods", "modIo", "thunderstore", "modIoApiUrl")) {
                if ([string]::IsNullOrWhiteSpace($modKeys[$name])) {
                    $v = $parsedMods.$name
                    if ($v -and $v.Trim() -and $v.Trim() -ne "YOUR-API-KEY") { $modKeys[$name] = $v.Trim() }
                }
            }
        } catch { }
    }
}

$hasAnySecret = (-not [string]::IsNullOrWhiteSpace($resolvedApiKey)) -or
    ($modKeys.Values | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)

if (-not $hasAnySecret) {
    exit 0
}

$keyBytes = $null
if (Test-Path $KeyFile) {
    try {
        $candidate = [Convert]::FromBase64String((Get-Content $KeyFile -Raw).Trim())
        if ($candidate.Length -eq 64) { $keyBytes = $candidate }
    } catch { }
}
if (-not $keyBytes) {
    $keyBytes = New-Object byte[] 64
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($keyBytes)
    $keyDir = Split-Path $KeyFile -Parent
    if ($keyDir -and -not (Test-Path $keyDir)) { New-Item -ItemType Directory -Path $keyDir -Force | Out-Null }
    [System.IO.File]::WriteAllText($KeyFile, [Convert]::ToBase64String($keyBytes))
}

$payloadObj = [ordered]@{
    defaultApiKey = if ($resolvedApiKey) { $resolvedApiKey.Trim() } else { $null }
    curseForge = $modKeys["curseForge"]
    nexusMods = $modKeys["nexusMods"]
    modIo = $modKeys["modIo"]
    thunderstore = $modKeys["thunderstore"]
    modIoApiUrl = $modKeys["modIoApiUrl"]
}
$json = $payloadObj | ConvertTo-Json -Compress

$aes = [System.Security.Cryptography.Aes]::Create()
try {
    $aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
    $aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
    $aes.Key = [byte[]]$keyBytes[0..31]
    $aes.GenerateIV()
    $plain = [System.Text.Encoding]::UTF8.GetBytes($json)
    $cipher = $aes.CreateEncryptor().TransformFinalBlock($plain, 0, $plain.Length)
    $signed = [byte[]]($aes.IV + $cipher)
    $hmac = New-Object System.Security.Cryptography.HMACSHA256 -ArgumentList (,[byte[]]$keyBytes[32..63])
    try { $mac = $hmac.ComputeHash($signed) } finally { $hmac.Dispose() }
    $outDir = Split-Path $OutputDatPath -Parent
    if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
    [System.IO.File]::WriteAllText($OutputDatPath, [Convert]::ToBase64String([byte[]]($signed + $mac)))
} finally {
    $aes.Dispose()
}
