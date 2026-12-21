# Build payloads\nfsmw from the installed Need for Speed Most Wanted and its
# saves. We only read the game folder and the saves, and only write inside
# payloads\. Game and mod files become hard links, so the payload uses no
# extra disk space. Settings and saves become copies, because the game and
# the mods change them.
#
# game:      the game folder with its mods, without settings
# settings:  the mod settings in scripts (.ini, .cfg and the pad maps)
# saves:     the save profiles in Documents\NFS Most Wanted
#
# Usage: powershell -ExecutionPolicy Bypass -File recipes\nfsmw\Build-Payload.ps1
param(
    [string]$Main = 'C:\Path\To\Need for Speed Most Wanted',
    [string]$Saves = "$([Environment]::GetFolderPath('MyDocuments'))\NFS Most Wanted"
)
. "$PSScriptRoot\..\Payload-Tools.ps1"
$payload = "$payloads\nfsmw"
if (Test-Path $payload) { throw "$payload already exists. Remove it first." }
if (Get-Process speed -ErrorAction SilentlyContinue) { throw 'The game is running. Close it first.' }

# The fan installer's own uninstaller would remove the game behind App
# Recipes' back, and logs come from playing.
function Test-Left-Out([string]$relative) {
    $relative -eq 'uninstall.exe' -or $relative -like 'Uninstall\*' -or $relative -like '*.log'
}
function Test-Setting([string]$relative) {
    $relative -like 'scripts\XtendedInputMaps\*' -or
    ($relative -like 'scripts\*' -and $relative -notlike 'scripts\*\*' -and [IO.Path]::GetExtension($relative) -in '.ini', '.cfg')
}

New-Item -ItemType Directory $payload | Out-Null
Copy-Tree $Main "$payload\game" -Link -Where { param($r) -not (Test-Left-Out $r) -and -not (Test-Setting $r) }
Copy-Tree $Main "$payload\settings" -Where { param($r) -not (Test-Left-Out $r) -and (Test-Setting $r) }
Copy-Tree $Saves "$payload\saves"

& $engine icon "$Main\speed.exe" --out "$PSScriptRoot\icon.png"
Show-Payload $payload
