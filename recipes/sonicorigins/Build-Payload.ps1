# Build payloads\sonicorigins from an installed Sonic Origins with Hedge Mod
# Manager, its mods, ReShade and the saves.
#
#   desktop         Hedge Mod Manager, a single program file on the desktop
#   loader          the mod loader that Hedge Mod Manager installs in the game folder
#   mods            the mod files, without the files that Hedge Mod Manager rewrites
#   mods-config     the mod list, the built codes and every mod.ini, which hold the mod settings
#   exec-config     the settings of the loader in the game folder
#   reshade         ReShade, its RetroArch shader add-on and the shaders
#   reshade-config  ReShade.ini and the presets
#   saves           the saves in the game folder and the display settings
#
# Files that do not change become hard links to the installed files, so they
# use no extra disk space. Files that Hedge Mod Manager, ReShade or the game
# rewrite become copies. We leave out logs, screenshots and backup copies.
# Usage: powershell -ExecutionPolicy Bypass -File recipes\sonicorigins\Build-Payload.ps1
param(
    [string]$Exec = 'C:\Program Files (x86)\Steam\steamapps\common\SonicOrigins\build\main\projects\exec',
    [string]$HedgeModManager = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'hedgemodmanager_33586.exe'),
    [string]$DisplaySettings = "$env:APPDATA\SEGA\SonicOrigins\steam\x64\screen_setting.xml"
)
. "$PSScriptRoot\..\Payload-Tools.ps1"
$payload = "$payloads\sonicorigins"
if (Test-Path $payload) { throw "$payload already exists. Remove it first." }

# The files of a mod that Hedge Mod Manager rewrites when the person changes
# a setting or saves the mod list.
function Test-ModConfig([string]$relative) {
    $relative -match '^(ModsDB\.ini|Codes\.dll|Codes\.hmm)$' -or $relative -match '\\mod\.ini$' -or
        $relative -eq 'Origins Blur Fix\OriginsPixelFilter.ini'
}

Add-PayloadFile $HedgeModManager "$payload\desktop\$(Split-Path $HedgeModManager -Leaf)"

Add-PayloadFile "$Exec\dinput8.dll" "$payload\loader\dinput8.dll" -Link
foreach ($scripts in 'Sonic1u', 'Sonic2u', 'SonicCDu') { Copy-Tree "$Exec\$scripts" "$payload\loader\$scripts" -Link }

# ModsDB.ini.bak and ModsDB.ini.backup-* are earlier copies of the mod list.
Copy-Tree "$Exec\mods" "$payload\mods" -Link -Where { param($relative) -not (Test-ModConfig $relative) -and $relative -notmatch '^ModsDB\.ini\.' }
Copy-Tree "$Exec\mods" "$payload\mods-config" -Where { param($relative) Test-ModConfig $relative }

foreach ($file in 'cpkredir.ini', 'profiles.json', 'steam_appid.txt') { Add-PayloadFile "$Exec\$file" "$payload\exec-config\$file" }

foreach ($file in 'd3d11.dll', 'RetroArchShaders.addon64', 'librashader.dll', 'Toggle-PAL-CRT.bat') { Add-PayloadFile "$Exec\$file" "$payload\reshade\$file" -Link }
foreach ($folder in 'reshade-shaders', 'retroarch-shaders') { Copy-Tree "$Exec\$folder" "$payload\reshade\$folder" -Link }
Add-PayloadFile "$Exec\ReShade.ini" "$payload\reshade-config\ReShade.ini"
Copy-Tree "$Exec\reshade-presets" "$payload\reshade-config\reshade-presets"

Copy-Tree "$Exec\savedata" "$payload\saves\savedata"
Add-PayloadFile $DisplaySettings "$payload\saves\x64\screen_setting.xml"

& $engine icon "$Exec\SonicOrigins.exe" --out "$PSScriptRoot\icon.png"
Show-Payload $payload
