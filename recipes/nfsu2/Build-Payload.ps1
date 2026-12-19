# Build the Need for Speed Underground 2 payload from an installed main copy
# and RTX copy, as hard links, so the payload takes no extra disk space.
#
#   common  files that are the same in both copies
#   main    files only in the main copy, and its version of files that differ
#   rtx     files only in the RTX copy, and its version of files that differ
#   saves   the contents of the main copy's SAVE folder
#
# The script only creates links inside an empty payload folder. It never
# deletes or changes files, and it never follows junctions.
param(
    [Parameter(Mandatory)][string]$Main,
    [Parameter(Mandatory)][string]$Rtx,
    [Parameter(Mandatory)][string]$Payload
)
$ErrorActionPreference = 'Stop'

# Files that the game or a tool creates again, and backups of original files.
$excluded = @(
    '^_backup_original\\', '^SPEED2\.EXE\.v1\.2-original$', '\.log$', '\.dmp$',
    '^metrics\.txt$', '^nrc_session_log\.txt$', '^SPEED2\.dxvk-cache$', '^rtx\.conf\.original$'
)

Add-Type -Namespace AppRecipes -Name Links -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)]
public static extern bool CreateHardLinkW(string link, string existing, System.IntPtr security);
'@

function Get-Files([string]$root) {
    $files = @{}
    $stack = New-Object System.Collections.Stack
    $stack.Push($root)
    while ($stack.Count) {
        $folder = $stack.Pop()
        foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($folder)) {
            $attributes = [IO.File]::GetAttributes($entry)
            if ($attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            if ($attributes -band [IO.FileAttributes]::Directory) { $stack.Push($entry); continue }
            $relative = $entry.Substring($root.Length + 1)
            if (-not ($excluded | Where-Object { $relative -match $_ })) { $files[$relative] = $entry }
        }
    }
    $files
}

function Test-SameContent([string]$a, [string]$b) {
    if ((Get-Item -LiteralPath $a -Force).Length -ne (Get-Item -LiteralPath $b -Force).Length) { return $false }
    (Get-FileHash -LiteralPath $a).Hash -eq (Get-FileHash -LiteralPath $b).Hash
}

function Add-Link([string]$part, [string]$relative, [string]$source) {
    $link = Join-Path (Join-Path $Payload $part) $relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($link)) | Out-Null
    if (-not [AppRecipes.Links]::CreateHardLinkW($link, $source, [IntPtr]::Zero)) {
        throw "Could not link $link -> $source (error $([Runtime.InteropServices.Marshal]::GetLastWin32Error()))"
    }
}

if ((Test-Path $Payload) -and @(Get-ChildItem $Payload -Force).Count -gt 0) { throw "$Payload is not empty. Choose an empty folder." }

$mainFiles = Get-Files $Main
$rtxFiles = Get-Files $Rtx
$counts = @{ common = 0; main = 0; rtx = 0; saves = 0 }
foreach ($relative in $mainFiles.Keys) {
    if ($relative -match '^SAVE\\') { Add-Link 'saves' $relative.Substring(5) $mainFiles[$relative]; $counts.saves++; continue }
    if ($rtxFiles.ContainsKey($relative) -and (Test-SameContent $mainFiles[$relative] $rtxFiles[$relative])) {
        Add-Link 'common' $relative $mainFiles[$relative]; $counts.common++
    }
    else { Add-Link 'main' $relative $mainFiles[$relative]; $counts.main++ }
}
foreach ($relative in $rtxFiles.Keys) {
    if ($mainFiles.ContainsKey($relative) -and (Test-SameContent $mainFiles[$relative] $rtxFiles[$relative])) { continue }
    Add-Link 'rtx' $relative $rtxFiles[$relative]; $counts.rtx++
}
$counts.GetEnumerator() | Sort-Object Name | ForEach-Object { "{0,-7} {1} files" -f $_.Name, $_.Value }
& "$PSScriptRoot\..\..\engine\bin\Release\net48\AppRecipes.exe" icon "$Main\SPEED2.EXE" --out "$PSScriptRoot\icon.png"
