param([string]$WindowsDirectory = 'artifacts/PC-Telemetry-Windows-x64',
    [ValidateSet('Debug', 'Release')][string]$AndroidConfiguration = 'Debug')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path $PSScriptRoot -Parent
$windowsPath = Join-Path $root $WindowsDirectory
$variant = $AndroidConfiguration.ToLowerInvariant()
$apk = Join-Path $root "android/app/build/outputs/apk/$variant/app-$variant.apk"
if (!(Test-Path "$windowsPath/Collector.exe") -or !(Test-Path $apk)) { throw 'Build Windows portable and the selected Android configuration first' }
$sensorVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo("$windowsPath/LibreHardwareMonitorLib.dll").FileVersion
$windowsVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo("$windowsPath/Collector.dll").ProductVersion.Split('+')[0]
if ($sensorVersion -ne '0.9.6.0' -or @(Get-ChildItem -LiteralPath $windowsPath -Recurse -Filter '*.sys').Count -gt 0) {
    throw 'Refusing an outdated or mixed Windows folder. Publish the fixed sensor dependency into a fresh directory first.'
}
$androidVersion = [regex]::Match([IO.File]::ReadAllText("$root/android/app/build.gradle.kts"),
    'versionName\s*=\s*"([^"]+)"').Groups[1].Value
if ($androidVersion -notmatch '^[a-zA-Z0-9.-]+$') { throw 'Cannot read safe Android version name' }
& "$PSScriptRoot/collect-notices.ps1" -AndroidConfiguration $AndroidConfiguration
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$folder = Join-Path $root "artifacts/PC-Telemetry-$androidVersion-$stamp"
New-Item -ItemType Directory -Path $folder | Out-Null
Copy-Item -LiteralPath $windowsPath -Destination "$folder/Windows-x64" -Recurse
Copy-Item "$root/docs/user-guide.md" "$folder/Windows-x64/使用说明.md"
Copy-Item "$root/docs/known-issues.md" "$folder/Windows-x64/已知问题.md"
Copy-Item -LiteralPath $apk -Destination "$folder/PC-Telemetry-$androidVersion-$variant.apk"
Copy-Item "$root/artifacts/notices" "$folder/notices" -Recurse
Copy-Item "$root/docs/user-guide.md" "$folder/使用说明.md"
Copy-Item "$root/docs/known-issues.md" "$folder/已知问题.md"
Copy-Item "$root/docs/stage-6-report.md" "$folder/验证报告.md"
if (Test-Path "$root/docs/visual-revision-report.md") {
    Copy-Item "$root/docs/visual-revision-report.md" "$folder/界面更新说明.md"
}
if (Test-Path "$root/docs/clock-battery-report.md") {
    Copy-Item "$root/docs/clock-battery-report.md" "$folder/时间与电量更新说明.md"
}
if (Test-Path "$root/docs/sport-battery-bar-report.md") {
    Copy-Item "$root/docs/sport-battery-bar-report.md" "$folder/SPORT电量灯条说明.md"
}
if (Test-Path "$root/docs/engine-control-report.md") {
    Copy-Item "$root/docs/engine-control-report.md" "$folder/SPORT引擎控制说明.md"
}
if (Test-Path "$root/docs/microphone-report.md") {
    Copy-Item "$root/docs/microphone-report.md" "$folder/拾音条与灵敏度说明.md"
}
foreach ($report in @('windows-security-report.md', 'paired-devices-report.md', 'driver-setup-report.md', 'ui-polish-report.md', 'release-1.0.0.md', "release-$androidVersion.md")) {
    if (Test-Path "$root/docs/$report") { Copy-Item "$root/docs/$report" "$folder/$report" }
}
if (Test-Path "$root/docs/ui-polish-report.md") {
    New-Item -ItemType Directory -Force "$folder/qa", "$folder/design_ref" | Out-Null
    foreach ($name in @('ui-polish', 'ui-polish-microphone', 'release-1-0-0', 'release-1-0-0-microphone')) {
        if (Test-Path "$root/docs/qa/$name") { Copy-Item "$root/docs/qa/$name" "$folder/qa/$name" -Recurse }
    }
    Copy-Item "$root/design_ref/ui-polish-approved-20261117.png" "$folder/design_ref/"
    foreach ($evidence in Get-ChildItem "$root/docs/ui-polish-*" -File | Where-Object { $_.Extension -in '.txt', '.json' }) {
        Copy-Item -LiteralPath $evidence.FullName -Destination $folder
    }
    $reportPath = "$folder/ui-polish-report.md"
    [IO.File]::WriteAllText($reportPath, [IO.File]::ReadAllText($reportPath).Replace('../design_ref/', 'design_ref/'))
}
foreach ($evidence in Get-ChildItem "$root/docs/release-1.0.0-*" -File | Where-Object { $_.Extension -in '.txt', '.json' }) {
    Copy-Item -LiteralPath $evidence.FullName -Destination $folder
}
$sourceCommit = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify source commit' }
$sourceBranch = (& git -C $root rev-parse --abbrev-ref HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify source branch' }
[ordered]@{ SourceCommit = $sourceCommit; SourceBranch = $sourceBranch; BuiltAt = (Get-Date).ToString('o');
    Windows = "$windowsVersion win-x64 self-contained, .NET 8.0.33"; Android = "$androidVersion $AndroidConfiguration, min API29";
    Acceptance = 'Published build; hardware, memory target, game impact and long-run acceptance remain open; see known issues'
} | ConvertTo-Json | Set-Content "$folder/build-info.json" -Encoding utf8
$files = @(Get-ChildItem -LiteralPath $folder -File -Recurse)
$hashes = foreach ($file in $files) {
    [pscustomobject]@{ Path = $file.FullName.Substring($folder.Length + 1).Replace('\','/');
        SHA256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
}
$hashes | ConvertTo-Json | Set-Content "$folder/file-hashes.json" -Encoding utf8
$zip = "$folder.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($archive.Entries.Count -ne ($files.Count + 1)) { throw 'Delivery archive file count mismatch' }
    foreach ($entry in $archive.Entries) {
        $expected = (Get-FileHash -LiteralPath (Join-Path $folder $entry.FullName) -Algorithm SHA256).Hash
        $stream = $entry.Open()
        $hasher = [Security.Cryptography.SHA256]::Create()
        try {
            $actual = [BitConverter]::ToString($hasher.ComputeHash($stream)).Replace('-','')
            if ($expected -ne $actual) { throw "Delivery archive content mismatch: $($entry.FullName)" }
        } finally { $stream.Dispose(); $hasher.Dispose() }
    }
} finally { $archive.Dispose() }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$hash  $([IO.Path]::GetFileName($zip))" | Set-Content "$zip.sha256" -Encoding utf8
[pscustomobject]@{ Archive = $zip; Bytes = (Get-Item $zip).Length; SHA256 = $hash; Verified = $true }
