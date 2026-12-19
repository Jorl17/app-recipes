# AppRecipes

AppRecipes installs an app or game setup, such as a modded game, from a **recipe**: a JSON file that lists every step, in order. One engine program runs any recipe, so each new setup only needs a new recipe and its **payload**, the folder with the files that the recipe places.

A recipe does not list single files. A step such as "place everything in `payload\main` in the main folder" covers a whole folder of the payload.

This project is for personal use. Recipes and payloads are not meant for distribution.

## Folders

| Folder | Contents |
|---|---|
| `engine` | The source of `AppRecipes.exe`, a C# program for .NET Framework 4.8. |
| `recipes` | One folder per setup, each with a `recipe.json`. |
| `payloads` | The files for each recipe. This folder is not in git, because it is large. |
| `tests` | `Test-Engine.ps1`, which runs the engine on a sample setup in a temporary folder. |

## Building and testing

```powershell
dotnet build engine -c Release
powershell -ExecutionPolicy Bypass -File tests\Test-Engine.ps1
```

The engine is `engine\bin\Release\net48\AppRecipes.exe`. Windows 10 and 11 include .NET Framework 4.8, so the program needs no runtime installed.

## Running a recipe

```powershell
AppRecipes.exe recipes\gta4\recipe.json --payload payloads\gta4
```

When you start `AppRecipes.exe` without arguments, it uses the `recipe.json` next to it. With options in the recipe, a window with one checkbox per option opens first. The engine then prints the full plan, and changes nothing until you type `yes`.

| Argument | Meaning |
|---|---|
| `--payload <folder>` | The payload folder. The default is `payload` next to the recipe. |
| `--set Name=Value` | Set or override a variable. |
| `--option <id>` | Tick an option without the window. |
| `--no-options` | Install with no options ticked, without the window. |
| `--dry-run` | Print the plan and stop. |
| `--yes` | Install without asking. |

Every step checks the current state first and only changes what differs, so you can run a recipe again at any time. Each install writes a log file next to the recipe.

## Safety rules

The engine follows these rules for every recipe, and the tests check them:

- **It writes only inside the folders listed in `writeRoots`.** It refuses a root that is the root of a drive, inside the Windows folder, or exactly Program Files, the user profile, Documents or AppData.
- **It never writes, deletes or renames through a junction or symbolic link.** It checks every existing folder from the write root down to the file. A write root inside a link is refused as well.
- **It never follows a link when it reads a source folder.** A link inside a source folder stops the install.
- **It never deletes a folder.** It removes single files and junctions, and only ever the link itself, never what it points to.
- **Before it replaces a file that exists nowhere else, it moves the file to `backups\<date>` next to the recipe.** When the file has other hard links, it removes only this link.
- **It deletes a hard link without changing the read-only flag of the other links.** That keeps a read-only Base folder read-only.
- **Before it edits a file that has other hard links, it gives the file its own copy,** so that the edit does not reach Base.
- **It writes registry values only under `HKCU\Software\`, inside the keys listed in `registryRoots`.**

## Recipe format

```json
{
  "name": "Sample game",
  "writeRoots": ["{Root}"],
  "registryRoots": ["HKCU\\Software\\SampleGame"],
  "variables": { "Root": "C:\\Games\\Sample", "Build": "{Root}\\Build" },
  "options": [
    { "id": "userData", "label": "Restore my saves and settings", "default": false }
  ],
  "steps": [
    { "kind": "files", "from": "{Payload}\\mods", "to": "{Build}", "mode": "link" }
  ]
}
```

A `{Name}` in any text is replaced with the variable of that name. An unknown name stops the install. These variables are always available: `RecipeDir`, `Payload`, `Documents`, `Desktop`, `LocalAppData` and `AppData`.

Every step can have a `title` for the log, and a `when` with an option id. A step with `when` only runs when that option is ticked.

| Kind | Fields | What it does |
|---|---|---|
| `requireSteamApp` | `appId`, `saveAs`, `buildId` (optional) | Finds the game in the Steam libraries and saves its install folder in the variable `saveAs`. When the game is missing, opens its install page in Steam and stops. |
| `files` | `from`, `to`, `mode` (`link` or `copy`), `readOnly`, `existing` (`error`, `keep` or `replace`) | Places every file from `from` at the same path under `to`. `link` makes hard links, which use no extra disk space. `existing` decides what happens to a different file already at the target. Use `keep` when a later step edits or replaces some of the files. |
| `junction` | `path`, `target` | Makes `path` a junction to `target`, or points an existing junction at `target`. Stops when `path` is a real folder. |
| `editText` | `file`, `find`, `replace` | Replaces every match of the regular expression `find`. Write `find` so that it also matches the wanted result, such as `^Windowed = \d`. No match stops the install. |
| `registry` | `key`, `name`, `value`, `type` (`string`, `expandString`, `dWord` or `qWord`) | Sets one registry value. |
| `shortcut` | `path`, `target`, `arguments`, `workingDirectory`, `icon` | Creates or updates a `.lnk` file. |
| `run` | `program`, `arguments`, `unlessExists` | Runs an outside program, such as a runtime installer, unless the file or folder in `unlessExists` exists. |
