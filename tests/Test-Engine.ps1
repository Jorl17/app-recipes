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
$stateDirectory = Join-Path $env:LOCALAPPDATA 'AppRecipes'
$stateBackups = Join-Path $stateDirectory 'backups'
$trap = $null
$downloadHashes = @()
$testStart = Get-Date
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
    $logPath = [regex]::Match($first.Output, 'Log: (.+\.log)').Groups[1].Value.Trim()
    $logText = Get-Content $logPath -Raw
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
    Check "second install changes nothing" ($second.Output -notmatch '[1-9][0-9,]* (files to add|files added|files to replace|files replaced|identical files)|\(would|backed up')

    # The option restores saves.
    $withSaves = Install $recipe $root @('--option', 'userData')
    Check "option restores saves" ($withSaves.Code -eq 0 -and (Test-Path "$root\Saves\slot1.sav"))

    # Save backup. A junction inside a save folder must not be followed.
    $linkedSaves = Join-Path $env:TEMP ("AppRecipesLinkedSaves-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force $linkedSaves | Out-Null
    Set-Content "$linkedSaves\elsewhere.sav" "not ours"
    cmd /c mklink /J "$root\Saves\linked" "$linkedSaves" | Out-Null
    $backupOutput = & $Engine backup-saves $recipe --set "Root=$root" 2>&1 | Out-String
    $backupCode = $LASTEXITCODE
    $backups = @(Get-ChildItem "$root\Backups" -Directory -ErrorAction SilentlyContinue)
    Check "save backup succeeds and creates one folder" ($backupCode -eq 0 -and $backups.Count -eq 1)
    if ($backups.Count -eq 1) {
        $backup = $backups[0].FullName
        Check "save backup contains the saves" ((Get-Content "$backup\saves\slot1.sav") -eq 'save')
        Check "save backup contains the matching settings only" ((Test-Path "$backup\settings\settings.ini") -and -not (Test-Path "$backup\settings\plugins\mod.asi"))
        Check "save backup does not follow a junction" (-not (Test-Path "$backup\saves\linked"))
        $manifest = @(Get-Content "$backup\manifest.txt")
        $hashesMatch = $manifest.Count -eq 2 -and @($manifest | Where-Object {
            $hash, $name = $_ -split '  ', 2
            (Get-FileHash "$backup\$name" -Algorithm SHA256).Hash -eq $hash.ToUpperInvariant()
        }).Count -eq 2
        Check "the backup manifest lists every file with its hash" $hashesMatch
    }
    cmd /c rmdir "$root\Saves\linked" | Out-Null
    Check "the folder behind the save junction is intact" ((Get-Content "$linkedSaves\elsewhere.sav") -eq 'not ours')
    Remove-TestTree $linkedSaves

    $result = & $Engine backup-saves $recipe --set "Root=$root" --to "$root\Saves\inner" 2>&1 | Out-String
    Check "a backup folder inside a save folder is refused" ($LASTEXITCODE -ne 0 -and -not (Test-Path "$root\Saves\inner"))
    $result = & $Engine backup-saves $recipe --set "Root=$root" --to "C:\" 2>&1 | Out-String
    Check "a backup into a drive root is refused" ($LASTEXITCODE -ne 0)

    # Safety: writing outside writeRoots is refused, and nothing is written.
    $outside = Join-Path $env:TEMP ("AppRecipesOutside-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $bad = Get-Content $recipe -Raw | ConvertFrom-Json
    $bad.name = 'Sample checks'
    $bad.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = $outside; mode = 'copy' })
    $badPath = "$root\bad-recipe.json"; $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = Install $badPath $root
    Check "writing outside writeRoots is refused" ($result.Code -ne 0 -and -not (Test-Path $outside))

    # Safety: a drive root is never a write root. We only plan here, so a
    # mistake in this check cannot write anything.
    $driveTarget = "C:\AppRecipesMustNotExist-" + [guid]::NewGuid().ToString('N').Substring(0, 8)
    $bad.writeRoots = @('C:\')
    $bad.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = $driveTarget; mode = 'copy' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = & $Engine $badPath --set "Root=$root" --payload "$PSScriptRoot\sample\payload" --no-options --dry-run 2>&1 | Out-String
    Check "a drive root as write root is refused" ($LASTEXITCODE -ne 0 -and $result -match 'never allowed' -and -not (Test-Path $driveTarget))
    $bad.writeRoots = @('{Root}')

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

    # Contents: an entry for a downloaded file needs a version, and a SHA-256 has 64 hexadecimal digits.
    $bad.registryRoots = @('HKCU\Software\AppRecipesTest\Sample')
    $bad.steps = @()
    $bad | Add-Member contents @(@{ name = 'Some Mod'; file = 'some-mod.zip'; sha256 = ('ab' * 32) }) -Force
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $output = & $Engine $badPath --set "Root=$root" --no-options --dry-run 2>&1 | Out-String
    Check "a content entry for a downloaded file without a version is refused" ($LASTEXITCODE -ne 0 -and $output -match 'Some Mod' -and $output -match 'version')
    $bad.contents = @(@{ name = 'Some Mod'; version = '1.0'; sha256 = 'not-a-hash' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $output = & $Engine $badPath --set "Root=$root" --no-options --dry-run 2>&1 | Out-String
    Check "a content entry with a malformed SHA-256 is refused" ($LASTEXITCODE -ne 0 -and $output -match 'SHA-256')
    $bad.PSObject.Properties.Remove('contents')

    # Replacing a file that exists nowhere else moves it to a backup.
    [IO.File]::Delete("$root\Build\plugins\mod.asi")
    Set-Content "$root\Build\plugins\mod.asi" "my own edit"
    $bad.registryRoots = @('HKCU\Software\AppRecipesTest\Sample')
    $bad.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = '{Build}'; mode = 'link'; existing = 'replace' })
    $bad | ConvertTo-Json -Depth 5 | Set-Content $badPath
    $result = Install $badPath $root
    $backup = Get-ChildItem $stateBackups -Recurse -Filter mod.asi -ErrorAction SilentlyContinue |
        Where-Object { (Get-Content $_.FullName) -eq 'my own edit' } | Select-Object -First 1
    Check "a replaced single file is backed up" ($result.Code -eq 0 -and $backup)

    # Options: requiring an unknown option or a loop is refused, and ticking
    # an option ticks what it requires.
    $optionRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $optionRecipe.name = 'Sample options'
    $optionRecipe.options = @(@{ id = 'base'; label = 'Base' }, @{ id = 'extra'; label = 'Extra'; requires = @('base') })
    $optionRecipe.steps = @(
        @{ kind = 'folder'; title = 'base folder'; when = 'base'; path = '{Root}\OptionBase' },
        @{ kind = 'folder'; title = 'extra folder'; when = 'extra'; path = '{Root}\OptionExtra' })
    $optionPath = "$root\option-recipe.json"; $optionRecipe | ConvertTo-Json -Depth 5 | Set-Content $optionPath
    $output = & $Engine $optionPath --set "Root=$root" --option extra --dry-run 2>&1 | Out-String
    Check "ticking an option ticks what it requires" ($output -match 'OptionBase \(would create\)' -and $output -match 'OptionExtra \(would create\)')
    $optionRecipe.options = @(@{ id = 'base'; label = 'Base'; requires = @('extra') }, @{ id = 'extra'; label = 'Extra'; requires = @('base') })
    $optionRecipe | ConvertTo-Json -Depth 5 | Set-Content $optionPath
    $output = & $Engine $optionPath --set "Root=$root" --no-options --dry-run 2>&1 | Out-String
    Check "options that require each other are refused" ($LASTEXITCODE -ne 0 -and $output -match 'requires itself')
    $optionRecipe.options = @(@{ id = 'base'; label = 'Base'; requires = @('missing') })
    $optionRecipe | ConvertTo-Json -Depth 5 | Set-Content $optionPath
    $output = & $Engine $optionPath --set "Root=$root" --no-options --dry-run 2>&1 | Out-String
    Check "requiring an unknown option is refused" ($LASTEXITCODE -ne 0 -and $output -match 'no option with that id')

    # Option groups: at least one or exactly one of their options.
    $groupRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $groupRecipe.name = 'Sample groups'
    $groupRecipe.options = @(@{ id = 'first'; label = 'First build'; default = $true }, @{ id = 'second'; label = 'Second build'; default = $false })
    $groupRecipe | Add-Member optionGroups @(@{ label = 'Builds'; options = @('first', 'second'); choose = 'atLeastOne' }) -Force
    $groupRecipe.steps = @(
        @{ kind = 'folder'; when = 'first'; path = '{Root}\GroupFirst' },
        @{ kind = 'folder'; when = 'second'; path = '{Root}\GroupSecond' })
    $groupPath = "$root\group-recipe.json"; $groupRecipe | ConvertTo-Json -Depth 5 | Set-Content $groupPath
    $output = & $Engine $groupPath --set "Root=$root" --no-options --dry-run 2>&1 | Out-String
    Check "a group that needs at least one option refuses none" ($LASTEXITCODE -ne 0 -and $output -match 'at least one of First build, Second build')
    $output = & $Engine $groupPath --set "Root=$root" --option second --dry-run 2>&1 | Out-String
    Check "a group that needs at least one option accepts one" ($LASTEXITCODE -eq 0 -and $output -match 'GroupSecond \(would create\)' -and $output -notmatch 'GroupFirst')
    $groupRecipe.optionGroups[0].choose = 'exactlyOne'
    $groupRecipe | ConvertTo-Json -Depth 5 | Set-Content $groupPath
    $output = & $Engine $groupPath --set "Root=$root" --option first --option second --dry-run 2>&1 | Out-String
    Check "a group that needs exactly one option refuses two" ($LASTEXITCODE -ne 0 -and $output -match 'exactly one of First build, Second build')
    $groupRecipe.options[1].default = $true
    $groupRecipe | ConvertTo-Json -Depth 5 | Set-Content $groupPath
    $output = & $Engine $groupPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "a recipe whose default options break a group is refused" ($LASTEXITCODE -ne 0 -and $output -match 'default')

    # An install never creates a folder above its write root.
    $nested = Get-Content $recipe -Raw | ConvertFrom-Json
    $nested.name = 'Sample nested'
    $nested.writeRoots = @('{Root}\Missing\Inner')
    $nested.options = @()
    $nested.steps = @(@{ kind = 'files'; from = '{Payload}\mods'; to = '{Root}\Missing\Inner'; mode = 'copy' })
    $nestedPath = "$root\nested-recipe.json"; $nested | ConvertTo-Json -Depth 5 | Set-Content $nestedPath
    $result = Install $nestedPath $root
    Check "an install never creates a folder above its write root" ($result.Code -ne 0 -and -not (Test-Path "$root\Missing"))

    # A clean install: the uninstall plan leaves nothing in place, and the uninstall removes everything.
    New-Item -ItemType Directory "$root\Clean" | Out-Null
    $nested.name = 'Sample clean'
    $nested.writeRoots = @('{Root}\Clean')
    $nested.registryRoots = @('HKCU\Software\AppRecipesCleanVendor\Product')
    $nested.steps = @(
        @{ kind = 'files'; from = '{Payload}\mods'; to = '{Root}\Clean\deep\er'; mode = 'link' },
        @{ kind = 'files'; from = '{Payload}\saves'; to = '{Root}\Clean\saves'; mode = 'copy'; existing = 'keep' },
        @{ kind = 'editText'; file = '{Root}\Clean\saves\slot1.sav'; find = 'save|edited'; replace = 'edited' },
        @{ kind = 'registry'; key = 'HKCU\Software\AppRecipesCleanVendor\Product'; name = 'InstallDir'; value = '{Root}\Clean' })
    $nested | ConvertTo-Json -Depth 5 | Set-Content $nestedPath
    $result = Install $nestedPath $root
    # A second payload with separate but identical copies, as a packed setup
    # unpacks every time. We leave our files alone, and the uninstall must
    # still recognise every file as ours.
    $payloadCopy = "$root\payload-copy"
    Copy-Item "$PSScriptRoot\sample\payload" $payloadCopy -Recurse
    $linkedId = FileId "$root\Clean\deep\er\plugins\mod.asi"
    $relink = & $Engine $nestedPath --set "Root=$root" --payload $payloadCopy --yes 2>&1 | Out-String
    Check "a second install from a new payload leaves our identical files alone" (
        $LASTEXITCODE -eq 0 -and $relink -match 'files already in place' -and $relink -notmatch 'identical files' -and (FileId "$root\Clean\deep\er\plugins\mod.asi") -eq $linkedId)
    $plan = & $Engine uninstall $nestedPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the uninstall plan of a clean install leaves nothing in place" ($result.Code -eq 0 -and $plan -match 'left 0 in place')
    Check "the uninstall plan recognises relinked files as ours" ($plan -notmatch 'changed since the install')
    $output = & $Engine uninstall $nestedPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "uninstalling a clean install removes everything it created" ($LASTEXITCODE -eq 0 -and @(Get-ChildItem "$root\Clean" -Force).Count -eq 0)
    Check "the uninstall removes registry keys that the install created, parent keys included" (-not (Test-Path 'HKCU:\Software\AppRecipesCleanVendor'))
    Check "the uninstall leaves no backup copies of files it restored" (
        @(Get-ChildItem $stateBackups -Directory -Filter 'Sample-clean-*' -ErrorAction SilentlyContinue | Where-Object { $_.CreationTime -ge $testStart }).Count -eq 0)

    # A text edit fills in the recipe's variables in its replacement, and
    # keeps the groups of its regular expression. A registry value with
    # "existing": "keep" stays as it is when it is there, and is set when not.
    New-Item -ItemType Directory "$root\Edits" | Out-Null
    Set-Content "$root\Edits\paths.ini" "Cache=old`r`nMods=`"D:\old\mods\a.ini`"`r`n"
    New-Item -Force 'HKCU:\Software\AppRecipesKeepVendor\Product' | Out-Null
    Set-ItemProperty 'HKCU:\Software\AppRecipesKeepVendor\Product' -Name Kept -Value 'set by the app'
    $edits = Get-Content $recipe -Raw | ConvertFrom-Json
    $edits.name = 'Sample edits'
    $edits.writeRoots = @('{Root}\Edits')
    $edits.registryRoots = @('HKCU\Software\AppRecipesKeepVendor\Product')
    $edits.options = @()
    $edits.steps = @(
        @{ kind = 'editText'; file = '{Root}\Edits\paths.ini'; find = '^Cache=[^\r\n]*'; replace = 'Cache={Root}\Cache' },
        @{ kind = 'editText'; file = '{Root}\Edits\paths.ini'; find = '^(Mods=")[^"\r\n]*\\mods\\'; replace = '$1{Root}\Mods\' },
        @{ kind = 'registry'; key = 'HKCU\Software\AppRecipesKeepVendor\Product'; name = 'Kept'; value = '{Root}\Kept'; existing = 'keep' },
        @{ kind = 'registry'; key = 'HKCU\Software\AppRecipesKeepVendor\Product'; name = 'New'; value = '{Root}\New'; existing = 'keep' })
    $editsPath = "$root\edits-recipe.json"; $edits | ConvertTo-Json -Depth 5 | Set-Content $editsPath
    $result = Install $editsPath $root
    $edited = Get-Content "$root\Edits\paths.ini" -Raw
    Check "a text edit fills in variables in its replacement" ($result.Code -eq 0 -and $edited -match [regex]::Escape("Cache=$root\Cache") -and $edited -notmatch '\{Root\}')
    Check "a text edit keeps the groups of its expression" ($edited -match [regex]::Escape("Mods=`"$root\Mods\a.ini`""))
    $product = Get-ItemProperty 'HKCU:\Software\AppRecipesKeepVendor\Product'
    Check "a kept registry value stays as it is" ($product.Kept -eq 'set by the app')
    Check "a kept registry value is set when it is missing" ($product.New -eq "$root\New")
    $again = & $Engine $editsPath --set "Root=$root" --payload "$PSScriptRoot\sample\payload" --dry-run 2>&1 | Out-String
    Check "a second run finds the edits already as wanted" ($again -match 'already as wanted' -and $again -notmatch 'would edit')
    & $Engine uninstall $editsPath --set "Root=$root" --yes 2>&1 | Out-Null
    Check "the uninstall leaves a kept registry value alone" ((Get-ItemProperty 'HKCU:\Software\AppRecipesKeepVendor\Product').Kept -eq 'set by the app')
    Remove-Item 'HKCU:\Software\AppRecipesKeepVendor' -Recurse -Force

    # editRegistry changes only the part of a value that matches, keeps the
    # type of the value, and the uninstall puts the old value back.
    $folders = 'HKCU:\Software\AppRecipesKeepVendor\Folders'
    New-Item -Force $folders | Out-Null
    New-ItemProperty $folders -Name List -PropertyType ExpandString -Value 'C:\Users\Old\Mods;%TEMP%\x;C:\Users\Old\Saves' | Out-Null
    New-ItemProperty $folders -Name Count -PropertyType DWord -Value 2 | Out-Null
    $edits.name = 'Sample registry edits'
    $edits.registryRoots = @('HKCU\Software\AppRecipesKeepVendor\Folders')
    $edit = @{ kind = 'editRegistry'; key = 'HKCU\Software\AppRecipesKeepVendor\Folders'; name = 'List'; find = '(^|;)[^;]*\\(Mods|Saves)(?=;|$)'; replace = '$1{Root}\$2' }
    $edits.steps = @($edit)
    $edits | ConvertTo-Json -Depth 5 | Set-Content $editsPath
    $list = { (Get-Item $folders).GetValue('List', $null, 'DoNotExpandEnvironmentNames') }
    $result = Install $editsPath $root
    Check "a registry edit changes only the part that matches" ($result.Code -eq 0 -and (& $list) -eq "$root\Mods;%TEMP%\x;$root\Saves")
    Check "a registry edit keeps the type of the value" ((Get-Item $folders).GetValueKind('List') -eq 'ExpandString')
    $again = & $Engine $editsPath --set "Root=$root" --payload "$PSScriptRoot\sample\payload" --dry-run 2>&1 | Out-String
    Check "a second run finds the registry edit already in place" ($again -match 'List: already' -and $again -notmatch 'would set')
    & $Engine uninstall $editsPath --set "Root=$root" --yes 2>&1 | Out-Null
    Check "the uninstall puts the edited registry value back" ((& $list) -eq 'C:\Users\Old\Mods;%TEMP%\x;C:\Users\Old\Saves')
    foreach ($wrong in @(@('Missing', 'does not exist'), @('Count', 'only text'), @('List', 'nothing that matches'))) {
        $edit.name = $wrong[0]; if ($wrong[0] -eq 'List') { $edit.find = 'not there' }
        $edits | ConvertTo-Json -Depth 5 | Set-Content $editsPath
        $result = Install $editsPath $root
        Check "a registry edit of $($wrong[0]) stops with a reason" ($result.Code -ne 0 -and $result.Output -match $wrong[1])
    }
    Remove-Item 'HKCU:\Software\AppRecipesKeepVendor' -Recurse -Force

    # find-user-folder lists files and registry values with the folder of the
    # current user, in the ways that programs write paths.
    $search = "$root\UserFolder"; $me = $env:USERPROFILE
    New-Item -ItemType Directory "$search\sub" | Out-Null
    [IO.File]::WriteAllText("$search\plain.ini", "A=1`r`nPath=$me\Saved`r`nOther=$($me.ToUpper())\B`r`n")
    [IO.File]::WriteAllText("$search\sub\escaped.json", "{ `"a`": `"$($me.Replace('\', '\\'))\\x`", `"b`": `"$($me.Replace('\', '/'))/y`" }")
    [IO.File]::WriteAllBytes("$search\wide.bin", [byte[]](0, 1, 2) + [Text.Encoding]::Unicode.GetBytes("$me\wide") + [byte[]](0, 0, 9))
    [IO.File]::WriteAllText("$search\longer.ini", "Path=$($me)x\Saved and D:\Users")
    # The path is across the border between two parts of the file that we read.
    foreach ($size in (1MB - 4), (1MB + 300)) { [IO.File]::WriteAllText("$search\border-$size.txt", ('a' * $size) + "$me\far") }
    New-Item -Force 'HKCU:\Software\AppRecipesTest\UserFolder\Sub' | Out-Null
    Set-ItemProperty 'HKCU:\Software\AppRecipesTest\UserFolder' -Name Fine -Value 'C:\Games'
    Set-ItemProperty 'HKCU:\Software\AppRecipesTest\UserFolder\Sub' -Name Home -Value "$me\Here"
    Set-ItemProperty 'HKCU:\Software\AppRecipesTest\UserFolder\Sub' -Name Token -Value "$me\$secret"
    $found = & $Engine find-user-folder $search --registry 'HKCU\Software\AppRecipesTest\UserFolder' 2>&1 | Out-String
    Check "find-user-folder finds paths in text, in any case" ($LASTEXITCODE -eq 0 -and $found.Contains("plain.ini: text, 2 times, first $me\Saved"))
    Check "find-user-folder finds paths with / and \\" ($found -match 'escaped\.json: text, 2 times')
    Check "find-user-folder finds UTF-16 paths in binary files" ($found.Contains("wide.bin: binary, 1 time, first $me\wide"))
    Check "find-user-folder finds a path across two parts of a file once" ([regex]::Matches($found, 'border-\d+\.txt: text, 1 time,').Count -eq 2)
    Check "find-user-folder leaves out a longer user name and other values" ($found -notmatch 'longer\.ini' -and $found -notmatch 'Fine')
    Check "find-user-folder finds registry values and does not show a secret" ($found.Contains("Home: String, $me\Here") -and $found -match 'Token: String, not shown' -and $found -notmatch $secret)

    # Parts: what an install contains, such as two builds of a game, each with
    # its own save locations. A backup of one part has its own saves and the
    # shared ones. A backup of everything has a folder for each part.
    $partsRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $partsRecipe.name = 'Sample parts'
    $partsRecipe.writeRoots = @('{Root}\Parts')
    $partsRecipe.registryRoots = @()
    $partsRecipe.options = @(@{ id = 'second'; label = 'Second build'; default = $true })
    $partsRecipe | Add-Member parts @(
        @{ id = 'first'; label = 'First build'; folder = '{Root}\Parts\First' },
        @{ id = 'second'; label = 'Second build'; folder = '{Root}\Parts\Second'; when = 'second' }) -Force
    $partsRecipe.saves = @(
        @{ id = 'shared'; label = 'Shared saves'; path = '{Root}\Parts\Shared' },
        @{ id = 'first-settings'; label = 'First settings'; path = '{Root}\Parts\First\cfg'; part = 'first' },
        @{ id = 'second-settings'; label = 'Second settings'; path = '{Root}\Parts\Second\cfg'; part = 'second' })
    $partsRecipe.steps = @(@{ kind = 'folder'; path = '{Root}\Parts\First' })
    $partsPath = "$root\parts-recipe.json"; $partsRecipe | ConvertTo-Json -Depth 5 | Set-Content $partsPath
    foreach ($folder in 'Shared', 'First\cfg', 'Second\cfg') { New-Item -ItemType Directory -Force "$root\Parts\$folder" | Out-Null; Set-Content "$root\Parts\$folder\data.txt" $folder }
    $output = & $Engine backup-saves $partsPath --set "Root=$root" --part second --to "$root\part-backups" 2>&1 | Out-String
    $partBackup = Get-ChildItem "$root\part-backups" -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
    Check "a backup of one part is named after the part and has its saves and the shared ones" (
        $LASTEXITCODE -eq 0 -and $partBackup.Name -match 'Second build' -and
        (Test-Path "$($partBackup.FullName)\second-settings\data.txt") -and (Test-Path "$($partBackup.FullName)\shared\data.txt") -and
        -not (Test-Path "$($partBackup.FullName)\first-settings"))
    $output = & $Engine backup-saves $partsPath --set "Root=$root" --to "$root\all-backups" 2>&1 | Out-String
    $allBackup = Get-ChildItem "$root\all-backups" -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
    Check "a backup of everything has a folder for each part and one for the shared saves" (
        $LASTEXITCODE -eq 0 -and (Test-Path "$($allBackup.FullName)\First build\first-settings\data.txt") -and
        (Test-Path "$($allBackup.FullName)\Second build\second-settings\data.txt") -and (Test-Path "$($allBackup.FullName)\Shared\shared\data.txt"))
    $output = & $Engine backup-saves $partsPath --set "Root=$root" --part third --to "$root\part-backups" 2>&1 | Out-String
    Check "a backup of an unknown part is refused" ($LASTEXITCODE -ne 0 -and $output -match 'third')
    $partsRecipe.saves[1].part = 'missing'
    $partsRecipe | ConvertTo-Json -Depth 5 | Set-Content $partsPath
    $output = & $Engine backup-saves $partsPath --set "Root=$root" --to "$root\all-backups" 2>&1 | Out-String
    Check "a save location of an unknown part is refused" ($LASTEXITCODE -ne 0 -and $output -match 'missing')

    # The install record belongs to the recipe and its install location. Other
    # write folders, such as a Start menu folder, can change without losing it.
    $identityRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $identityRecipe.name = 'Sample identity'
    $identityRecipe.writeRoots = @('{Root}\Identity')
    $identityRecipe.registryRoots = @()
    $identityRecipe.options = @()
    $identityRecipe.steps = @(@{ kind = 'folder'; path = '{Root}\Identity\Made' })
    $identityPath = "$root\identity-recipe.json"; $identityRecipe | ConvertTo-Json -Depth 5 | Set-Content $identityPath
    New-Item -ItemType Directory "$root\Identity" | Out-Null
    $result = Install $identityPath $root
    $identityRecipe.writeRoots = @('{Root}\Identity', '{Root}\IdentityShortcuts')
    $identityRecipe | ConvertTo-Json -Depth 5 | Set-Content $identityPath
    $plan = & $Engine uninstall $identityPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the install record is found after the recipe gets another write folder" ($result.Code -eq 0 -and $plan -match '\(1 changes\)' -and $plan -match 'would undo 1 changes')
    $output = & $Engine uninstall $identityPath --set "Root=$root" --yes 2>&1 | Out-String

    # A program that keeps its settings directly in HKCU\Software\<Name>:
    # the recipe lists that exact key in "registryKeys" and may set values in
    # it, but no subkeys. A link handler for a custom scheme goes through the
    # urlProtocol step, never through registryRoots.
    $keysRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $keysRecipe.name = 'Sample keys'
    $keysRecipe.writeRoots = @('{Root}\Keys')
    $keysRecipe.registryRoots = @()
    $keysRecipe.options = @()
    $keysRecipe | Add-Member registryKeys @('HKCU\Software\AppRecipesTestKey') -Force
    $keysRecipe.steps = @(
        @{ kind = 'registry'; key = 'HKCU\Software\AppRecipesTestKey'; name = 'Path'; value = '{Root}\Keys' },
        @{ kind = 'urlProtocol'; scheme = 'apprecipestest'; description = 'App Recipes test'; command = '"{Root}\Keys\tool.exe" "%1"' })
    $keysPath = "$root\keys-recipe.json"; $keysRecipe | ConvertTo-Json -Depth 5 | Set-Content $keysPath
    $result = Install $keysPath $root
    $handler = 'HKCU:\Software\Classes\apprecipestest'
    Check "a recipe may set a value in a key listed in registryKeys" ($result.Code -eq 0 -and (Get-ItemProperty 'HKCU:\Software\AppRecipesTestKey').Path -eq "$root\Keys")
    Check "the urlProtocol step registers a link handler" (
        (Test-Path $handler) -and (Get-Item $handler).GetValue('') -eq 'URL:App Recipes test' -and (Get-Item $handler).GetValue('URL Protocol') -eq '' -and
        (Get-Item "$handler\shell\open\command").GetValue('') -eq "`"$root\Keys\tool.exe`" `"%1`"")
    $output = & $Engine uninstall $keysPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "the uninstall removes the key from registryKeys and the link handler" ($LASTEXITCODE -eq 0 -and -not (Test-Path 'HKCU:\Software\AppRecipesTestKey') -and -not (Test-Path $handler))
    $keysRecipe.steps = @(@{ kind = 'registry'; key = 'HKCU\Software\AppRecipesTestKey\Sub'; name = 'Path'; value = 'x' })
    $keysRecipe | ConvertTo-Json -Depth 5 | Set-Content $keysPath
    $output = & $Engine $keysPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "a key in registryKeys allows no subkeys" ($LASTEXITCODE -ne 0 -and $output -match 'outside')
    $keysRecipe.steps = @(@{ kind = 'urlProtocol'; scheme = 'http'; description = 'Web'; command = 'x.exe "%1"' })
    $keysRecipe | ConvertTo-Json -Depth 5 | Set-Content $keysPath
    $output = & $Engine $keysPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the urlProtocol step refuses a scheme of Windows or the web" ($LASTEXITCODE -ne 0 -and $output -match 'http')

    # The compatibility step changes only the scaling of one program, and the
    # uninstall puts back the other options that were there.
    $layers = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers'
    $newGame = "$root\Keys\new.exe"; $oldGame = "$root\Keys\old.exe"; $crashedGame = "$root\Keys\crashed.exe"
    if (-not (Test-Path $layers)) { New-Item $layers -Force | Out-Null }
    try {
        Set-ItemProperty $layers $oldGame '~ WIN7RTM DPIUNAWARE'
        Set-ItemProperty $layers $crashedGame '$ IgnoreFreeLibrary<sample>'
        $keysRecipe.steps = @(
            @{ kind = 'compatibility'; program = '{Root}\Keys\new.exe'; dpiScaling = 'application' },
            @{ kind = 'compatibility'; program = '{Root}\Keys\old.exe'; dpiScaling = 'application' },
            @{ kind = 'compatibility'; program = '{Root}\Keys\crashed.exe'; dpiScaling = 'application' })
        $keysRecipe | ConvertTo-Json -Depth 5 | Set-Content $keysPath
        $result = Install $keysPath $root
        Check "the compatibility step sets the scaling of a program" ($result.Code -eq 0 -and (Get-Item $layers).GetValue($newGame) -eq '~ HIGHDPIAWARE')
        Check "the compatibility step keeps the other options of a program" ((Get-Item $layers).GetValue($oldGame) -eq '~ WIN7RTM HIGHDPIAWARE')
        Check "the compatibility step keeps the options that Windows set" ((Get-Item $layers).GetValue($crashedGame) -eq '$~ IgnoreFreeLibrary<sample> HIGHDPIAWARE')
        $output = & $Engine uninstall $keysPath --set "Root=$root" --yes 2>&1 | Out-String
        Check "the uninstall puts back the compatibility options" ($LASTEXITCODE -eq 0 -and $null -eq (Get-Item $layers).GetValue($newGame) -and (Get-Item $layers).GetValue($oldGame) -eq '~ WIN7RTM DPIUNAWARE' -and
            (Get-Item $layers).GetValue($crashedGame) -eq '$ IgnoreFreeLibrary<sample>')
        $keysRecipe.steps = @(@{ kind = 'compatibility'; program = 'C:\Windows\notepad.exe'; dpiScaling = 'application' })
        $keysRecipe | ConvertTo-Json -Depth 5 | Set-Content $keysPath
        $output = & $Engine $keysPath --set "Root=$root" --dry-run 2>&1 | Out-String
        Check "the compatibility step refuses a program outside the write roots" ($LASTEXITCODE -ne 0 -and $output -match 'outside')
    }
    finally { $newGame, $oldGame, $crashedGame | ForEach-Object { Remove-ItemProperty $layers $_ -ErrorAction SilentlyContinue } }

    # An identical file that is already there: the install takes it over
    # without touching it, and the uninstall removes it.
    New-Item -ItemType Directory "$root\Adopt\plugins" | Out-Null
    Copy-Item "$PSScriptRoot\sample\payload\mods\plugins\mod.asi" "$root\Adopt\plugins\mod.asi"
    $adoptedId = FileId "$root\Adopt\plugins\mod.asi"
    $adoptRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $adoptRecipe.name = 'Sample adopt'
    $adoptRecipe.writeRoots = @('{Root}\Adopt')
    $adoptRecipe.options = @()
    $adoptRecipe.steps = @(@{ kind = 'files'; from = '{Payload}\mods\plugins'; to = '{Root}\Adopt\plugins'; mode = 'link' })
    $adoptPath = "$root\adopt-recipe.json"; $adoptRecipe | ConvertTo-Json -Depth 5 | Set-Content $adoptPath
    $plan = & $Engine $adoptPath --set "Root=$root" --payload "$PSScriptRoot\sample\payload" --dry-run 2>&1 | Out-String
    Check "the plan takes over an identical file that is already there" ($plan -match '1 identical files? to record as installed')
    $result = Install $adoptPath $root
    Check "the install leaves an identical file that is already there untouched" ($result.Code -eq 0 -and (FileId "$root\Adopt\plugins\mod.asi") -eq $adoptedId)
    $output = & $Engine uninstall $adoptPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "the uninstall removes an identical file that the install took over" ($LASTEXITCODE -eq 0 -and -not (Test-Path "$root\Adopt\plugins\mod.asi"))

    # A shortcut that replaces an existing one: the plan says so, and the
    # uninstall puts the old one back and keeps no copy of it.
    New-Item -ItemType Directory "$root\Shortcuts" | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $old = $shell.CreateShortcut("$root\Shortcuts\Play.lnk"); $old.TargetPath = "$env:WINDIR\notepad.exe"; $old.Save()
    $shortcutRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $shortcutRecipe.name = 'Sample shortcut'
    $shortcutRecipe.writeRoots = @('{Root}\Shortcuts')
    $shortcutRecipe.options = @()
    $shortcutRecipe.steps = @(@{ kind = 'shortcut'; path = '{Root}\Shortcuts\Play.lnk'; target = "$env:WINDIR\regedit.exe" })
    $shortcutPath = "$root\shortcut-recipe.json"; $shortcutRecipe | ConvertTo-Json -Depth 5 | Set-Content $shortcutPath
    $plan = & $Engine $shortcutPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the plan says that a shortcut replaces an existing one" ($plan -match 'Play\.lnk -> .*\(would replace\)')
    $result = Install $shortcutPath $root
    $output = & $Engine uninstall $shortcutPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "the uninstall puts back a replaced shortcut" ($LASTEXITCODE -eq 0 -and $shell.CreateShortcut("$root\Shortcuts\Play.lnk").TargetPath -like '*notepad.exe')
    Check "the uninstall keeps no copy of a shortcut it put back" (
        @(Get-ChildItem $stateBackups -Directory -Filter 'Sample-shortcut-*' -ErrorAction SilentlyContinue | Where-Object { $_.CreationTime -ge $testStart }).Count -eq 0)

    # Large files: compressed data that waits in the work folder, and data
    # that we store because it does not shrink.
    $bigPayload = "$root\big-payload"
    New-Item -ItemType Directory -Force "$bigPayload\mods" | Out-Null
    $random = New-Object byte[] (40MB); (New-Object Random 7).NextBytes($random); [IO.File]::WriteAllBytes("$bigPayload\mods\random.bin", $random)
    [IO.File]::WriteAllBytes("$bigPayload\mods\text.txt", [Text.Encoding]::ASCII.GetBytes(('compressible line ' * 2400000)))
    $bigRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $bigRecipe.name = 'Sample big'
    $bigRecipe.steps = @(@{ kind = 'folder'; path = '{Root}\Big' })
    New-Item -ItemType Directory -Force "$root\big-recipe", "$root\big" | Out-Null
    $bigRecipe | ConvertTo-Json -Depth 5 | Set-Content "$root\big-recipe\recipe.json"
    $output = & $Engine pack "$root\big-recipe\recipe.json" --payload $bigPayload --out "$root\big\setup.exe" 2>&1 | Out-String
    $output = & "$root\big\setup.exe" --extract "$root\big-extracted" 2>&1 | Out-String
    Check "a setup with large files unpacks to the same files" (
        $LASTEXITCODE -eq 0 -and
        (Get-FileHash "$root\big-extracted\payload\mods\random.bin").Hash -eq (Get-FileHash "$bigPayload\mods\random.bin").Hash -and
        (Get-FileHash "$root\big-extracted\payload\mods\text.txt").Hash -eq (Get-FileHash "$bigPayload\mods\text.txt").Hash)
    Check "the setup with large files compresses what shrinks" ((Get-Item "$root\big\setup.zip").Length -lt 50MB)
    Check "pack leaves no work folder" (
        -not (Get-ChildItem "$root\big" -Force | Where-Object Name -like '*.work') -and
        -not (Get-ChildItem $env:TEMP -Directory -Filter 'AppRecipes-pack-*' | Where-Object { $_.CreationTime -ge $testStart }))

    # Pack: one setup file with the engine, the recipe folder and the payload.
    # We pack a copy of the sample recipe without its registry steps, with a
    # private folder next to it that must stay out of the setup.
    $packRecipeDir = "$root\pack-recipe"
    New-Item -ItemType Directory -Force "$packRecipeDir\private" | Out-Null
    Set-Content "$packRecipeDir\private\key.txt" $secret
    $packRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $packRecipe.name = 'Sample packed'
    $packRecipe | Add-Member parts @(@{ id = 'build'; label = 'The build'; folder = '{Build}' }) -Force
    $packRecipe.steps = @($packRecipe.steps | Where-Object { $_.kind -ne 'registry' }) + @(
        @{ kind = 'maintenanceTool'; folder = '{Root}\Tool'; shortcut = '{Root}\Saves and uninstall.lnk' })
    # The icon of the recipe, taken from a program file.
    $output = & $Engine icon $Engine --out "$root\engine-icon.png" 2>&1 | Out-String
    Add-Type -AssemblyName System.Drawing
    $iconImage = if (Test-Path "$root\engine-icon.png") { [Drawing.Image]::FromFile("$root\engine-icon.png") }
    Check "the icon command saves the icon of a program as a PNG file" ($LASTEXITCODE -eq 0 -and $iconImage -and $iconImage.Width -ge 48)
    if ($iconImage) { $iconImage.Dispose() }
    # A red square as the icon of the recipe, so we can recognise it in the setup file.
    $red = New-Object Drawing.Bitmap 64, 64
    $graphics = [Drawing.Graphics]::FromImage($red); $graphics.Clear([Drawing.Color]::Red); $graphics.Dispose()
    $red.Save("$packRecipeDir\icon.png", [Drawing.Imaging.ImageFormat]::Png); $red.Dispose()
    $packRecipe | Add-Member icon 'icon.png' -Force
    $packRecipe | Add-Member icon 'missing.png' -Force
    $packRecipe | ConvertTo-Json -Depth 5 | Set-Content "$packRecipeDir\recipe.json"
    $output = & $Engine "$packRecipeDir\recipe.json" --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "a recipe whose icon file is missing is refused" ($LASTEXITCODE -ne 0 -and $output -match 'missing\.png')
    $packRecipe.icon = 'icon.png'
    # What the install contains, written to CONTENTS.md next to the maintenance tool.
    $packRecipe | Add-Member contents @(
        @{ name = 'Sample Fix'; version = '2.1'; date = '2026-11-02'; author = 'Someone'; source = 'https://example.com/sample-fix'
           download = 'https://example.com/sample-fix/download'; file = 'sample-fix-2.1.zip'; sha256 = ('cd' * 32); license = 'MIT'
           description = 'Fixes a sample.'; changes = @('Four instructions replaced by NOP so it leaves the weapon switch alone', 'ControlsSet = 2 in its settings')
           usage = @('F4 opens its editor in the game') },
        @{ name = 'Sample User Data'; version = '1.0'; when = 'userData'; description = 'Only with the option.' }) -Force
    $packRecipe | ConvertTo-Json -Depth 5 | Set-Content "$packRecipeDir\recipe.json"
    Set-Content "$packRecipeDir\readme.txt" "notes"
    $setup = "$root\setup.exe"
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload "$PSScriptRoot\sample\payload" --out $setup 2>&1 | Out-String
    Check "pack writes the program, the data archive and the user archive" (
        $LASTEXITCODE -eq 0 -and (Test-Path $setup) -and (Test-Path "$root\setup.zip") -and (Test-Path "$root\setup.user.zip"))
    $output = & $Engine icon $setup --out "$root\setup-icon.png" 2>&1 | Out-String
    $setupIcon = if (Test-Path "$root\setup-icon.png") { New-Object Drawing.Bitmap "$root\setup-icon.png" }
    $centre = if ($setupIcon) { $setupIcon.GetPixel([int]($setupIcon.Width / 2), [int]($setupIcon.Height / 2)) }
    Check "the setup file has the icon of the recipe" ($centre -and $centre.R -gt 200 -and $centre.G -lt 50 -and $centre.B -lt 50)
    if ($setupIcon) { $setupIcon.Dispose() }

    # Both archives are standard zip archives that end with our marker.
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    function Get-ZipNames([string]$path) {
        $zip = [IO.Compression.ZipFile]::OpenRead($path)
        try { @($zip.Entries | ForEach-Object FullName) } finally { $zip.Dispose() }
    }
    function Get-Marker([string]$path) {
        $bytes = [IO.File]::ReadAllBytes($path)
        [Text.Encoding]::ASCII.GetString($bytes, $bytes.Length - 16, 16)
    }
    $dataNames = Get-ZipNames "$root\setup.zip"
    $userNames = Get-ZipNames "$root\setup.user.zip"
    Check "both archives end with the pack marker" ((Get-Marker "$root\setup.zip") -eq 'APPRECIPES-PACK2' -and (Get-Marker "$root\setup.user.zip") -eq 'APPRECIPES-PACK2')
    Check "the user archive has the recipe, its other files and the copied payload files" (
        ($userNames -contains 'recipe/recipe.json') -and ($userNames -contains 'recipe/readme.txt') -and
        ($userNames -contains 'payload/saves/slot1.sav') -and ($userNames -contains 'user-manifest.txt') -and -not ($userNames -contains 'payload/mods/plugins/mod.asi'))
    Check "the data archive has the linked payload files, the manifest and the readme" (
        ($dataNames -contains 'payload/mods/plugins/mod.asi') -and ($dataNames -contains 'manifest.txt') -and ($dataNames -contains 'README.txt') -and
        -not ($dataNames -contains 'payload/saves/slot1.sav') -and -not ($dataNames | Where-Object { $_ -like 'recipe/*' }))
    Check "the setup leaves out the private folder" (-not (($dataNames + $userNames) | Where-Object { $_ -like '*private*' }))
    Check "the setup program is the plain program with an icon" ([Text.Encoding]::ASCII.GetString(([IO.File]::ReadAllBytes($setup))[-16..-1]) -notlike 'APPRECIPES-PACK*')
    $setupPrompt = (& $setup agent --print) -join "`n"
    Check "the agent prompt of a setup file is for installing that setup" (
        $setupPrompt -match '^I want to install an app with [^\n]+\.\n' -and $setupPrompt.Contains("I want to install the setup file `"$setup`".") -and $setupPrompt.Contains('# Installing an app with '))
    Set-Content "$root\not-a-setup.exe" 'something else'
    $result = & $Engine pack "$packRecipeDir\recipe.json" --payload "$PSScriptRoot\sample\payload" --out "$root\not-a-setup.exe" 2>&1 | Out-String
    Check "pack never writes over a file that is not a setup" ($LASTEXITCODE -ne 0 -and (Get-Content "$root\not-a-setup.exe") -eq 'something else')

    # Without running the setup: Windows tar extracts it like any zip archive.
    $tarOut = "$root\tar-out"
    New-Item -ItemType Directory $tarOut | Out-Null
    & "$env:SystemRoot\System32\tar.exe" -xf "$root\setup.zip" -C $tarOut 2>&1 | Out-Null
    $dataCode = $LASTEXITCODE
    & "$env:SystemRoot\System32\tar.exe" -xf "$root\setup.user.zip" -C $tarOut 2>&1 | Out-Null
    Check "Windows tar extracts both archives" (
        $dataCode -eq 0 -and $LASTEXITCODE -eq 0 -and (Get-Content "$tarOut\payload\mods\plugins\mod.asi") -eq 'mod' -and
        (Test-Path "$tarOut\recipe\recipe.json") -and (Test-Path "$tarOut\payload\saves\slot1.sav"))

    # With the setup: --extract unpacks and checks everything, and installs nothing.
    $extractOut = "$root\extract-out"
    $output = & $setup --extract $extractOut 2>&1 | Out-String
    Check "--extract unpacks the recipe, the payload and the manifest" (
        $LASTEXITCODE -eq 0 -and (Test-Path "$extractOut\recipe\readme.txt") -and (Test-Path "$extractOut\payload\mods\plugins\mod.asi") -and
        (Test-Path "$extractOut\payload\saves\slot1.sav") -and (Test-Path "$extractOut\manifest.txt") -and (Test-Path "$extractOut\user-manifest.txt") -and
        $output -match 'Nothing was installed' -and
        (Get-Content "$extractOut\README.txt" -Raw) -match '--extract' -and (Get-Content "$extractOut\README.txt" -Raw) -match 'in recipe\\recipe\.json\.')
    $output = & $setup --extract $extractOut 2>&1 | Out-String
    Check "--extract never writes into an existing folder" ($LASTEXITCODE -ne 0)

    # A damaged setup file stops with a clear message and leaves nothing unpacked.
    $damaged = "$root\damaged.exe"
    Copy-Item $setup $damaged
    Copy-Item "$root\setup.user.zip" "$root\damaged.user.zip"
    $copy = [IO.File]::ReadAllBytes("$root\setup.zip")
    $dataStart = 30 + 'payload/mods/plugins/mod.asi'.Length + 20
    $copy[$dataStart] = $copy[$dataStart] -bxor 0xFF
    [IO.File]::WriteAllBytes("$root\damaged.zip", $copy)
    $unpackedBeforeDamaged = @(Get-ChildItem (Join-Path $stateDirectory 'unpack') -Directory -ErrorAction SilentlyContinue).Count
    $output = & $damaged --set "Root=$root\damaged-root" --no-options --dry-run 2>&1 | Out-String
    Check "a damaged setup file stops with a clear message" ($LASTEXITCODE -eq 1 -and $output -match 'damaged')
    Check "a damaged setup file leaves nothing unpacked" (@(Get-ChildItem (Join-Path $stateDirectory 'unpack') -Directory -ErrorAction SilentlyContinue).Count -eq $unpackedBeforeDamaged)

    # Updating a setup in place: new and changed files go after the end of
    # the data archive, and the data before it stays as it was.
    $updatePayload = "$root\update-payload"
    Copy-Item "$PSScriptRoot\sample\payload" $updatePayload -Recurse
    Set-Content "$updatePayload\mods\keep.txt" 'stays the same'
    Set-Content "$updatePayload\mods\gone.txt" 'removed later'
    New-Item -ItemType Directory "$root\update" | Out-Null
    $updateSetup = "$root\update\setup.exe"
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup 2>&1 | Out-String
    $before = [IO.File]::ReadAllBytes("$root\update\setup.zip")
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup 2>&1 | Out-String
    Check "packing an unchanged payload leaves the data archive as it is" (
        $LASTEXITCODE -eq 0 -and (Get-FileHash "$root\update\setup.zip").Hash -eq ((Get-FileHash -InputStream (New-Object IO.MemoryStream (,$before))).Hash))
    Set-Content "$updatePayload\mods\plugins\mod.asi" 'changed mod'
    Set-Content "$updatePayload\mods\new.txt" 'new file'
    Remove-Item "$updatePayload\mods\gone.txt"
    Set-Content "$updatePayload\saves\slot1.sav" 'new save'
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup 2>&1 | Out-String
    $after = [IO.File]::ReadAllBytes("$root\update\setup.zip")
    $prefixSame = $after.Length -gt $before.Length
    for ($i = 0; $prefixSame -and $i -lt $before.Length - 200; $i++) { if ($before[$i] -ne $after[$i]) { $prefixSame = $false } }
    Check "an update writes only after the end of the data archive" ($LASTEXITCODE -eq 0 -and $output -match '1 new or changed|2 new or changed' -and $prefixSame)
    $output = & $updateSetup --extract "$root\update-out" 2>&1 | Out-String
    Check "an updated setup has the new files and not the removed one" (
        $LASTEXITCODE -eq 0 -and (Get-Content "$root\update-out\payload\mods\plugins\mod.asi") -eq 'changed mod' -and
        (Get-Content "$root\update-out\payload\mods\new.txt") -eq 'new file' -and (Get-Content "$root\update-out\payload\mods\keep.txt") -eq 'stays the same' -and
        -not (Test-Path "$root\update-out\payload\mods\gone.txt") -and (Get-Content "$root\update-out\payload\saves\slot1.sav") -eq 'new save')
    $updatedNames = & "$env:SystemRoot\System32\tar.exe" -tf "$root\update\setup.zip"
    Check "Windows tar reads an updated data archive" ($LASTEXITCODE -eq 0 -and ($updatedNames -contains 'payload/mods/new.txt') -and -not ($updatedNames -contains 'payload/mods/gone.txt'))

    # An update that was killed leaves bytes after the end and a note with the
    # old length. The next pack cuts the archive back first.
    $goodLength = (Get-Item "$root\update\setup.zip").Length
    Set-Content "$root\update\setup.zip.update" $goodLength
    $stream = [IO.File]::Open("$root\update\setup.zip", 'Open', 'ReadWrite'); $stream.Seek(0, 'End') | Out-Null
    $stream.Write((New-Object byte[] 5000), 0, 5000); $stream.Dispose()
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup 2>&1 | Out-String
    Check "pack repairs a data archive after an update that was killed" (
        $LASTEXITCODE -eq 0 -and $output -match 'did not finish' -and (Get-Item "$root\update\setup.zip").Length -eq $goodLength -and
        -not (Test-Path "$root\update\setup.zip.update"))

    # Compacting copies the entries in use into a new archive without the unused space.
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup --compact 2>&1 | Out-String
    $compacted = (Get-Item "$root\update\setup.zip").Length
    $output2 = & $updateSetup --extract "$root\compact-out" 2>&1 | Out-String
    Check "--compact removes the unused space and keeps every file" (
        $LASTEXITCODE -eq 0 -and $compacted -lt $goodLength -and (Get-Content "$root\compact-out\payload\mods\plugins\mod.asi") -eq 'changed mod' -and
        (Get-Content "$root\compact-out\payload\mods\new.txt") -eq 'new file')
    # A file of random data does not compress, so replacing it leaves its
    # whole size unused: over 16 MB and over a quarter of the archive.
    $random = New-Object byte[] (20MB); (New-Object Random 3).NextBytes($random); [IO.File]::WriteAllBytes("$updatePayload\mods\big.bin", $random)
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup 2>&1 | Out-String
    Check "a small change does not compact the data archive" ($LASTEXITCODE -eq 0 -and $output -notmatch 'unused space')
    $random[0] = $random[0] -bxor 1; [IO.File]::WriteAllBytes("$updatePayload\mods\big.bin", $random)
    $output = & $Engine pack "$packRecipeDir\recipe.json" --payload $updatePayload --out $updateSetup 2>&1 | Out-String
    Check "pack compacts the data archive by itself when a quarter of it and 16 MB are unused" (
        $LASTEXITCODE -eq 0 -and $output -match 'unused space' -and (Get-Item "$root\update\setup.zip").Length -lt 22MB)

    # Setups of an older version: one archive with the marker APPRECIPES-PACK1,
    # in the program file or next to it. We build both forms as the old pack did.
    function New-OldArchive([string]$path) {
        $stream = [IO.File]::Create($path)
        $zip = New-Object IO.Compression.ZipArchive ($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        $manifest = New-Object Text.StringBuilder
        $files = @(@('recipe/recipe.json', "$packRecipeDir\recipe.json"), @('recipe/readme.txt', "$packRecipeDir\readme.txt"), @('recipe/icon.png', "$packRecipeDir\icon.png"),
            @('payload/mods/plugins/mod.asi', "$PSScriptRoot\sample\payload\mods\plugins\mod.asi"), @('payload/saves/slot1.sav', "$PSScriptRoot\sample\payload\saves\slot1.sav"))
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file[1], $file[0]) | Out-Null
            [void]$manifest.Append("$((Get-FileHash $file[1] -Algorithm SHA256).Hash)  $($file[0])`n")
        }
        $entry = $zip.CreateEntry('manifest.txt'); $writer = New-Object IO.StreamWriter ($entry.Open()); $writer.Write($manifest.ToString()); $writer.Dispose()
        $zip.Dispose(); $stream.Dispose()
    }
    function Add-OldTrailer([string]$path, [long]$start) {
        $bytes = [IO.File]::ReadAllBytes($path)
        $bytes[$bytes.Length - 2] = 32; $bytes[$bytes.Length - 1] = 0
        $length = $bytes.Length - $start
        $trailer = [BitConverter]::GetBytes([long]$start) + [BitConverter]::GetBytes([long]$length) + [Text.Encoding]::ASCII.GetBytes('APPRECIPES-PACK1')
        [IO.File]::WriteAllBytes($path, [byte[]]($bytes + $trailer))
    }
    New-Item -ItemType Directory "$root\old-two", "$root\old-one" | Out-Null
    Copy-Item $Engine "$root\old-two\setup.exe"
    New-OldArchive "$root\old-two\setup.zip"
    Add-OldTrailer "$root\old-two\setup.zip" 0
    New-OldArchive "$root\old-one-archive.zip"
    $programBytes = [IO.File]::ReadAllBytes($Engine)
    [IO.File]::WriteAllBytes("$root\old-one\setup.exe", [byte[]]($programBytes + [IO.File]::ReadAllBytes("$root\old-one-archive.zip")))
    Add-OldTrailer "$root\old-one\setup.exe" $programBytes.Length
    foreach ($form in 'old-two', 'old-one') {
        $output = & "$root\$form\setup.exe" --extract "$root\$form-out" 2>&1 | Out-String
        Check "a setup of an older version ($form) still extracts" ($LASTEXITCODE -eq 0 -and (Get-Content "$root\$form-out\payload\mods\plugins\mod.asi") -eq 'mod')
        $output = & $Engine convert "$root\$form\setup.exe" --out "$root\$form-converted\setup.exe" 2>&1 | Out-String
        $convertedUser = if (Test-Path "$root\$form-converted\setup.user.zip") { Get-ZipNames "$root\$form-converted\setup.user.zip" } else { @() }
        $convertedData = if (Test-Path "$root\$form-converted\setup.zip") { Get-ZipNames "$root\$form-converted\setup.zip" } else { @() }
        Check "convert writes the three files of this version ($form)" (
            $LASTEXITCODE -eq 0 -and ($convertedUser -contains 'recipe/recipe.json') -and ($convertedUser -contains 'payload/saves/slot1.sav') -and
            ($convertedData -contains 'payload/mods/plugins/mod.asi') -and -not ($convertedData -contains 'payload/saves/slot1.sav'))
        $output = & "$root\$form-converted\setup.exe" --extract "$root\$form-converted-out" 2>&1 | Out-String
        Check "a converted setup extracts and checks every file ($form)" (
            $LASTEXITCODE -eq 0 -and (Get-Content "$root\$form-converted-out\payload\mods\plugins\mod.asi") -eq 'mod' -and
            (Get-Content "$root\$form-converted-out\payload\saves\slot1.sav") -eq 'save')
    }

    Rename-Item "$root\update\setup.zip" 'moved.zip'
    $output = & $updateSetup --dry-run 2>&1 | Out-String
    Check "without its archives, the program does not act as a setup" ($LASTEXITCODE -ne 0 -and $output -match 'No recipe')

    # Pack onto a network share. a file server and the Windows file server refuse the
    # NTFS-only delete flags, so we reach our own test folder through the
    # administrative share of its drive, which goes through the file server.
    $shareFolder = "\\localhost\$($root.Substring(0, 1))$" + $root.Substring(2) + '\share-pack'
    New-Item -ItemType Directory -Force "$root\share-pack" | Out-Null
    if (Test-Path -LiteralPath $shareFolder) {
        $output = & $Engine pack "$packRecipeDir\recipe.json" --payload "$PSScriptRoot\sample\payload" --out "$shareFolder\setup.exe" 2>&1 | Out-String
        Check "pack onto a network share finishes and removes its temporary files" (
            $LASTEXITCODE -eq 0 -and (Test-Path "$root\share-pack\setup.exe") -and
            @(Get-ChildItem "$root\share-pack" -Force | Where-Object Name -like '*.partial*').Count -eq 0)
    }
    else { Write-Host "SKIP  pack onto a network share: $shareFolder is not reachable" -ForegroundColor Yellow }

    # Unpack folders left by a setup that was killed: we delete exactly those whose lock nobody holds.
    $unpackRoot = Join-Path $stateDirectory 'unpack'
    $tag = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $stale = "$unpackRoot\test-stale-$tag"; $active = "$unpackRoot\test-active-$tag"
    $fresh = "$unpackRoot\test-fresh-$tag"; $old = "$unpackRoot\test-old-$tag"
    foreach ($folder in $stale, $active, $fresh, $old) { New-Item -ItemType Directory -Force "$folder\payload" | Out-Null; Set-Content "$folder\payload\file.txt" 'x' }
    Set-Content "$stale\.lock" ''; Set-Content "$active\.lock" ''
    (Get-Item $old).CreationTime = (Get-Date).AddDays(-2)
    $held = [IO.File]::Open("$active\.lock", 'Open', 'ReadWrite', 'None')
    try { $output = & $Engine --help 2>&1 | Out-String } finally { $held.Dispose() }
    Check "a folder whose lock nobody holds is deleted at startup" (-not (Test-Path $stale))
    Check "a folder whose lock is held stays" (Test-Path "$active\payload\file.txt")
    Check "a recent folder without a lock stays" (Test-Path "$fresh\payload\file.txt")
    Check "an old folder without a lock is deleted" (-not (Test-Path $old))
    foreach ($folder in $active, $fresh) { Remove-TestTree $folder }

    # Install with the setup file into a new location, then uninstall.
    $unpackRoot = Join-Path $stateDirectory 'unpack'
    $unpackedBefore = @(Get-ChildItem $unpackRoot -Directory -ErrorAction SilentlyContinue).Count
    $packRoot = "$root\packed"
    New-Item -ItemType Directory -Force "$packRoot\Original\data" | Out-Null
    Copy-Item "$root\Original\*" "$packRoot\Original" -Recurse -Force
    $output = & $setup --set "Root=$packRoot" --set "Secrets=$root\private" --no-options --yes 2>&1 | Out-String
    Check "the setup file installs" ($LASTEXITCODE -eq 0 -and (Test-Path "$packRoot\Build\plugins\mod.asi"))
    Check "the installed file is the only name left after the unpacked folder is deleted" ((& fsutil hardlink list "$packRoot\Build\plugins\mod.asi" | Measure-Object).Count -eq 1)
    Check "the setup file deletes its unpacked folder" (@(Get-ChildItem $unpackRoot -Directory -ErrorAction SilentlyContinue).Count -eq $unpackedBefore)
    $output = & $setup --set "Root=$packRoot" --set "Secrets=$root\private" --no-options --yes 2>&1 | Out-String
    Check "the setup file runs again" ($LASTEXITCODE -eq 0)
    # The maintenance tool: the plain program, the recipe and installed.json, never the setup archive.
    $tool = "$packRoot\Tool\AppRecipes.exe"
    Check "the maintenance tool is the program of the setup without its archive" ((Test-Path $tool) -and (Get-Item $tool).Length -eq (Get-Item $setup).Length)
    Check "the maintenance tool knows the install location" ((Get-Content "$packRoot\Tool\installed.json" -Raw) -match [regex]::Escape(($packRoot -replace '\\', '\\')))
    Check "the maintenance tool has a shortcut" (Test-Path "$packRoot\Saves and uninstall.lnk")
    $contentsFile = Get-Content "$packRoot\Tool\CONTENTS.md" -Raw -ErrorAction SilentlyContinue
    Check "the maintenance tool lists the contents with version, source, file, SHA-256 and license" (
        $contentsFile -match 'Sample Fix' -and $contentsFile -match '2\.1' -and $contentsFile -match '2026-11-02' -and $contentsFile -match 'sample-fix-2\.1\.zip' -and
        $contentsFile -match ('cd' * 32) -and $contentsFile -match 'MIT' -and $contentsFile -match 'example\.com/sample-fix/download')
    Check "the guide starts with how to use the add-ons" ($contentsFile -match '(?s)How to use.*F4 opens its editor in the game.*## Sample Fix')
    Check "the contents list names our own changes to an add-on" ($contentsFile -match 'Our changes' -and $contentsFile -match 'leaves the weapon switch alone' -and $contentsFile -match 'ControlsSet = 2')
    Check "the contents list leaves out what belongs to an option that is not installed" ($contentsFile -and $contentsFile -notmatch 'Sample User Data')
    Check "the maintenance tool has the icon of the recipe" (Test-Path "$packRoot\Tool\icon.png")
    $output = & $Engine icon $tool --out "$root\tool-icon.png" 2>&1 | Out-String
    $toolIcon = if (Test-Path "$root\tool-icon.png") { New-Object Drawing.Bitmap "$root\tool-icon.png" }
    $centre = if ($toolIcon) { $toolIcon.GetPixel([int]($toolIcon.Width / 2), [int]($toolIcon.Height / 2)) }
    Check "the maintenance tool program shows the icon of the recipe" ($centre -and $centre.R -gt 200 -and $centre.G -lt 50)
    if ($toolIcon) { $toolIcon.Dispose() }
    # update-tool: a newer recipe reaches the maintenance tool of an install without a new install.
    $packRecipe.notes = @('A note from a newer recipe.')
    $packRecipe | ConvertTo-Json -Depth 5 | Set-Content "$packRecipeDir\recipe.json"
    $output = & $Engine update-tool "$packRecipeDir\recipe.json" 2>&1 | Out-String
    Check "update-tool brings a newer recipe into the maintenance tool" ($LASTEXITCODE -eq 0 -and (Get-Content "$packRoot\Tool\recipe.json" -Raw) -match 'A note from a newer recipe')
    $output = & $tool --yes 2>&1 | Out-String
    Check "the maintenance tool refuses to install" ($LASTEXITCODE -ne 0 -and $output -match 'maintenance tool')
    $output = & $tool backup-saves --to "$root\tool-backup" 2>&1 | Out-String
    Check "the maintenance tool backs up the saves" ($LASTEXITCODE -eq 0 -and @(Get-ChildItem "$root\tool-backup" -Recurse -Filter settings.ini).Count -eq 1)
    $apps = & $Engine apps 2>&1 | Out-String
    Check "the list of installed apps shows an install with a maintenance tool" ($LASTEXITCODE -eq 0 -and $apps.Contains($packRoot))
    Check "the list of installed apps shows the parts of an app with their folders" ($apps -match "part: The build: $([regex]::Escape("$packRoot\Build"))")
    $output = & $tool uninstall --yes 2>&1 | Out-String
    Check "the uninstall from the maintenance tool removes everything, the tool too" (
        $LASTEXITCODE -eq 0 -and -not (Test-Path "$packRoot\Build") -and -not (Test-Path "$packRoot\Base") -and
        -not (Test-Path "$packRoot\Tool") -and -not (Test-Path "$packRoot\Saves and uninstall.lnk") -and (Test-Path "$packRoot\Original\game.exe"))
    Check "the uninstall moves the running tool to the backups" ($output -match 'move this running program')
    Check "the list of installed apps no longer shows an uninstalled app" (-not (& $Engine apps 2>&1 | Out-String).Contains($packRoot))

    # Capture: draft a recipe from a clean and a modded folder and a registry key.
    $clean = "$root\capture\clean"; $modded = "$root\capture\modded"; $captured = "$root\capture\draft"
    New-Item -ItemType Directory -Force "$clean\sub", "$modded\sub", "$modded\saves" | Out-Null
    Set-Content "$clean\settings.ini" "original"
    Set-Content "$clean\sub\data.dat" "data"
    Set-Content "$clean\removed.txt" "gone in the mod"
    Set-Content "$modded\settings.ini" "modded"
    cmd /c mklink /H "$modded\sub\data.dat" "$clean\sub\data.dat" | Out-Null
    Set-Content "$modded\mod.asi" "mod"
    Set-Content "$modded\paths.ini" "Saves=$env:USERPROFILE\Saves"
    cmd /c mklink /J "$modded\SAVE" "$modded\saves" | Out-Null
    $captureKey = 'HKCU\Software\AppRecipesTest\Capture'
    New-Item "HKCU:\Software\AppRecipesTest\Capture\ergc" -Force | Out-Null
    Set-ItemProperty "HKCU:\Software\AppRecipesTest\Capture" -Name InstallDir -Value $modded
    New-ItemProperty "HKCU:\Software\AppRecipesTest\Capture" -Name Size -Value 120 -PropertyType DWord -Force | Out-Null
    Set-ItemProperty "HKCU:\Software\AppRecipesTest\Capture\ergc" -Name '(default)' -Value $secret
    $output = & $Engine capture --clean $clean --modded $modded --out $captured --name 'Sample capture' --registry $captureKey 2>&1 | Out-String
    $draftText = Get-Content "$captured\recipe.json" -Raw -ErrorAction SilentlyContinue
    Check "capture writes a draft recipe" ($LASTEXITCODE -eq 0 -and $draftText)
    Check "capture puts only added and changed files in the payload" (
        (Test-Path "$captured\payload\mods\settings.ini") -and (Test-Path "$captured\payload\mods\mod.asi") -and
        -not (Test-Path "$captured\payload\mods\sub\data.dat"))
    Check "captured payload files are hard links to the modded files" ((FileId "$captured\payload\mods\mod.asi") -eq (FileId "$modded\mod.asi"))
    Check "capture does not follow a junction" (-not (Test-Path "$captured\payload\mods\SAVE"))
    $draft = $draftText | ConvertFrom-Json
    Check "capture records a junction as a junction step" (@($draft.steps | Where-Object { $_.kind -eq 'junction' -and $_.target -eq '{Target}\saves' }).Count -eq 1)
    Check "capture records registry values with their types" (@($draft.steps | Where-Object { $_.name -eq 'Size' -and $_.value -eq '120' -and $_.type -eq 'dWord' }).Count -eq 1)
    Check "capture keeps a secret value out of the recipe and the output" (
        $draftText -notmatch $secret -and $output -notmatch $secret -and (Get-Content "$captured\private\ergc.txt") -eq $secret)
    Check "capture lists files missing in the modded folder" ((Get-Content "$captured\capture-report.txt" -Raw) -match 'removed\.txt')
    Check "capture lists files that contain the user folder" ((Get-Content "$captured\capture-report.txt" -Raw) -match 'paths\.ini: text, 1 time')
    $plan = & $Engine "$captured\recipe.json" --payload "$captured\payload" --dry-run 2>&1 | Out-String
    Check "a dry run of the draft takes over the identical mod files" ($LASTEXITCODE -eq 0 -and $plan -match '3 identical files to record as installed' -and $plan -notmatch 'would set')
    $output = & $Engine capture --clean $clean --modded $modded --out $captured 2>&1 | Out-String
    Check "capture never writes into an existing folder" ($LASTEXITCODE -ne 0)

    # A draft from a recording of what an installer did. The recording names
    # registry keys the way Windows' event tracing does.
    $recorded = "$root\recorded"
    New-Item -ItemType Directory -Force "$recorded\Game\plugins", "$recorded\Temp" | Out-Null
    Set-Content "$recorded\Game\plugins\installed.asi" "installed by a mod installer"
    Set-Content "$recorded\Temp\setup.log" "noise"
    New-Item 'HKCU:\Software\AppRecipesTest\Recorded' -Force | Out-Null
    Set-ItemProperty 'HKCU:\Software\AppRecipesTest\Recorded' -Name InstallPath -Value "$recorded\Game"
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $recording = [ordered]@{
        installer = 'C:\Downloads\ModSetup.exe'
        files = [ordered]@{ written = @("$recorded\Game\plugins\installed.asi", "$recorded\Temp\setup.log"); deleted = @("$recorded\Game\old.dll") }
        registry = [ordered]@{ set = @(@{ key = "\REGISTRY\USER\$sid\Software\AppRecipesTest\Recorded"; name = 'InstallPath' }); deleted = @() }
        temporaryFolders = @("$recorded\Temp")
    }
    $recording | ConvertTo-Json -Depth 5 | Set-Content "$root\recording.json"
    $output = & $Engine draft-recording "$root\recording.json" --out "$root\recorded-draft" --name 'Sample recorded' 2>&1 | Out-String
    $draftText = Get-Content "$root\recorded-draft\recipe.json" -Raw -ErrorAction SilentlyContinue
    $reportText = Get-Content "$root\recorded-draft\recording-report.txt" -Raw -ErrorAction SilentlyContinue
    Check "a draft from a recording puts the installed files in the payload" ($LASTEXITCODE -eq 0 -and (Get-ChildItem "$root\recorded-draft\payload" -Recurse -Filter installed.asi -ErrorAction SilentlyContinue))
    Check "a draft from a recording sets the recorded registry value under HKCU" ($draftText -match 'HKCU\\\\Software\\\\AppRecipesTest\\\\Recorded' -and $draftText -match 'InstallPath')
    Check "a draft from a recording leaves out temporary files and lists deleted ones" (
        -not (Get-ChildItem "$root\recorded-draft\payload" -Recurse -Filter setup.log -ErrorAction SilentlyContinue) -and $reportText -match 'old\.dll' -and $reportText -match 'setup\.log')
    $plan = & $Engine "$root\recorded-draft\recipe.json" --payload "$root\recorded-draft\payload" --dry-run 2>&1 | Out-String
    Check "a dry run of the draft from a recording finds everything in place" ($LASTEXITCODE -eq 0 -and $plan -notmatch 'files to add|files to replace|would set')

    # Recording an installer needs administrator rights, and
    # tests\Test-Recording.ps1 tests it. Without them we stop with a message.
    New-Item -ItemType Directory -Force "$root\installer" | Out-Null
    Set-Content "$root\installer\setup.cmd" "@echo off"
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        $output = & $Engine record --out "$root\recording" -- "$root\installer\setup.cmd" 2>&1 | Out-String
        Check "recording without administrator rights stops with a message" ($LASTEXITCODE -ne 0 -and $output -match 'administrator rights' -and -not (Test-Path "$root\recording"))
    }
    cmd /c rmdir "$modded\SAVE" | Out-Null

    # Download: fetch a zip archive once, check its SHA-256, unpack it, and place its files.
    function New-TestZip([string]$path, [hashtable]$entries) {
        $stream = [IO.File]::Open($path, 'CreateNew')
        $zip = New-Object IO.Compression.ZipArchive ($stream, [IO.Compression.ZipArchiveMode]::Create)
        foreach ($name in $entries.Keys) {
            $writer = New-Object IO.StreamWriter ($zip.CreateEntry($name).Open())
            $writer.Write($entries[$name]); $writer.Dispose()
        }
        $zip.Dispose(); $stream.Dispose()
        return (Get-FileHash $path -Algorithm SHA256).Hash
    }
    $downloadDir = "$root\download-source"
    New-Item -ItemType Directory -Force $downloadDir | Out-Null
    $modZip = "$downloadDir\mod.zip"
    $modHash = New-TestZip $modZip @{ 'plugins/extra.asi' = "extra $([guid]::NewGuid())"; 'readme.txt' = 'read me' }
    $downloadCache = Join-Path $stateDirectory 'downloads'
    $downloadRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $downloadRecipe.name = 'Sample download'
    $downloadRecipe.options = @()
    $downloadRecipe.steps = @(
        @{ kind = 'download'; url = ([Uri]$modZip).AbsoluteUri; sha256 = $modHash; saveAs = 'ModFiles' },
        @{ kind = 'files'; from = '{ModFiles}'; to = '{Root}\Downloaded'; mode = 'copy' })
    $downloadPath = "$root\download-recipe.json"
    $downloadRecipe | ConvertTo-Json -Depth 5 | Set-Content $downloadPath
    $plan = & $Engine $downloadPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the plan of a download step changes nothing" ($LASTEXITCODE -eq 0 -and $plan -match 'would download' -and -not (Test-Path "$downloadCache\$modHash"))
    $output = & $Engine $downloadPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "a download is checked, unpacked and placed" ($LASTEXITCODE -eq 0 -and (Test-Path "$root\Downloaded\plugins\extra.asi") -and (Test-Path "$downloadCache\$modHash\files\readme.txt"))
    [IO.File]::Delete($modZip)
    $output = & $Engine $downloadPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "a second install uses the earlier download" ($LASTEXITCODE -eq 0 -and $output -match 'downloaded before')

    $otherZip = "$downloadDir\other.zip"
    $otherHash = New-TestZip $otherZip @{ 'other.txt' = "other $([guid]::NewGuid())" }
    $wrongHash = ('0' * 63) + '1'
    $downloadRecipe.steps = @(
        @{ kind = 'download'; url = ([Uri]$otherZip).AbsoluteUri; sha256 = $wrongHash; saveAs = 'ModFiles' },
        @{ kind = 'files'; from = '{ModFiles}'; to = '{Root}\Wrong'; mode = 'copy' })
    $downloadRecipe | ConvertTo-Json -Depth 5 | Set-Content $downloadPath
    $output = & $Engine $downloadPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "a download with the wrong SHA-256 stops the install and is deleted" (
        $LASTEXITCODE -ne 0 -and $output -match 'does not match' -and -not (Test-Path "$root\Wrong") -and
        @(Get-ChildItem "$downloadCache\$wrongHash" -Recurse -File -ErrorAction SilentlyContinue).Count -eq 0)

    $evilZip = "$downloadDir\evil.zip"
    $evilHash = New-TestZip $evilZip @{ '../../escaped.txt' = "escaped $([guid]::NewGuid())" }
    $downloadRecipe.steps = @(@{ kind = 'download'; url = ([Uri]$evilZip).AbsoluteUri; sha256 = $evilHash; saveAs = 'ModFiles' })
    $downloadRecipe | ConvertTo-Json -Depth 5 | Set-Content $downloadPath
    $output = & $Engine $downloadPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "an archive entry that points outside its folder is refused" (
        $LASTEXITCODE -ne 0 -and $output -match 'outside its folder' -and -not (Test-Path "$downloadCache\escaped.txt") -and
        -not (Test-Path "$downloadCache\$evilHash\files") -and -not (Test-Path "$downloadCache\$evilHash\files.partial"))
    $downloadHashes = @($modHash, $wrongHash, $evilHash)

    # A file that only the person can download. They choose it, under any name.
    $handZip = "$downloadDir\saved under another name.zip"
    $handHash = New-TestZip $handZip @{ 'hand.txt' = "hand $([guid]::NewGuid())" }
    $downloadHashes += $handHash
    $downloadRecipe.steps = @(
        @{ kind = 'download'; manual = $true; page = 'https://example.com/patreon-post'; fileName = 'HandMod.zip'; sha256 = $handHash; saveAs = 'HandFiles' },
        @{ kind = 'files'; from = '{HandFiles}'; to = '{Root}\Hand'; mode = 'copy' })
    $downloadRecipe | ConvertTo-Json -Depth 5 | Set-Content $downloadPath
    $plan = & $Engine $downloadPath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the plan says which file to download by hand" ($LASTEXITCODE -eq 0 -and $plan -match 'Download HandMod\.zip from https://example\.com/patreon-post')
    $output = & $Engine $downloadPath --set "Root=$root" --yes 2>&1 | Out-String
    Check "an install without a hand download changes nothing" ($LASTEXITCODE -ne 0 -and $output -match 'Choose these files' -and -not (Test-Path "$root\Hand"))
    $output = & $Engine $downloadPath --set "Root=$root" --file "HandMod.zip=$otherZip" --yes 2>&1 | Out-String
    Check "a chosen file with the wrong SHA-256 is refused" ($LASTEXITCODE -ne 0 -and -not (Test-Path "$root\Hand"))
    $handBefore = (Get-FileHash $handZip).Hash
    $output = & $Engine $downloadPath --set "Root=$root" --file "HandMod.zip=$handZip" --yes 2>&1 | Out-String
    Check "a chosen file is checked and installed" ($LASTEXITCODE -eq 0 -and (Test-Path "$root\Hand\hand.txt"))
    Check "the chosen file itself is left as it was" ((Test-Path $handZip) -and (Get-FileHash $handZip).Hash -eq $handBefore)

    # A hand download in 7z format, which mods often use. Windows' tar writes 7z archives.
    $sevenSource = "$downloadDir\seven-source"
    New-Item -ItemType Directory -Force "$sevenSource\plugins" | Out-Null
    Set-Content "$sevenSource\plugins\seven.txt" "seven $([guid]::NewGuid())"
    $sevenArchive = "$downloadDir\SevenMod.7z"
    & "$env:SystemRoot\System32\tar.exe" --format 7zip -cf $sevenArchive -C $sevenSource plugins
    $sevenHash = (Get-FileHash $sevenArchive).Hash
    $downloadHashes += $sevenHash
    $downloadRecipe.steps = @(
        @{ kind = 'download'; manual = $true; page = 'https://example.com/patreon-post'; fileName = 'SevenMod.7z'; sha256 = $sevenHash; saveAs = 'SevenFiles' },
        @{ kind = 'files'; from = '{SevenFiles}'; to = '{Root}\Seven'; mode = 'copy' })
    $downloadRecipe | ConvertTo-Json -Depth 5 | Set-Content $downloadPath
    $output = & $Engine $downloadPath --set "Root=$root" --file "SevenMod.7z=$sevenArchive" --yes 2>&1 | Out-String
    Check "a 7z download is unpacked and installed" ($LASTEXITCODE -eq 0 -and (Test-Path "$root\Seven\plugins\seven.txt"))

    # An automatic download that the person provides instead. The address
    # does not exist, so the install only works without downloading.
    $insteadZip = "$downloadDir\instead.zip"
    $insteadHash = New-TestZip $insteadZip @{ 'instead.txt' = "instead $([guid]::NewGuid())" }
    $downloadHashes += $insteadHash
    $downloadRecipe.steps = @(
        @{ kind = 'download'; url = ([Uri]"$downloadDir\does-not-exist.zip").AbsoluteUri; sha256 = $insteadHash; saveAs = 'InsteadFiles' },
        @{ kind = 'files'; from = '{InsteadFiles}'; to = '{Root}\Instead'; mode = 'copy' })
    $downloadRecipe | ConvertTo-Json -Depth 5 | Set-Content $downloadPath
    $output = & $Engine $downloadPath --set "Root=$root" --file "does-not-exist.zip=$insteadZip" --yes 2>&1 | Out-String
    Check "a chosen file replaces an automatic download" ($LASTEXITCODE -eq 0 -and (Test-Path "$root\Instead\instead.txt") -and $output -notmatch 'Downloading')

    # Move a store folder to Base, build from it, and put a junction where the store folder was.
    $moveRoot = "$root\move"
    New-Item -ItemType Directory -Force "$moveRoot\store\Game\data" | Out-Null
    Set-Content "$moveRoot\store\Game\game.exe" "store game"
    Set-Content "$moveRoot\store\Game\data\level.dat" "level"
    $moveRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $moveRecipe.name = 'Sample move'
    $moveRecipe.writeRoots = @('{Root}\move')
    $moveRecipe.options = @()
    $moveRecipe.steps = @(
        @{ kind = 'moveFolder'; from = '{Root}\move\store\Game'; to = '{Root}\move\Builds\Base' },
        @{ kind = 'files'; from = '{Root}\move\Builds\Base'; to = '{Root}\move\Builds\Build'; mode = 'link' },
        @{ kind = 'junction'; path = '{Root}\move\store\Game'; target = '{Root}\move\Builds\Build'; keepExisting = $true })
    $movePath = "$root\move-recipe.json"
    $moveRecipe | ConvertTo-Json -Depth 5 | Set-Content $movePath
    $output = & $Engine $movePath --set "Root=$root" --yes 2>&1 | Out-String
    Check "a store folder is moved and replaced by a junction" (
        $LASTEXITCODE -eq 0 -and (Test-Path "$moveRoot\Builds\Base\game.exe") -and
        ((Get-Item "$moveRoot\store\Game").Target -contains "$moveRoot\Builds\Build"))
    $output = & $Engine $movePath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "a moved folder is already in place the second time" ($output -notmatch 'would' -and $output -match 'already in place')
    cmd /c rmdir "$moveRoot\store\Game" | Out-Null
    cmd /c mklink /J "$moveRoot\store\Game" "$moveRoot\Builds\Base" | Out-Null
    $output = & $Engine $movePath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "a junction with keepExisting keeps its other target" ($output -match 'kept' -and $output -notmatch 'would create')
    cmd /c rmdir "$moveRoot\store\Game" | Out-Null
    cmd /c mklink /J "$moveRoot\store\Game" "$moveRoot\Builds\Build" | Out-Null
    New-Item -ItemType Directory -Force "$moveRoot\other\Game" | Out-Null
    $moveRecipe.steps = @(@{ kind = 'moveFolder'; from = '{Root}\move\other\Game'; to = '{Root}\move\Builds\Base' })
    $moveRecipe.name = 'Sample move conflict'
    $moveRecipe | ConvertTo-Json -Depth 5 | Set-Content "$root\move-conflict.json"
    $output = & $Engine "$root\move-conflict.json" --set "Root=$root" --yes 2>&1 | Out-String
    Check "moving onto an existing real folder is refused" ($LASTEXITCODE -ne 0 -and $output -match 'both real folders' -and (Test-Path "$moveRoot\other\Game"))
    # Make Base read-only, then check that the uninstall clears only what we set.
    Set-ItemProperty "$moveRoot\Builds\Base\data\level.dat" -Name IsReadOnly -Value $true
    $moveRecipe.name = 'Sample move'
    $moveRecipe.steps = @(
        @{ kind = 'moveFolder'; from = '{Root}\move\store\Game'; to = '{Root}\move\Builds\Base' },
        @{ kind = 'readOnly'; path = '{Root}\move\Builds\Base' },
        @{ kind = 'files'; from = '{Root}\move\Builds\Base'; to = '{Root}\move\Builds\Build'; mode = 'link' },
        @{ kind = 'junction'; path = '{Root}\move\store\Game'; target = '{Root}\move\Builds\Build'; keepExisting = $true })
    $moveRecipe | ConvertTo-Json -Depth 5 | Set-Content $movePath
    $output = & $Engine $movePath --set "Root=$root" --yes 2>&1 | Out-String
    Check "the readOnly step makes every file read-only" ($LASTEXITCODE -eq 0 -and (Get-Item "$moveRoot\Builds\Base\game.exe").IsReadOnly)
    $output = & $Engine $movePath --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "the readOnly step is in place the second time" ($output -match 'already read-only' -and $output -notmatch 'would')
    $output = & $Engine uninstall $movePath --set "Root=$root" --yes 2>&1 | Out-String
    Check "the uninstall moves the store folder back" (
        $LASTEXITCODE -eq 0 -and (Test-Path "$moveRoot\store\Game\data\level.dat") -and
        -not (Get-Item "$moveRoot\store\Game").LinkType -and -not (Test-Path "$moveRoot\Builds"))
    Check "the uninstall clears only the read-only flags that we set" (
        -not (Get-Item "$moveRoot\store\Game\game.exe").IsReadOnly -and (Get-Item "$moveRoot\store\Game\data\level.dat").IsReadOnly)

    # A Steam step uses a folder that the person gives, and does not look in Steam.
    # We only plan here, because a real run opens the Steam install page.
    $steamRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $steamRecipe.name = 'Sample steam'
    $steamRecipe.options = @()
    $steamRecipe.steps = @(@{ kind = 'requireSteamApp'; appId = '999999999'; saveAs = 'Game' })
    $steamRecipe | ConvertTo-Json -Depth 5 | Set-Content "$root\steam.json"
    $plan = & $Engine "$root\steam.json" --set "Root=$root" --set "Game=$root\Original" --dry-run 2>&1 | Out-String
    Check "a given folder replaces the Steam lookup" ($LASTEXITCODE -eq 0 -and $plan -match 'do not look in Steam')
    $plan = & $Engine "$root\steam.json" --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "without a given folder, a missing Steam game stops the plan" ($LASTEXITCODE -ne 0 -and $plan -match 'not installed')

    # Contents: the plan lists what the install contains, for the selected options only.
    $contentsRecipe = Get-Content $recipe -Raw | ConvertFrom-Json
    $contentsRecipe.name = 'Sample contents'
    $contentsRecipe | Add-Member contents @(
        @{ name = 'Always there'; version = '1.0'; author = 'Someone'; description = 'Part of every install.' },
        @{ name = 'Only with saves'; when = 'userData' })
    $contentsRecipe | ConvertTo-Json -Depth 5 | Set-Content "$root\contents.json"
    $plan = & $Engine "$root\contents.json" --set "Root=$root" --set "Secrets=$root\private" --payload "$PSScriptRoot\sample\payload" --no-options --dry-run 2>&1 | Out-String
    Check "the plan lists the contents of the selected options" ($plan -match 'Always there 1\.0, by Someone: Part of every install\.' -and $plan -notmatch 'Only with saves')
    $contentsRecipe.contents[1].when = 'missing'
    $contentsRecipe | ConvertTo-Json -Depth 5 | Set-Content "$root\contents.json"
    $output = & $Engine "$root\contents.json" --set "Root=$root" --dry-run 2>&1 | Out-String
    Check "contents of an unknown option are refused" ($LASTEXITCODE -ne 0 -and $output -match 'unknown option')

    # Uninstall. First we set three traps that it must not fall into.
    Set-Content "$root\Saves\slot1.sav" "played more"
    Set-ItemProperty "HKCU:\Software\AppRecipesTest\Sample" -Name InstallDir -Value "changed by the user"
    $trap = Join-Path $env:TEMP ("AppRecipesTrap-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force $trap | Out-Null
    Set-Content "$trap\level.dat" "precious"
    Rename-Item "$root\Base\data" "data-moved"
    cmd /c mklink /J "$root\Base\data" "$trap" | Out-Null

    $planOnly = & $Engine uninstall $recipe --set "Root=$root" --set "Secrets=$root\private" --dry-run 2>&1 | Out-String
    Check "the uninstall plan changes nothing" (Test-Path "$root\Play.lnk")
    $uninstall = & $Engine uninstall $recipe --set "Root=$root" --set "Secrets=$root\private" --yes 2>&1 | Out-String
    Check "uninstall reports the changes it left in place" ($LASTEXITCODE -eq 3)
    Check "uninstall never follows a junction swapped in after the install" ((Get-Content "$trap\level.dat") -eq 'precious')
    Check "the junction swapped in is left in place" (Test-Path "$root\Base\data")
    Check "a save changed after the install is moved to backups, not deleted" (
        -not (Test-Path "$root\Saves\slot1.sav") -and
        (Get-ChildItem $stateBackups -Recurse -Filter slot1.sav | Where-Object { (Get-Content $_.FullName) -eq 'played more' }))
    Check "a registry value changed after the install is left alone" ((Get-ItemProperty "HKCU:\Software\AppRecipesTest\Sample").InstallDir -eq 'changed by the user')
    Check "a registry key we created is removed when empty" (-not (Test-Path "HKCU:\Software\AppRecipesTest\Sample\ergc"))
    Check "the junction we created is removed" (-not (Test-Path "$root\GameFolder"))
    Check "the shortcut we created is removed" (-not (Test-Path "$root\Play.lnk"))
    Check "the build folder we created is removed" (-not (Test-Path "$root\Build"))
    Check "the original game files are untouched" ((Test-Path "$root\Original\game.exe") -and (Get-Content "$root\Original\settings.ini" -Raw) -match 'Borderless = 0')
    Check "the moved real folder is untouched" (Test-Path "$root\Base\data-moved\level.dat")
    # The prompts for an AI agent: what to ask first, then the rules and the guide from the docs folder.
    function Read-Doc([string]$name) { (Get-Content "$PSScriptRoot\..\docs\$name" -Raw -Encoding UTF8).Replace("`r", '').TrimEnd() }
    $rules = Read-Doc 'agent-rules.md'
    $make = ((& $Engine agent make --print) -join "`n").TrimEnd()
    Check "the prompt for making a setup asks which app it is before anything else" ($make -match '(?s)^.*?Start by asking me which app it is\..*----- The rules')
    Check "the prompt for making a setup contains the rules and the whole guide" ($make.Contains($rules) -and $make.EndsWith((Read-Doc 'making-a-setup.md')))
    Check "the prompt for making a setup names this program" ($make.Contains((Resolve-Path $Engine).Path))
    $install = ((& $Engine agent install --print) -join "`n").TrimEnd()
    Check "the prompt for installing asks which setup it is before anything else" ($install -match '(?s)^.*?Start by asking me which setup file or recipe I want to install\..*----- The rules')
    Check "the prompt for installing contains the rules and the whole guide" ($install.Contains($rules) -and $install.EndsWith((Read-Doc 'installing-a-setup.md')))
}
finally {
    Remove-Item "HKCU:\Software\AppRecipesTest" -Recurse -ErrorAction SilentlyContinue
    Remove-Item "HKCU:\Software\AppRecipesCleanVendor" -Recurse -ErrorAction SilentlyContinue
    Remove-Item "HKCU:\Software\AppRecipesTestKey" -Recurse -ErrorAction SilentlyContinue
    Remove-Item "HKCU:\Software\Classes\apprecipestest" -Recurse -ErrorAction SilentlyContinue
    Remove-TestTree $root
    if ($outside) { Remove-TestTree $outside }
    if ($trap) { Remove-TestTree $trap }
    foreach ($hash in @($downloadHashes)) { if ($hash) { Remove-TestTree (Join-Path $stateDirectory "downloads\$hash") } }
    # Backups of the sample recipes from this run, including those of records that a full uninstall deleted.
    Get-ChildItem $stateBackups -Directory -Filter 'Sample-*' -ErrorAction SilentlyContinue |
        Where-Object { $_.CreationTime -ge $testStart } | ForEach-Object { Remove-TestTree $_.FullName }
    Remove-TestTree "$PSScriptRoot\sample\payload"
    Get-ChildItem (Join-Path $stateDirectory 'logs') -Filter 'Sample-*' -ErrorAction SilentlyContinue |
        Where-Object { $_.CreationTime -ge $testStart } | ForEach-Object { [IO.File]::Delete($_.FullName) }
    # Remove the install records and backups of this test run.
    Get-ChildItem "$stateDirectory\installs" -Filter 'Sample-*.jsonl' -ErrorAction SilentlyContinue |
        Where-Object { (Get-Content $_.FullName -Raw) -like "*$($root.Replace('\', '\\'))*" } |
        ForEach-Object {
            Remove-TestTree (Join-Path $stateBackups $_.BaseName)
            [IO.File]::Delete($_.FullName)
        }
}

if ($failures -gt 0) { Write-Host "$failures check(s) failed" -ForegroundColor Red; exit 1 }
Write-Host "All checks passed" -ForegroundColor Green
