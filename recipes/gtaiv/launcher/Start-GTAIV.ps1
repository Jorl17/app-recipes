# Point Steam's GTAIV folder at one build, then start the game through Steam.
# The desktop shortcuts pass the build, the folder with the builds and the
# Steam game folder.
# Usage: Start-GTAIV.ps1 -Build Faithful|RTX -Builds <folder> -SteamGameFolder <folder>
param(
    [Parameter(Mandatory)][ValidateSet('Faithful', 'RTX')][string]$Build,
    [string]$Builds = 'C:\Path\To\GTAIV-Builds',
    [string]$SteamGameFolder = 'C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto IV\GTAIV'
)

$buildFolder = Join-Path $Builds $Build
Add-Type -AssemblyName PresentationFramework

function Show-Error([string]$text) {
    [System.Windows.MessageBox]::Show($text, 'GTA IV', 'OK', 'Error') | Out-Null
    exit 1
}

if (-not (Test-Path -LiteralPath $buildFolder -PathType Container)) {
    Show-Error "$buildFolder does not exist. Nothing was changed."
}

if (Get-Process -Name GTAIV, NvRemixBridge -ErrorAction SilentlyContinue) {
    Show-Error 'GTA IV is still running. Close it before switching builds.'
}

$current = Get-Item -LiteralPath $SteamGameFolder -Force -ErrorAction SilentlyContinue
if ($current -and $current.LinkType -ne 'Junction') {
    Show-Error "$SteamGameFolder is a real folder, not a junction. Nothing was changed."
}

if (-not $current -or ($current.Target -join '') -ne $buildFolder) {
    # rmdir removes only the junction itself, never the files in the build.
    if ($current) { cmd /c rmdir "$SteamGameFolder" }
    New-Item -ItemType Junction -Path $SteamGameFolder -Target $buildFolder | Out-Null
}

Start-Process 'steam://rungameid/12210'
