# Run the engine on a sample game in a temporary folder and check the result.
# Usage: powershell -ExecutionPolicy Bypass -File tests\Test-Engine.ps1 [-Engine path\to\AppRecipes.exe]
param([string]$Engine = "$PSScriptRoot\..\engine\bin\Release\net48\AppRecipes.exe")

$ErrorActionPreference = 'Stop'
$failures = 0
function Check([string]$name, [bool]$ok) {
    if ($ok) { Write-Host "PASS  $name" -ForegroundColor Green }
    else { Write-Host "FAIL  $name" -ForegroundColor Red; $script:failures++ }
}
function Install([string]$recipe, [string]$root, [string[]]$extra = @()) {
    $output = & $Engine $recipe --set "Root=$root" --set "Secrets=$root\private" --payload "$PSScriptRoot\sample\payload" --yes @extra 2>&1 | Out-String
    return @{ Code = $LASTEXITCODE; Output = $output }
}
function FileId([string]$path) { (& fsutil file queryfileid $path) -replace '.*: ', '' }

# Delete a test folder without ever following a junction: a junction is
# removed as a link, and we only descend into real folders.
function Remove-TestTree([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    $item = Get-Item -LiteralPath $path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { [IO.Directory]::Delete($path, $false); return }
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($path)) {
        $attributes = [IO.File]::GetAttributes($entry)
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { [IO.Directory]::Delete($entry, $false) }
        elseif ($attributes -band [IO.FileAttributes]::Directory) { Remove-TestTree $entry }
        else { [IO.File]::SetAttributes($entry, 'Normal'); [IO.File]::Delete($entry) }
    }
    [IO.Directory]::Delete($path, $false)
}

