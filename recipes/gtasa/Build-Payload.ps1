# Build payloads\gtasa from the San Andreas builds in C:\Path\To\GTASA-Builds
# and the Steam game. We only read the builds and the Steam game, and only
# write inside payloads\. Game and mod files become hard links, so the
# payload uses no extra disk space. Settings become copies, because the game
# and the mods change them.
#
# base:               what the downgrade to 1.0 US changed in the Steam game
# <build>:            what a build has that Base does not, without settings
# <build>-settings:   the settings files of a build (.ini, .cfg, .psjson)
#
# Usage: powershell -ExecutionPolicy Bypass -File recipes\gtasa\Build-Payload.ps1
param(
    [string]$Builds = 'C:\Path\To\GTASA-Builds',
    [string]$SteamGame = 'C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto San Andreas'
)
. "$PSScriptRoot\..\Payload-Tools.ps1"
$payload = "$payloads\gtasa"
if (Test-Path $payload) { throw "$payload already exists. Remove it first." }
if (Get-Process gta_sa, gta-sa -ErrorAction SilentlyContinue) { throw 'The game is running. Close it first.' }

# Capture the difference between two folders and move its files into the payload.
function Add-Capture([string]$clean, [string]$modded, [string]$name, [string]$to) {
    $capture = "$payloads\gtasa-capture-$name"
    & $engine capture --clean $clean --modded $modded --out $capture --name "GTA San Andreas $name"
    if ($LASTEXITCODE -ne 0) { throw "Capture of $name failed." }
    Get-Content "$capture\capture-report.txt" | ForEach-Object { "  $name report: $_" }
    [IO.Directory]::Move("$capture\payload\mods", $to)
    Remove-PayloadTree $capture
}

$settingsExtensions = '.ini', '.cfg', '.psjson'
New-Item -ItemType Directory $payload | Out-Null
Add-Capture $SteamGame "$Builds\Base" 'base' "$payload\base"
foreach ($build in @{ Id = 'original'; Folder = 'Original' }, @{ Id = 'propershaders'; Folder = 'ProperShadersRoSA' }, @{ Id = 'sadirectx'; Folder = 'SADirectXRoSA' }) {
    $mods = "$payload\$($build.Id)"
    Add-Capture "$Builds\Base" "$Builds\$($build.Folder)" $build.Id $mods

    # Logs and crash reports come from playing, and the CLEO script saves
    # belong to the saves, not to the mods.
    foreach ($file in @(Get-RealFiles $mods)) {
        $relative = $file.Substring($mods.Length + 1)
        if ($relative -like '*.log' -or $relative -like 'logs\*' -or $relative -like 'cleo\cleo_saves\*') { Remove-PayloadTree $file }
    }
    # Settings become copies in their own folder.
    $settings = "$payload\$($build.Id)-settings"
    foreach ($file in @(Get-RealFiles $mods)) {
        if ($settingsExtensions -notcontains [IO.Path]::GetExtension($file).ToLowerInvariant()) { continue }
        $relative = $file.Substring($mods.Length + 1)
        Add-PayloadFile "$Builds\$($build.Folder)\$relative" "$settings\$relative"
        Remove-PayloadTree $file
    }
}

& $engine icon "$Builds\Base\gta_sa.exe" --out "$PSScriptRoot\icon.png"
Show-Payload $payload
