# Tests for recording an installer. Windows allows the kernel trace only to
# administrators, so run this script with administrator rights.
# Usage: powershell -ExecutionPolicy Bypass -File tests\Test-Recording.ps1 [-Engine path\to\AppRecipes.exe]
param([string]$Engine = "$PSScriptRoot\..\engine\bin\Release\net48\AppRecipes.exe")
$ErrorActionPreference = 'Stop'
$failures = 0
function Check([string]$name, [bool]$ok) {
    if ($ok) { Write-Host "PASS  $name" -ForegroundColor Green }
    else { Write-Host "FAIL  $name" -ForegroundColor Red; $script:failures++ }
}
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { Write-Host "Run this script with administrator rights." -ForegroundColor Red; exit 1 }
$Engine = (Resolve-Path $Engine).Path
$root = Join-Path $env:TEMP ("AppRecipesRecordingTest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
# The draft leaves out temporary folders, so the test installer writes
# outside the temporary folder.
$installed = "$env:LOCALAPPDATA\AppRecipesRecordTest"
try {
    Remove-Item $installed -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force "$root\installer" | Out-Null
    New-Item 'HKCU:\Software\AppRecipesTest\Installer\Existing' -Force | Out-Null

    # The test installer writes a file, sets a value through reg.exe, moves a
    # file from the temporary folder into place, makes a hard link and a
    # junction, creates an empty key, and deletes a key that existed before.
    Set-Content "$root\installer\setup.cmd" @"
@echo off
mkdir "$installed\plugins" 2>nul
echo recorded> "$installed\plugins\recorded.asi"
echo moved> "%TEMP%\AppRecipesMoved.dat"
move "%TEMP%\AppRecipesMoved.dat" "$installed\plugins\moved.dat" >nul
mklink /H "$installed\linked.asi" "$installed\plugins\recorded.asi" >nul
mklink /J "$installed\plugins-junction" "$installed\plugins" >nul
reg add HKCU\Software\AppRecipesTest\Installer /v Path /d "$installed" /f >nul
powershell -NoProfile -Command "New-Item 'HKCU:\Software\AppRecipesTest\Installer\Empty' | Out-Null"
reg delete HKCU\Software\AppRecipesTest\Installer\Existing /f >nul
"@
    # A recording that does not end within 60 seconds counts as a failure.
    $run = Start-Process $Engine -ArgumentList @('record', '--out', "`"$root\recording`"", '--', "`"$root\installer\setup.cmd`"") `
        -RedirectStandardOutput "$root\record-output.txt" -RedirectStandardError "$root\record-errors.txt" -WindowStyle Hidden -PassThru
    $null = $run.Handle
    if (-not $run.WaitForExit(60000)) { $run.Kill(); Check "recording an installer ends when the installer ends" $false }
    $output = (Get-Content "$root\record-output.txt", "$root\record-errors.txt" -Raw -ErrorAction SilentlyContinue) -join "`n"
    $exitCode = $run.ExitCode
    $draft = [string](Get-Content "$root\recording\draft\recipe.json" -Raw -ErrorAction SilentlyContinue)
    $report = [string](Get-Content "$root\recording\draft\recording-report.txt" -Raw -ErrorAction SilentlyContinue)
    function Payload([string]$name) { Get-ChildItem "$root\recording\draft\payload" -Recurse -Filter $name -ErrorAction SilentlyContinue }

    Check "recording an installer puts the files of it and of the programs it starts in the draft" (
        $exitCode -eq 0 -and (Payload recorded.asi) -and $draft -match 'AppRecipesTest\\\\Installer')
    Check "recording an installer leaves out writes of other programs" ($draft -notmatch 'AppData\\\\Local\\\\AppRecipes\\\\logs')
    Check "recording an installer finds a file moved into place" ([bool](Payload moved.dat))
    Check "recording an installer finds a hard link and lists it as one" ((Payload linked.asi) -and $report -match 'Hard links[\s\S]*linked\.asi')
    Check "recording an installer turns a junction into a junction step" ($draft -match '"kind": "junction"' -and $draft -match 'plugins-junction')
    Check "recording an installer lists an empty new key and a deleted key" (
        $report -match 'AppRecipesTest\\Installer\\Empty' -and $report -match 'AppRecipesTest\\Installer\\Existing')
    if ($failures -gt 0) { Write-Host "Exit code $exitCode"; Write-Host $output; Write-Host $draft; Write-Host $report }
}
finally {
    Remove-Item 'HKCU:\Software\AppRecipesTest\Installer' -Recurse -Force -ErrorAction SilentlyContinue
    cmd /c rmdir "$installed\plugins-junction" 2>$null
    Remove-Item $installed -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures -gt 0) { Write-Host "$failures check(s) failed" -ForegroundColor Red; exit 1 }
Write-Host "All checks passed" -ForegroundColor Green