$root = Join-Path $env:TEMP ("AppRecipesTest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$recipe = "$PSScriptRoot\sample\recipe.json"
try {
    # A fake clean game and a payload.
    New-Item -ItemType Directory -Force "$root\Original\data", "$PSScriptRoot\sample\payload\mods\plugins", "$PSScriptRoot\sample\payload\saves" | Out-Null
    Set-Content "$root\Original\game.exe" "fake exe"
    Set-Content "$root\Original\settings.ini" "[Display]`r`nBorderless = 0`r`n"
    Set-Content "$root\Original\data\level.dat" "level"
    Set-Content "$PSScriptRoot\sample\payload\mods\plugins\mod.asi" "mod"
    Set-Content "$PSScriptRoot\sample\payload\saves\slot1.sav" "save"
    New-Item -ItemType Directory -Force "$root\private" | Out-Null
    $secret = "SECRET-" + [guid]::NewGuid().ToString('N')
    Set-Content "$root\private\key.txt" $secret

    # First install.
    $first = Install $recipe $root
    Check "first install succeeds" ($first.Code -eq 0)
    Check "value from a private file is set" ((Get-ItemProperty "HKCU:\Software\AppRecipesTest\Sample\ergc").'(default)' -eq $secret)
    $logText = (Get-ChildItem "$PSScriptRoot\sample" -Filter *.log | Get-Content -Raw) -join ''
    Check "the private value is not in the output or the log" ($first.Output -notmatch $secret -and $logText -notmatch $secret)
    Check "empty saves folder is created" (Test-Path "$root\Saves" -PathType Container)
    Check "notes are printed" ($first.Output -match 'Turn off RTX HDR')
    Check "Base is read-only" ((Get-Item "$root\Base\game.exe").IsReadOnly)
    Check "build file is a hard link to Base" ((FileId "$root\Base\data\level.dat") -eq (FileId "$root\Build\data\level.dat"))
    Check "mod is linked into the build" (Test-Path "$root\Build\plugins\mod.asi")
    Check "build settings were edited" ((Get-Content "$root\Build\settings.ini" -Raw) -match 'Borderless = 1')
    Check "Base settings were not edited" ((Get-Content "$root\Base\settings.ini" -Raw) -match 'Borderless = 0')
    Check "Base settings are still read-only" ((Get-Item "$root\Base\settings.ini").IsReadOnly)
    Check "junction points at the build" ((Get-Item "$root\GameFolder").Target -contains "$root\Build")
    Check "registry value is set" ((Get-ItemProperty "HKCU:\Software\AppRecipesTest\Sample").InstallDir -eq "$root\Build")
    Check "shortcut exists" (Test-Path "$root\Play.lnk")
    Check "saves were not restored without the option" (-not (Test-Path "$root\Saves\slot1.sav"))

    # Second install: nothing to change.
    $second = Install $recipe $root
    Check "second install succeeds" ($second.Code -eq 0)
    Check "second install changes nothing" ($second.Output -notmatch 'placed [1-9]|replaced [1-9]|\(would|-> .* =|backed up')

    # The option restores saves.
    $withSaves = Install $recipe $root @('--option', 'userData')
    Check "option restores saves" ($withSaves.Code -eq 0 -and (Test-Path "$root\Saves\slot1.sav"))

    # Safety: writing outside writeRoots is refused, and nothing is written.
    $outside = Join-Path $env:TEMP ("AppRecipesOutside-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $bad = Get-Content $recipe -Raw | ConvertFrom-Json
    $bad.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = $outside; mode = 'copy' })
    $badPath = "$root\bad-recipe.json"; $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = Install $badPath $root
    Check "writing outside writeRoots is refused" ($result.Code -ne 0 -and -not (Test-Path $outside))

    # Safety: never write through a junction inside the root.
    New-Item -ItemType Directory -Force "$outside" | Out-Null
    cmd /c mklink /J "$root\Build\linked" "$outside" | Out-Null
    $bad.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = '{Build}\linked'; mode = 'copy' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = Install $badPath $root
    Check "writing through a junction is refused" ($result.Code -ne 0 -and @(Get-ChildItem $outside).Count -eq 0)

    # Safety: a source folder that contains a junction is refused.
    $bad.steps = @(@{ kind = 'files'; from = '{Build}'; to = '{Root}\Copy'; mode = 'copy' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = Install $badPath $root
    Check "a source with a junction is refused" ($result.Code -ne 0 -and $result.Output -match 'must not contain links')
    cmd /c rmdir "$root\Build\linked" | Out-Null
    Check "the folder behind the test junction is intact" (Test-Path $outside)

    # Registry roots: Windows' own keys and vendor-wide keys are refused.
    foreach ($forbidden in @('HKLM\SOFTWARE\Microsoft\Windows', 'HKLM\SYSTEM\Setup', 'HKLM\SOFTWARE\WOW6432Node\Microsoft\X', 'HKCU\Software\OnlyVendor')) {
        $bad.steps = @()
        $bad.registryRoots = @($forbidden)
        $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
        $result = Install $badPath $root
        Check "registry root $forbidden is refused" ($result.Code -ne 0 -and $result.Output -match 'registryRoots')
    }

    # A machine-wide key works in a dry run, which writes nothing and needs no administrator rights.
    $machineKey = 'HKLM\SOFTWARE\WOW6432Node\AppRecipesTestVendor\Sample'
    $bad.registryRoots = @($machineKey)
    $bad.steps = @(@{ kind = 'registry'; key = $machineKey; name = 'Install Dir'; value = '{Root}\' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $output = & $Engine $badPath --set "Root=$root" --no-options --dry-run 2>&1 | Out-String
    Check "a machine-wide key is planned in a dry run" ($LASTEXITCODE -eq 0 -and $output -match 'would set')
    Check "the dry run did not create the machine-wide key" (-not (Test-Path 'HKLM:\SOFTWARE\WOW6432Node\AppRecipesTestVendor'))

    # Replacing a file that exists nowhere else moves it to a backup.
    [IO.File]::Delete("$root\Build\plugins\mod.asi")
    Set-Content "$root\Build\plugins\mod.asi" "my own edit"
    $bad.registryRoots = @('HKCU\Software\AppRecipesTest\Sample')
    $bad.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = '{Build}'; mode = 'link'; existing = 'replace' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = Install $badPath $root
    $backup = Get-ChildItem "$root\backups" -Recurse -Filter mod.asi -ErrorAction SilentlyContinue | Select-Object -First 1
    Check "a replaced single file is backed up" ($result.Code -eq 0 -and $backup -and (Get-Content $backup.FullName) -eq 'my own edit')
}
finally {
    Remove-Item "HKCU:\Software\AppRecipesTest" -Recurse -ErrorAction SilentlyContinue
    Remove-TestTree $root
    if ($outside) { Remove-TestTree $outside }
    Remove-TestTree "$PSScriptRoot\sample\payload"
    Remove-TestTree "$PSScriptRoot\sample\backups"
    Get-ChildItem "$PSScriptRoot\sample" -Filter *.log | ForEach-Object { [IO.File]::Delete($_.FullName) }
}

if ($failures -gt 0) { Write-Host "$failures check(s) failed" -ForegroundColor Red; exit 1 }
Write-Host "All checks passed" -ForegroundColor Green
