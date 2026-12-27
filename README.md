# App Recipes

App Recipes installs an app or a modded game from a **recipe**, a text file that lists every step in order. It is a program for Windows 10 and 11.

**What it is for.** A modded game often takes hours to put together: dozens of downloads, files that must be copied in the right order, edited settings and registry values. With App Recipes you write all of this down once. From then on, one setup file puts everything back, on this PC or on another one. Before an install you see what will change, and afterwards you can undo it.

**It is a personal tool.** I made it for my own games, and I share it because it may be useful to others. The recipes in `recipes` are for my own setups. They list every mod with its author, version and source, but they do not contain the files. Games and mods belong to their authors, and you get them from there.

If you are here for my GTA San Andreas add-ons, go to [gtasa-mods](https://github.com/Jorl17/gtasa-mods). You can install them without App Recipes.

- [Try it](#try-it)
- [Install from a recipe or a setup file](#install-from-a-recipe-or-a-setup-file)
- [Uninstalling](#uninstalling)
- [Backing up saves](#backing-up-saves)
- [The windows of the program](#the-windows-of-the-program)
- [Make a recipe](#make-a-recipe)
- [Pack a setup file](#pack-a-setup-file)
- [Safety rules](#safety-rules)
- [Recipe format](#recipe-format)
- [Folders and tests](#folders-and-tests)

## The most important words

| Word | Meaning |
|---|---|
| **Recipe** | the file `recipe.json` with the steps. A step can cover a whole folder, such as "place everything in `payload\main` in the main folder", so you do not list single files. |
| **Payload** | the folder with the files that the recipe places. |
| **Setup file** | a recipe and its payload, packed into one program with two archives next to it. |
| **Hard link** | a second name for the same file on the same drive. It needs no extra space, so a modded copy of a game can stand next to the original one. |

## Try it

There is no finished program to download yet, so you build it first. You need the .NET SDK. In the folder of this repository, run:

```powershell
dotnet build engine -c Release
```

The program is then `engine\bin\Release\net48\AppRecipes.exe`. Windows 10 and 11 include .NET Framework 4.8, so it needs nothing else to run.

Two examples come with small stand-in files:

| Example | What it shows |
|---|---|
| [`examples/portable-tool`](examples/portable-tool/recipe.json) | the smallest useful recipe: copy a program, change one line of its settings, and add a Start menu entry |
| [`examples/modded-game`](examples/modded-game/recipe.json) | a game with mods next to the original. The game files are hard links, the textures are an option, and the settings can be backed up |

A dry run shows the plan and changes nothing:

    engine\bin\Release\net48\AppRecipes.exe examples\portable-tool\recipe.json --payload examples\portable-tool\payload --dry-run

This is the main step of the second example:

```json
{ "kind": "files", "title": "Mods", "from": "{Payload}\\mods", "to": "{Modded}", "mode": "link" }
```

For a full recipe, look at [`recipes/gtasa`](recipes/gtasa/recipe.json), my GTA San Andreas. It has three builds of the game side by side: the original look, [SA Proper Shaders](https://www.patreon.com/djjr) with [RoSA](https://www.patreon.com/jessica_natalia), and [SA_DirectX](https://www.patreon.com/cw/sadx3) with [RoSA](https://www.patreon.com/jessica_natalia). They share every file that is the same through hard links.

## Install from a recipe or a setup file

**With a setup file,** start `setup.exe` and follow the window, see [The setup window](#the-setup-window). Keep its two `.zip` files next to it.

**With a recipe,** give its path on the command line:

```powershell
AppRecipes.exe recipes\gtaiv\recipe.json --payload payloads\gtaiv
```

If the recipe has options, a window with one checkbox for each option opens first. Then the full plan is printed, and nothing changes until you type `yes`.

| Argument | Meaning |
|---|---|
| `--payload <folder>` | The payload folder. The default is `payload` next to the recipe. |
| `--set Name=Value` | Set or override a variable. |
| `--option <id>` | Tick an option without the window. |
| `--no-options` | Install with no options ticked, without the window. |
| `--file <file name>=<path>` | Give a file that you downloaded yourself, see [Downloads](#downloads). |
| `--dry-run` | Print the plan and stop. |
| `--yes` | Install without asking. |
| `--gui` | Open the setup window for the recipe. |

Without arguments, `AppRecipes.exe` opens the setup window for the `recipe.json` next to it. When there is none, it opens [the hub](#the-app-recipes-hub).

In every step we check the current state first and change only what differs, so you can run a recipe again at any time. Each install writes a log file. An install asks for administrator rights only when the recipe lists machine-wide registry keys.

### Downloads

Some recipes need files that you or the program download first. In the setup window, the Install button then becomes Next and leads to a page with one card for each file. A card has the title of the step, the file name, its state, a link to the download page and a "Choose file…" button. You can press Install when every file that you must provide is chosen and has the right SHA-256, a checksum that shows that it is exactly the expected file.

On the command line, give a chosen file with `--file <file name>=<path>`. We check all chosen files before an install changes anything.

## Uninstalling

```powershell
AppRecipes.exe uninstall recipes\nfsu2\recipe.json
```

Each install records every change it makes in `%LOCALAPPDATA%\AppRecipes\installs`, one file per recipe and install location. We save the record after every change, so it is exact even when an install stops halfway. Files that an install moves out of the way, and the originals of edited files, go to `%LOCALAPPDATA%\AppRecipes\backups`.

The uninstall undoes only recorded changes, the newest first, and only when the thing is still exactly as the install left it:

- We delete a file only when it is still the file we placed: the same file identity for a hard link, the same SHA-256 for a copy. A file that changed since the install, such as a save, goes to the backups folder instead.
- We remove a folder only when we created it, it is a real folder and it is empty.
- We remove a junction only when it still points where we pointed it, and never touch the folder it points to.
- We change a registry value only when it still has the value we set, and then put back its old value or remove it. We remove a key only when we created it and it is empty.
- We restore a backup only to a free path, never over a file.
- Anything else stays in place, and we list it. Such changes stay in the record, so you can run the uninstall again.

As in an install, you see the plan first and have to confirm it. The exit code is 3 when changes were left in place. The uninstall asks for administrator rights only when the record contains machine-wide registry values.

## Backing up saves

A recipe can list the folders with the saves and settings of the app, and a default folder for backups. Then you can back them up with the button "Back up saves", in the setup window, the maintenance tool or the hub, or on the command line:

```
AppRecipes backup-saves recipe.json [--set Name=Value]... [--to <folder>] [--part <id>]
```

This is how the folders look in a recipe:

```json
"saveBackupFolder": "{Root}\\_mods\\save_backups",
"saves": [
  { "id": "saves", "label": "Saves", "path": "{Main}\\SAVE" },
  { "id": "settings", "label": "Settings", "path": "{Main}", "include": ["scripts\\*.ini", "server.cfg"] }
]
```

`include` lists file patterns relative to `path`. `*` matches within one folder, and `**\\` matches any number of folders. Without `include`, the backup takes every file in the folder.

We copy the files into a new folder named after the date, the time and the recipe, for example `20260101_120000_Sample-game`, with one subfolder per save location. We compare the SHA-256 of every copy with its original and write the hashes to `manifest.txt`. We never follow a junction or symbolic link inside a save folder, and only list it in the log. We refuse a backup folder inside a save folder, and a drive root or another protected folder as the backup folder.

`--part` backs up one part of an app that has several, see [Recipe format](#recipe-format).

There is no restore command yet. To restore a backup, copy the files back by hand.

## The windows of the program

### The setup window

The window opens on a home screen, where nothing happens by itself. When the recipe is already installed at its location, the home screen shows where, with "Back up saves" and "Uninstall".

An install has four steps, shown in a bar. You can go back to a finished step:

1. **Options:** the install location (the recipe's variable `Root`), the space the install needs and the free space, and the components. Changing anything here runs nothing.
2. **Check:** after Next, we unpack and check a setup file and compare the recipe with this PC. Nothing is installed. The check can be cancelled.
3. **Review:** what the install would add or change, warnings, the downloads to choose, what is already in place, and the notes for after the install.
4. **Install:** the only step that changes the PC, and only after you press Install.

Each screen keeps its own log behind "Show log". You can select and copy lines there, or save the whole log. An unexpected error goes to a crash log in `%LOCALAPPDATA%\AppRecipes\logs`.

The logs of installs, uninstalls and backups are in the same folder.

### The maintenance tool

A recipe can also install a small copy of App Recipes. With it, you can back up the saves and uninstall later, without the setup file:

```json
{ "kind": "maintenanceTool", "folder": "{Builds}\\_AppRecipes", "shortcut": "{StartMenu}\\AppRecipes\\GTA IV (saves and uninstall).lnk" }
```

- The folder gets three files: `AppRecipes.exe`, the plain program of about 265 KB without any payload, `recipe.json`, and `installed.json` with the options and the variables of the install. When the install runs from a packed setup, we copy only the program part of the setup file.
- `{StartMenu}` is the Start menu's Programs folder. A shortcut there needs a write root such as `{StartMenu}\\AppRecipes`.
- Started from there, the window lists the save and settings folders of this install and has "Back up saves", "Uninstall" and "What's included". It cannot install, because it has no payload. On the command line, `backup-saves` and `uninstall` work the same way, without a recipe path.
- The uninstall removes the tool too. Windows does not delete the file of a running program, so the uninstall moves the running `AppRecipes.exe` to the install's backup folder in `%LOCALAPPDATA%\AppRecipes\backups` instead.

"Back up saves" asks for a folder, both in the setup window and in the maintenance tool, and starts in the recipe's `saveBackupFolder`.

### The App Recipes hub

Started without a recipe, for example from the Start menu entry App Recipes or after a double-click on `AppRecipes.exe`, App Recipes opens its own window with two choices:

- **My apps** lists every app installed with App Recipes on this PC, with its folders and its last backup. "Back up saves" asks for the folder to back up to, suggests the folder used last, and makes a new folder there with a checked copy of every save and settings file. "More" has "Open the install folder" and "Uninstall", which opens the maintenance tool of the app.
- **Install or make a setup** opens a setup file, or the prompt for an AI agent that makes a setup.

"More options" on the home screen has the prompt for installing with an AI agent and the folder with the logs. The hub finds the apps through the install records in `%LOCALAPPDATA%\AppRecipes\installs`: every record with a maintenance tool is one app, and the tool has its recipe and variables. The hub remembers the backup folder and the last backups in `%LOCALAPPDATA%\AppRecipes\hub.json`.

`AppRecipes update-tool <recipe.json>` gives the maintenance tool of an installed app the newer recipe with the same id, with its icon and this program, without installing the app again. Only the recipe's `maintenanceTool` steps run, with the variables and options of the install.

`AppRecipes install-hub` copies the program to `%LOCALAPPDATA%\Programs\App Recipes` and adds the Start menu entry App Recipes. `AppRecipes apps` lists the installed apps on the command line.

## Make a recipe

You can write a recipe by hand, start from a draft, or let an AI agent write it. [docs/making-a-setup.md](docs/making-a-setup.md) describes every step, and [Recipe format](#recipe-format) lists everything that a recipe can contain.

### Draft a recipe from two folders

```
AppRecipes capture --clean <folder> --modded <folder> --out <new folder> [--name <name>] [--registry <key>]...
```

This compares a clean folder with the same folder after you installed the mods, reads the listed registry keys with their subkeys, and writes a draft into a new folder:

- `payload\mods` contains every file that is new or different in the modded folder, as a hard link when the output is on the same drive, otherwise as a copy.
- `recipe.json` places the mod files, then the clean files with `"existing": "keep"`, then recreates each junction and registry value.
- `private\` contains registry values whose key or name looks secret, for example `ergc`, a key or a serial. The recipe reads them with `valueFromFile`.
- `capture-report.txt` lists what the draft does not cover: files that the mod removed, symbolic links, and registry values of unsupported types. It also lists every place that contains your user folder, see [Find your user folder](#find-your-user-folder).

We never follow a link while reading, and write only into the new output folder.

### Draft a recipe from an installer

```
AppRecipes record --out <new folder> [--name <name>] -- <installer> [arguments]
AppRecipes draft-recording <recording.json> --out <new folder> [--name <name>]
```

`record` starts an installer and records the files and registry values that it writes and deletes. This needs administrator rights, because Windows allows such a recording only then. The recording is `recording.json` in the output folder, with a draft of the recipe in the folder `draft` next to it. `draft-recording` writes a draft from an earlier recording again.

### Find your user folder

```
AppRecipes find-user-folder [<folder or file>]... [--registry <key>]...
```

Some apps write full paths such as `C:\Users\Name\Saved Games` into their settings. Such a path is wrong on a PC with another user name. This command lists the files and registry values that contain the folder of the current user, and changes nothing. Many apps repair their paths themselves, so check each place. Where the app does not repair the path, add an `editText`, `registry` or `editRegistry` step that writes it with a variable such as `{Documents}` or `{Root}`.

### Use an AI agent

An AI agent such as [Claude Code](https://claude.com/claude-code) can install an app from a setup file or a recipe, or make a recipe and a setup file from an app on this PC. App Recipes gives the agent a prompt in a window with a button that copies it.

- `AppRecipes agent` opens a window that asks which of the two you want. The hub has "Make a setup" and, under "More options", installing with an agent.
- The home screen of a setup window has the link "Install with an AI agent", which shows the prompt for installing that setup.
- `AppRecipes agent install` and `AppRecipes agent make` open the prompt for one task, and `--print` prints it instead.

The prompt tells the agent what to ask you first: which setup file or recipe to install, or which app to make a setup of. Then come the rules in [docs/agent-rules.md](docs/agent-rules.md) and the guide for the task, [docs/installing-a-setup.md](docs/installing-a-setup.md) or [docs/making-a-setup.md](docs/making-a-setup.md). We build these documents into the program.

## Pack a setup file

```
AppRecipes pack recipe.json [--payload <folder>] --out <setup.exe> [--compact]
AppRecipes convert <old setup.exe> --out <setup.exe>
```

A setup file contains a recipe and its payload, so another person can install it without this repository. It is three files with the same name. Keep them together, and rename all three when you rename one.

- `Name setup.exe` is this program, with the icon of the recipe when it has one.
- `Name setup.zip` is the data archive. It has the payload files that the recipe places with `"mode": "link"`, which an install never changes, such as game files and mods, with `manifest.txt` and `README.txt`.
- `Name setup.user.zip` is the user archive. It has the recipe folder under `recipe/` and the payload files that the recipe places with `"mode": "copy"`, such as settings and saves, with `user-manifest.txt`.

Each manifest has the SHA-256 of every other file of its archive. Both archives are ordinary zip files whose comment is 32 bytes: the start of the archive in its file, its length and the marker `APPRECIPES-PACK2`.

### Update a setup file

Packing onto an existing setup updates it. We write the program and the user archive again, because they are small. We compare the payload with `manifest.txt` and update the data archive in place: the new and changed files go after its end, followed by a new central directory that leaves out the files that are gone or replaced. The bytes of those files stay in the archive as unused space, so an update writes only the changed files, also on a network share. When the unused space passes a quarter of the archive and 16 MB, or with `--compact`, we copy the entries in use into a new archive. An update writes only after the old end of the archive, and while it runs, `Name setup.zip.update` holds the old length. When an update fails, we cut the archive back to that length, and the next pack does the same after an update that was killed.

### Setup files of an older version

Before version 0.3, a setup was one file, the program followed by one archive, or the program and one `.zip` file, with the marker `APPRECIPES-PACK1`. Setups of this version still read them. `convert` writes such a setup as the three files of this version. It copies the compressed data of each file as it is, without unpacking it, and uses this program with the icon of the recipe.

### How the archives are written

We compress the files in parallel, on every processor core, with the deflate of .NET, and write the zip entries ourselves, with zip64 sizes and offsets. A file that shrinks by less than a tenth in a test of its first megabyte, such as music or video, is stored without compression. The compressed data is first written to a work folder in `%TEMP%`, also when the setup goes to a network share. The libraries that App Recipes uses, [SharpZipLib](https://github.com/icsharpcode/SharpZipLib) (for CRC-32) and [SharpCompress](https://github.com/adamhathcock/sharpcompress), are inside `AppRecipes.exe`, embedded at build time by [Costura.Fody](https://github.com/Fody/Costura), so the program, every setup and every maintenance tool stay one file. We leave out the recipe's `private` folder and log files. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) has the licence of [SharpZipLib](https://github.com/icsharpcode/SharpZipLib).

### What happens when you start a setup file

Started without a recipe path, the setup program uses the recipe in its user archive. It works like AppRecipes.exe, with the window, `--set`, `uninstall` and `backup-saves`. It first unpacks the recipe into a new folder in `%LOCALAPPDATA%\AppRecipes\unpack`, and then the payload, when the window or the plan needs it. We check every unpacked file against the manifest of its archive. A file that does not match stops the setup with the message that the setup file is damaged. When the setup closes, we delete the unpacked folder, one file and one empty folder at a time.

The setup hard-links from the unpacked folder, so the install location must be on the same drive as `%LOCALAPPDATA%`. The plan stops with a message when it is not. After the unpacked folder is deleted, the installed files keep their contents, and each has one name fewer.

### Get the files out without installing

A setup file never locks its files in. `setup.exe --extract <new folder>` unpacks and checks everything without installing, and any zip tool opens both archives, even when the program no longer runs. Every data archive also contains a `README.txt` that explains this. The full description is in [Getting the files out of a setup file](docs/getting-files-out-of-a-setup.md).

### Size

A setup is about as large as its payload after compression, plus the unused space of updates. On a FAT32 drive, such as some USB sticks, a file cannot be larger than 4 GB, so a large `.zip` needs NTFS or exFAT.

## Safety rules

The engine follows these rules for every recipe, and the tests check them:

- **It writes only inside the folders listed in `writeRoots`.** It refuses a root that is the root of a drive, inside the Windows folder, or exactly Program Files, the user profile, Documents or AppData.
- **It never writes, deletes or renames through a junction or symbolic link.** It checks every existing folder from the write root down to the file. A write root inside a link is refused as well.
- **It never follows a link when it reads a source folder.** A link inside a source folder stops the install.
- **It never deletes a folder with its contents.** It removes single files, junctions and empty folders, and only ever the link itself, never what it points to.
- **Every delete goes through one function** that opens the item without following links, checks through that handle that it is the expected kind of item and that its real location is exactly the given path, and then deletes through the same handle. A link anywhere on the path, even one created after our earlier checks, makes the delete fail.
- **Before it replaces a file, it moves the file to `%LOCALAPPDATA%\AppRecipes\backups`,** so uninstall can put it back. Moving one name of a hard-linked file keeps its other names linked.
- **It deletes a hard link without changing the read-only flag of the other links.** That keeps a read-only original folder (Base) read-only.
- **Before it edits a file that has other hard links, it gives the file its own copy,** so that the edit does not reach Base.
- **It writes registry values only inside the keys listed in `registryRoots`, which must name a vendor and a product, such as `Software\Vendor\Product`.** A program that keeps its settings directly in `Software\Name` gets that exact key in `registryKeys`: the recipe may set values in it, but create no subkeys. Under `Software\Classes`, a recipe writes only the link handlers of its own `urlProtocol` steps. Windows keeps the compatibility options of all programs in one key, `Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers` under HKCU. A recipe can write there only with a `compatibility` step, and only for a program inside its `writeRoots`.

## Recipe format

This is a small but complete recipe:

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

A `{Name}` in any text is replaced with the variable of that name. An unknown name stops the install. These variables are always available: `RecipeDir`, `Payload`, `Documents`, `Desktop`, `LocalAppData`, `AppData` and `StartMenu`.

### Contents and notes

A recipe can also list what the install contains under `contents`, for the person who installs it. Each entry has a `name`, and optionally:

| Field | Meaning |
|---|---|
| `version`, `date` | The release and its date. Required when the entry names a downloaded file. |
| `author`, `license` | Who made it, and its license. |
| `source` | The page about the add-on. |
| `download`, `file`, `sha256` | Where the file was downloaded from, its name, and its SHA-256. |
| `description` | What it does, in plain words. |
| `changes` | What we changed in it ourselves, one entry per change: a patched file, edited settings, our own build. |
| `usage` | How to use or set it up: its keys, menus and settings files, one entry each. |
| `when` | The option it belongs to. |

The window shows the list under "What's included", and the plan on the command line prints it. The maintenance tool writes it to `CONTENTS.md` in its folder, with only the parts of the options that were installed, and the hub opens that file from "More", "Guide and contents". The file starts with the `usage` of every add-on, so the keys and menus are in one place. `notes` are for what the person must do by hand after the install.

### Parts

A recipe can list its `parts`, such as two builds of a game, each with an `id`, a `label`, a `folder` and optionally `when` with the option it belongs to. A save location can belong to a part with `"part"`. Without it, every part shares the save location. The hub shows the parts of each app under the app, each with its own backup. `backup-saves --part <id>` backs up the saves of that part and the shared ones, into a folder named after the part. A backup of everything has a folder for each part and the folder Shared.

### Identity, icon and packager

A recipe should have an `id` that never changes, such as `"id": "gtaiv"`, with lower case letters, digits and dashes. Together with the install location, it identifies the install record, so the name, the step titles and the other write folders can change later. Without `id`, we use the name in lower case. A record from before ids existed moves to its new name at the next install or uninstall.

A recipe can have an `icon`: a `.png` or `.ico` file directly in the recipe folder, such as `"icon": "icon.png"`. The setup window, the hub and the maintenance tool show it. `AppRecipes icon <program.exe> --out icon.png` saves the icon of a program in the largest size that the program has. Without `icon`, the windows show no icon.

A recipe can name its packager in `packagedBy`. The setup window shows it on its bottom line, before the program's own name, version and author. The project file `engine\AppRecipes.csproj` sets those three (Product, Version and Company), and the program reads them from its own file.

### Options

Every step can have a `title` for the log, and a `when` with an option id. A step with `when` only runs when that option is ticked, so each step is written once, whatever the combination of options.

An option can list other options in `requires`. Ticking it ticks those options, and unticking one of them unticks it, in the window and on the command line. We refuse a recipe in which an option requires an unknown option, or requires itself through other options.

Options that belong together, such as the builds of a game, can form a group in `optionGroups`, with a `label`, their `options` and a rule in `choose`: `atLeastOne` or `exactlyOne`. The setup window shows each group under its label, with radio buttons for `exactlyOne`, and keeps Next disabled until the ticked options satisfy every group. Every install checks the groups too, also on the command line. We refuse a recipe in which a group lists an unknown option, an option is in two groups, an option requires another option of its `exactlyOne` group, or the default options already break a group.

```json
"optionGroups": [
  { "label": "Builds", "options": ["faithful", "rtx"], "choose": "atLeastOne" }
]
```

### Steps

| Kind | Fields | What it does |
|---|---|---|
| `requireSteamApp` | `appId`, `saveAs`, `buildId` (optional) | Finds the game in the Steam libraries and saves its install folder in the variable `saveAs`. When the game is missing, opens its install page in Steam and stops. |
| `download` | `sha256`, `saveAs`, `url` or `"manual": true` with `page`, `fileName`, `title`, `extract` (optional) | Gets a file once into `%LOCALAPPDATA%\AppRecipes\downloads\<sha256>`, checks its SHA-256, unpacks it when it is a zip, 7z or RAR archive, and saves the folder with the result in the variable `saveAs`. A later `files` step places the files. With `url` we download it. With `"manual": true` the person downloads it from `page` and chooses it, for example a file behind a sign-in. The person can also choose a file for any automatic download, and then we do not download it. The name of the chosen file does not matter, because we check its SHA-256, and we never change the chosen file. |
| `moveFolder` | `from`, `to` | Moves a real folder to a new path on the same drive, as a rename, for example the store folder of a game that becomes the clean Base of a build. Already in place when `to` exists and `from` is missing or a link. Stops when both are real folders. The uninstall moves it back when the old path is free. |
| `readOnly` | `path` | Makes every file in the folder read-only, for example the clean Base of a build. Hard links share the flag. The uninstall clears it on exactly the files that the step changed. |
| `maintenanceTool` | `folder`, `shortcut` (optional) | Installs [the maintenance tool](#the-maintenance-tool), and a shortcut to it. |
| `files` | `from`, `to`, `mode` (`link` or `copy`), `readOnly`, `existing` (`error`, `keep` or `replace`) | Places every file from `from` at the same path under `to`. `link` makes hard links, which use no extra disk space. A file with the same contents that is already at the target stays untouched: the install takes it over, and the uninstall removes it while it is unchanged. `existing` decides what happens to a different file already at the target. Use `keep` when a later step edits or replaces some of the files. |
| `folder` | `path` | Creates an empty folder when it does not exist, for example as the target of a junction. |
| `junction` | `path`, `target`, `keepExisting` (optional) | Makes `path` a junction to `target`, or points an existing junction at `target`. With `"keepExisting": true`, an existing junction keeps its target, for a junction that the person switches between builds. Stops when `path` is a real folder, unless an earlier `moveFolder` step moves it away. |
| `editText` | `file`, `find`, `replace` | Replaces every match of the regular expression `find` with `replace`, after filling in the variables in `replace`. `$1`, `$2` and so on in `replace` are the groups of `find`. Write `find` so that it also matches the wanted result, such as `^Windowed = \d`. No match stops the install. |
| `registry` | `key`, `name`, `value`, `type` (`string`, `expandString`, `dWord` or `qWord`), `existing` (`replace` or `keep`) | Sets one registry value. With `existing` set to `keep`, a value that is already there stays as it is, for a value that the program itself writes. |
| `editRegistry` | `key`, `name`, `find`, `replace` | Edits part of a text value that is already in the registry. `find` and `replace` work as in `editText`. Use it when only a part of the value is wrong, such as the user folder in a list of folders. The step stops the install when the value does not exist or when nothing matches. |
| `shortcut` | `path`, `target`, `arguments`, `workingDirectory`, `icon` | Creates or updates a `.lnk` file. |
| `urlProtocol` | `scheme`, `description`, `command` | Registers a handler for links of a custom scheme, such as `hedgemm:`, for the current user, in `HKCU\Software\Classes\<scheme>`. This is the only way a recipe writes under `Software\Classes`. We refuse schemes of Windows, the web and well-known programs, such as `http`, `file`, `steam` or any `ms-` scheme. The uninstall removes the handler. |
| `compatibility` | `program`, `dpiScaling` (`application`, `system` or `systemEnhanced`) | Sets "Override high DPI scaling behavior" of a program for the current user, as in its Properties under Compatibility. With `application`, an old game sees the full resolution on a screen with display scaling. The other compatibility options of the program stay as they are. |
| `run` | `program`, `arguments`, `unlessExists` | Runs an outside program, such as a runtime installer, unless the file or folder in `unlessExists` exists. |

## Folders and tests

| Folder | Contents |
|---|---|
| `engine` | The source of `AppRecipes.exe`, a C# program for .NET Framework 4.8. |
| `examples` | Two small recipes with stand-in files. |
| `recipes` | One folder per setup, each with a `recipe.json`. |
| `payloads` | The files for each recipe. This folder is not in git, because it is large. |
| `docs` | Guides for installing a setup, for making one, and for getting the files out of a setup file. |
| `tests` | `Test-Engine.ps1`, which runs the engine on a sample setup in a temporary folder, and `Test-Recording.ps1`, which tests `record`. |

Build the engine first, and then run the tests:

```powershell
dotnet build engine -c Release
powershell -ExecutionPolicy Bypass -File tests\Test-Engine.ps1
```

`Test-Recording.ps1` needs administrator rights.

## Licence

App Recipes is free software, under the GNU General Public License, version 3. The full text is in [LICENSE](LICENSE). Copyright João Ricardo Lourenço.
