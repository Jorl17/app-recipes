# Build payloads\gtaiv from the GTA IV builds in C:\Path\To\GTAIV-Builds.
# We only read the builds, and only write inside payloads\. Game and mod
# files become hard links to the builds, so the payload uses no extra disk
# space. Settings become copies, because the game changes them.
# Usage: powershell -ExecutionPolicy Bypass -File recipes\gtaiv\Build-Payload.ps1
param([string]$Builds = 'C:\Path\To\GTAIV-Builds')
$ErrorActionPreference = 'Stop'
$repository = Resolve-Path "$PSScriptRoot\..\.."
$engine = "$repository\engine\bin\Release\net48\AppRecipes.exe"
$payloads = "$repository\payloads"
$payload = "$payloads\gtaiv"
if (Test-Path $payload) { throw "$payload already exists. Remove it first." }

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class HardLink {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
}
'@

# List the files under a folder without following junctions or symbolic links.
function Get-RealFiles([string]$folder) {
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($folder)) {
        $attributes = [IO.File]::GetAttributes($entry)
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if ($attributes -band [IO.FileAttributes]::Directory) { Get-RealFiles $entry }
        else { $entry }
    }
}

# Remove a folder inside the payloads folder: one file or empty folder at a
# time, never following a link. These are our own hard link names, so the
# files in the builds stay.
function Remove-PayloadTree([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    if (-not ([IO.Path]::GetFullPath($path)).StartsWith("$payloads\", [StringComparison]::OrdinalIgnoreCase)) { throw "$path is outside $payloads." }
    $attributes = [IO.File]::GetAttributes($path)
    if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "$path is a link. We never expect one here." }
    if (-not ($attributes -band [IO.FileAttributes]::Directory)) { [IO.File]::Delete($path); return }
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($path)) { Remove-PayloadTree $entry }
    [IO.Directory]::Delete($path)
}

function Copy-Tree([string]$from, [string]$to, [switch]$Link) {
    foreach ($file in Get-RealFiles $from) {
        $target = Join-Path $to $file.Substring($from.TrimEnd('\').Length + 1)
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        if ($Link) {
            if (-not [HardLink]::CreateHardLinkW($target, $file, [IntPtr]::Zero)) { throw "Could not hard-link $file." }
        }
        else { [IO.File]::Copy($file, $target) }
    }
}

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
New-Item -ItemType Directory "$payload\launcher" | Out-Null
Copy-Item "$Builds\Start-GTAIV.ps1" "$payload\launcher\Start-GTAIV.ps1"

foreach ($part in Get-ChildItem $payload -Directory) {
    "{0,-18} {1,7} files" -f $part.Name, @(Get-RealFiles $part.FullName).Count
}
