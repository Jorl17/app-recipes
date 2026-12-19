# Build payloads\gtaiv from the GTA IV builds in C:\Path\To\GTAIV-Builds.
# We only read the builds, and only write inside payloads\. Game and mod
# files become hard links to the builds, so the payload uses no extra disk
# space. Settings become copies, because the game changes them.
# Usage: powershell -ExecutionPolicy Bypass -File recipes\gtaiv\Build-Payload.ps1
param([string]$Builds = 'C:\Path\To\GTAIV-Builds')
. "$PSScriptRoot\..\Payload-Tools.ps1"
$payload = "$payloads\gtaiv"
if (Test-Path $payload) { throw "$payload already exists. Remove it first." }

New-Item -ItemType Directory $payload | Out-Null
foreach ($build in 'Faithful', 'RTX') {
    $capture = "$payloads\gtaiv-capture-$build"
    if (-not (Test-Path $capture)) {
        & $engine capture --clean "$Builds\Base" --modded "$Builds\$build" --out $capture --name "GTA IV $build"
        if ($LASTEXITCODE -ne 0) { throw "Capture of $build failed." }
    }
    $mods = "$payload\$($build.ToLowerInvariant())"
    [IO.Directory]::Move("$capture\payload\mods", $mods)
    Remove-PayloadTree $capture

    # Logs and crash dumps come from playing, not from the mods.
    Get-ChildItem $mods -Recurse -File -Filter *.log | ForEach-Object { Remove-PayloadTree $_.FullName }
    Remove-PayloadTree "$mods\CrashDumps"
    # The settings are copies in their own folder.
    Remove-PayloadTree "$mods\Savefiles"
}
Copy-Tree "$Builds\Faithful\Savefiles" "$payload\faithful-settings"
Copy-Tree "$Builds\Profile-RTX" "$payload\rtx-settings"
Copy-Tree "$Builds\Addons" "$payload\addons" -Link

& $engine icon "$Builds\Base\GTAIV.exe" --out "$PSScriptRoot\icon.png"
Show-Payload $payload
