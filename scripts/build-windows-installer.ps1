param(
    [string]$WindowsDirectory = 'artifacts/PC-Telemetry-Windows-x64',
    [string]$Destination = 'artifacts/PC-Telemetry-Windows-Setup.msi'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = (Resolve-Path -LiteralPath (Join-Path $root $WindowsDirectory)).Path
$output = Join-Path $root $Destination
$localWix = Join-Path $root '.tools/wix/wix.exe'
$wix = if (Test-Path -LiteralPath $localWix) { $localWix } else { (Get-Command wix -ErrorAction Stop).Source }
foreach ($required in @('Microsoft.UI.Xaml.dll', 'Collector.pri', 'App.xbf', 'scrcpy/scrcpy.exe')) {
    if (!(Test-Path -LiteralPath (Join-Path $source $required) -PathType Leaf)) {
        throw "Publish the complete WinUI portable folder first. Missing: $required"
    }
}
$fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo("$source/Collector.exe")
$productVersion = $fileVersion.ProductVersion.Split('+')[0].Split('-')[0] + '.' + $fileVersion.FileBuildPart
& $wix build "$root/windows/Installer/Collector.wxs" -arch x64 -d "SourceDir=$source" -d "ProductVersion=$productVersion" -o $output
if ($LASTEXITCODE) { throw 'Windows MSI build failed' }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $output).Hash
"$hash  $([IO.Path]::GetFileName($output))" | Set-Content -LiteralPath "$output.sha256" -Encoding ascii
Write-Output $output
