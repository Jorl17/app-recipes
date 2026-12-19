# Helpers for the Build-Payload.ps1 scripts of the recipes. Load this file
# with a dot: . "$PSScriptRoot\..\Payload-Tools.ps1"
#
# The helpers read the installed files and write only inside payloads\.
# They never follow a junction or a symbolic link, and they delete only
# their own files inside payloads\.
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path "$PSScriptRoot\..").Path
$engine = "$repository\engine\bin\Release\net48\AppRecipes.exe"
$payloads = "$repository\payloads"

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
# installed files stay.
function Remove-PayloadTree([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    if (-not ([IO.Path]::GetFullPath($path)).StartsWith("$payloads\", [StringComparison]::OrdinalIgnoreCase)) { throw "$path is outside $payloads." }
    $attributes = [IO.File]::GetAttributes($path)
    if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "$path is a link. We never expect one here." }
    if (-not ($attributes -band [IO.FileAttributes]::Directory)) { [IO.File]::Delete($path); return }
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($path)) { Remove-PayloadTree $entry }
    [IO.Directory]::Delete($path)
}

# Put one file into the payload, as a hard link or as a copy.
function Add-PayloadFile([string]$from, [string]$to, [switch]$Link) {
    if ([IO.File]::GetAttributes($from) -band [IO.FileAttributes]::ReparsePoint) { throw "$from is a link. We never expect one here." }
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    if ($Link) {
        if (-not [HardLink]::CreateHardLinkW($to, $from, [IntPtr]::Zero)) { throw "Could not hard-link $from (error $([Runtime.InteropServices.Marshal]::GetLastWin32Error()))." }
    }
    else { [IO.File]::Copy($from, $to) }
}

# Put every file under $from into $to, as hard links or as copies. With
# -Where, only the files whose path relative to $from passes the test.
function Copy-Tree([string]$from, [string]$to, [switch]$Link, [scriptblock]$Where) {
    foreach ($file in Get-RealFiles $from) {
        $relative = $file.Substring($from.TrimEnd('\').Length + 1)
        if ($Where -and -not (& $Where $relative)) { continue }
        Add-PayloadFile $file (Join-Path $to $relative) -Link:$Link
    }
}

# Print the number of files and the size of each part of a payload.
function Show-Payload([string]$payload) {
    foreach ($part in Get-ChildItem $payload -Directory) {
        $files = @(Get-RealFiles $part.FullName)
        $bytes = ($files | ForEach-Object { [IO.FileInfo]::new($_).Length } | Measure-Object -Sum).Sum
        "{0,-18} {1,7} files {2,9:N1} GB" -f $part.Name, $files.Count, ($bytes / 1GB)
    }
}
