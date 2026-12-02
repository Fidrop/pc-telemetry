param([Parameter(Mandatory)][string]$WindowsFolder)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$asset = 'scrcpy-win64-v5.0.1'
$sha256 = 'B12A2C4EE8BE317422451FC7DCF8EE20A71B5EA7EF9AD73DDD825A25316227A5'
$tools = Join-Path $root '.tools'
New-Item -ItemType Directory -Force $tools | Out-Null
$archive = Join-Path $tools "$asset.zip"
if (!(Test-Path -LiteralPath $archive)) {
    $download = "$archive.download"
    $proxy = Get-ItemProperty 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Internet Settings' -ErrorAction SilentlyContinue
    $web = @{ Uri = "https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/$asset.zip"; OutFile = $download }
    if ($proxy.ProxyEnable -eq 1 -and $proxy.ProxyServer -match '^[^;=]+:\d+$') { $web.Proxy = "http://$($proxy.ProxyServer)" }
    Invoke-WebRequest @web
    if ((Get-FileHash -LiteralPath $download).Hash -ne $sha256) { throw 'scrcpy download SHA-256 mismatch' }
    Move-Item -LiteralPath $download -Destination $archive
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $sha256) { throw 'scrcpy archive SHA-256 mismatch' }
$staging = Join-Path $tools $asset
if (!(Test-Path -LiteralPath "$staging/scrcpy.exe")) {
    Expand-Archive -LiteralPath $archive -DestinationPath $tools -Force
}
$destination = Join-Path $WindowsFolder 'scrcpy'
New-Item -ItemType Directory -Force $destination | Out-Null
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($entry in $zip.Entries) {
        if (!$entry.Name) { continue }
        $file = Join-Path $staging $entry.Name
        $stream = $entry.Open()
        try { $expected = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ((Get-FileHash -LiteralPath $file).Hash -ne $expected) { throw "Bundled scrcpy file differs from upstream: $($entry.Name)" }
        Copy-Item -LiteralPath $file -Destination $destination
    }
}
finally { $zip.Dispose() }
Copy-Item -LiteralPath "$root/docs/licenses/scrcpy-notice.txt" -Destination $destination
