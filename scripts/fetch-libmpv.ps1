$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$OutDir = Join-Path $RepoRoot 'third_party\libmpv'
$TargetDll = Join-Path $OutDir 'libmpv-2.dll'

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

Write-Host "Querying latest shinchiro/mpv-winbuild-cmake release..."
$release = Invoke-RestMethod -Uri 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest' -Headers @{ 'User-Agent' = 'BiliVision-Fetch' }

$asset = $release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-\d{8}-git-.*\.7z$' } | Select-Object -First 1
if (-not $asset) {
    $asset = $release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-v3-.*\.7z$' } | Select-Object -First 1
}
if (-not $asset) {
    throw "Could not find mpv-dev-x86_64*.7z asset in latest release $($release.tag_name)"
}

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("bilivision-libmpv-" + [System.Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
try {
    $archivePath = Join-Path $tmpDir $asset.name
    Write-Host "Downloading $($asset.name) ($([math]::Round($asset.size / 1MB, 1)) MB)..."
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $archivePath -UseBasicParsing

    Write-Host "Extracting libmpv-2.dll using Windows tar.exe..."
    Push-Location $tmpDir
    try {
        & tar.exe -xf $archivePath libmpv-2.dll
        if ($LASTEXITCODE -ne 0) {
            throw "tar.exe failed with exit code $LASTEXITCODE"
        }
    } finally {
        Pop-Location
    }

    $extracted = Get-ChildItem -Path $tmpDir -Filter 'libmpv-2.dll' -Recurse | Select-Object -First 1
    if (-not $extracted) {
        throw "libmpv-2.dll not found inside archive"
    }

    Copy-Item -Path $extracted.FullName -Destination $TargetDll -Force
    Set-Content -Path (Join-Path $OutDir 'VERSION.txt') -Value "$($release.tag_name)`n$($asset.name)" -Encoding UTF8
    $sizeMb = [math]::Round((Get-Item $TargetDll).Length / 1MB, 2)
    Write-Host "Successfully installed $TargetDll ($sizeMb MB)"
} finally {
    Remove-Item -Path $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}
