# App Recipes

With App Recipes you install an app or a modded game from a **recipe**, a text file with every step in order. It is a program for Windows 10 and 11.

**What it is for.** A modded game often takes hours to put together: dozens of downloads, files that must be copied in the right order, edited settings and registry values. With App Recipes you write all of this down once. From then on, you can put everything back from one setup file, on this PC or on another one. Before an install you see what will change, and afterwards you can undo it.

![The options page of my GTA San Andreas setup, with the install location and the three builds](docs/pictures/gtasa-options.png)

**It is a personal tool.** I made it for my own games, and I share it because it may be useful to others. The recipes in `recipes` are for my own setups. Every mod is listed there with the author, the version and the source, but the files are not included. Games and mods belong to their authors, and you get them from there.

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
| **Recipe** | the file `recipe.json` with the steps. One step can be for a whole folder, such as "place everything in `payload\main` in the main folder", so you do not list single files. |
| **Payload** | the folder with the files to install. |
| **Setup file** | a recipe and its payload, packed into one program with two archives next to it. |
| **Hard link** | a second name for the same file on the same drive. It takes no extra space, so a modded copy of a game can stand next to the original one. |

## Try it

There is no finished program to download yet, so you build it first. You need the .NET SDK. In the folder of this repository, run:

```powershell
dotnet build engine -c Release
```

The program is then `engine\bin\Release\net48\AppRecipes.exe`. .NET Framework 4.8 is part of Windows 10 and 11, so you do not have to install anything else.

Two examples come with small stand-in files:

| Example | What it shows |
|---|---|
| [`examples/portable-tool`](examples/portable-tool/recipe.json) | the smallest useful recipe: copy a program, change one line of its settings, and add a Start menu entry |
| [`examples/modded-game`](examples/modded-game/recipe.json) | a game with mods next to the original. The game files are hard links, the textures are an option, and the settings can be backed up |

With a dry run you see the plan, and nothing changes:

    engine\bin\Release\net48\AppRecipes.exe examples\portable-tool\recipe.json --payload examples\portable-tool\payload --dry-run

This is the main step of the second example:

```json
{ "kind": "files", "title": "Mods", "from": "{Payload}\\mods", "to": "{Modded}", "mode": "link" }
```

For a full recipe, look at [`recipes/gtasa`](recipes/gtasa/recipe.json), my GTA San Andreas. There are three builds of the game side by side: the original look, [SA Proper Shaders](https://www.patreon.com/djjr) with [RoSA](https://www.patreon.com/jessica_natalia), and [SA_DirectX](https://www.patreon.com/cw/sadx3) with [RoSA](https://www.patreon.com/jessica_natalia). Files that are the same in more than one build are hard links, so they are on the drive only once.

## Install from a recipe or a setup file

**With a setup file,** start `setup.exe` and follow the window, see [The setup window](#the-setup-window). Keep its two `.zip` files next to it.

**With a recipe,** give its path on the command line:

```powershell
AppRecipes.exe recipes\gtaiv\recipe.json --payload payloads\gtaiv
```

If there are options in the recipe, a window opens first, with one checkbox for each option. Then you see the full plan, and nothing changes until you type `yes`.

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

When you start `AppRecipes.exe` without arguments, you get the setup window for the `recipe.json` next to it. When there is none, you get [the hub](#the-app-recipes-hub).

In every step we check the current state first and change only what differs, so you can run a recipe again at any time. We write a log file for each install. Administrator rights are necessary only when there are machine-wide registry keys in the recipe.

### Downloads

For some recipes, files must be downloaded first, by you or automatically. The setup window then has a page with one card for each file, with the title of the step, the file name, its state, a link to the download page and a "Choose file…" button. You can press Install when every file that you must provide is chosen and has the right SHA-256, a checksum with which we make sure that it is exactly the expected file.

On the command line, give a chosen file with `--file <file name>=<path>`. We check all chosen files before an install changes anything.

## Uninstalling

```powershell
AppRecipes.exe uninstall recipes\nfsu2\recipe.json
```

We record every change of an install in `%LOCALAPPDATA%\AppRecipes\installs`, one file per recipe and install location. We save the record after every change, so it is exact even when an install stops halfway. Files that were in the way, and the originals of edited files, go to `%LOCALAPPDATA%\AppRecipes\backups`.

When you uninstall, we undo only recorded changes, the newest first, and only what nobody changed after the install:

- We delete a file only when it is still the file we placed: the same file identity for a hard link, the same SHA-256 for a copy. A file that changed since the install, such as a save, goes to the backups folder instead.
- We remove a folder only when we created it, it is a real folder and it is empty.
- We remove a junction only when it still leads to the folder that we set, and never touch that folder.
- We change a registry value only when it is still the one we set, and then put back the old value or remove it. We remove a key only when we created it and it is empty.
- We restore a backup only to a free path, never over a file.
- Anything else stays in place, and we list it. Such changes stay in the record, so you can run the uninstall again.

As in an install, you see the plan first and have to confirm it. The exit code is 3 when changes were left in place. Administrator rights are necessary only when there are machine-wide registry values in the record.

## Backing up saves

In a recipe you can list the folders with the saves and settings of the app, and a default folder for backups. Then you can back them up with the button "Back up saves", in the setup window, the maintenance tool or the hub, or on the command line:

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

`include` lists file patterns relative to `path`. `*` matches within one folder, and `**\\` matches any number of folders. Without `include`, we back up every file in the folder.

We copy the files into a new folder named after the date, the time and the recipe, for example `20260101_120000_Sample-game`, with one subfolder per save location. We compare the SHA-256 of every copy with its original and write the hashes to `manifest.txt`. We never follow a junction or symbolic link inside a save folder, and only list it in the log. We refuse a backup folder inside a save folder, and a drive root or another protected folder as the backup folder.

`--part` backs up one part of an app that has several, see [Recipe format](#recipe-format).

There is no restore command yet. To restore a backup, copy the files back by hand.

## The windows of the program

### The setup window

The window opens on a home screen, where nothing happens by itself. When the app is already installed, you see where, with the buttons "Back up saves" and "Uninstall".

![The home screen of a setup that is already installed](docs/pictures/gtasa-home.png)

An install has four steps, shown in a bar. You can go back to a finished step:

1. **Options:** the install location (the recipe's variable `Root`), the necessary space and the free space, and the components. You can change everything here without starting anything.
2. **Check:** after Next, we unpack and check a setup file and compare the recipe with this PC. Nothing is installed. You can cancel the check.
3. **Review:** what we would add or change, warnings, the downloads to choose, what is already in place, and the notes for after the install.
4. **Install:** the only step that changes the PC, and only after you press Install.

This is the check, and then the review with everything that would change:

![The Check step, in which nothing changes on the PC](docs/pictures/gtasa-check.png)

![The Review step, with everything that would be added or changed](docs/pictures/gtasa-review.png)

There is a separate log for each screen, behind "Show log". You can select and copy lines there, or save the whole log. An unexpected error goes to a crash log in `%LOCALAPPDATA%\AppRecipes\logs`.

The logs of installs, uninstalls and backups are in the same folder.

### The maintenance tool

You can also install a small copy of App Recipes with the app. With it, you can back up the saves and uninstall later, without the setup file:

```json
{ "kind": "maintenanceTool", "folder": "{Builds}\\_AppRecipes", "shortcut": "{StartMenu}\\AppRecipes\\GTA IV (saves and uninstall).lnk" }
```

- There are three files in the folder: `AppRecipes.exe`, the plain program of about 265 KB without any payload, `recipe.json`, and `installed.json` with the options and the variables of the install. When the install runs from a packed setup, we copy only the program part of the setup file.
- `{StartMenu}` is the Start menu's Programs folder. For a shortcut there, add a write root such as `{StartMenu}\\AppRecipes`.
- When you start it from there, you see the save and settings folders of this install, with "Back up saves", "Uninstall" and "What's included". You cannot install with it, because there is no payload. On the command line, `backup-saves` and `uninstall` work the same way, without a recipe path.
- When you uninstall, we remove the tool too. In Windows, the file of a running program cannot be deleted, so we move `AppRecipes.exe` to the backups in `%LOCALAPPDATA%\AppRecipes\backups` instead.

For "Back up saves" you choose a folder, both in the setup window and in the maintenance tool. The first suggestion is the `saveBackupFolder` of the recipe.

### The App Recipes hub

The hub is the main window. You get it when you start App Recipes without a recipe, for example from the Start menu or with a double-click on `AppRecipes.exe`. There are two choices:

![The main window with My apps, and Install or make a setup](docs/pictures/hub.png)

- **My apps** is the list of every app installed with App Recipes on this PC, with the folders and the last backup. With "Back up saves" you choose a folder, and we make a new folder there with a checked copy of every save and settings file. The first suggestion is the folder you used last. Under "More" are "Open the install folder" and "Uninstall", for which the maintenance tool of the app opens.
- **Install or make a setup** is for opening a setup file, or for copying the prompt with which an AI agent can make a setup.

This is the list of my games, and the page for installing or making a setup:

![My apps, with a backup button for each build of a game](docs/pictures/hub-apps.png)

![Install an app from a setup file, or make a setup with an AI agent](docs/pictures/hub-setup.png)

Under "More options" on the home screen are the prompt for installing with an AI agent and the folder with the logs. We find the apps through the install records in `%LOCALAPPDATA%\AppRecipes\installs`: every record with a maintenance tool is one app, and the recipe and the variables are next to that tool. The backup folder and the last backups are saved in `%LOCALAPPDATA%\AppRecipes\hub.json`.

With `AppRecipes update-tool <recipe.json>` you update the maintenance tool of an installed app to a newer recipe with the same id, without installing the app again. Only the `maintenanceTool` steps of the recipe run, with the variables and options of the install.

`AppRecipes install-hub` copies the program to `%LOCALAPPDATA%\Programs\App Recipes` and adds the Start menu entry App Recipes. `AppRecipes apps` lists the installed apps on the command line.

## Make a recipe

You can write a recipe by hand, start from a draft, or let an AI agent write it. [docs/making-a-setup.md](docs/making-a-setup.md) describes every step, and [Recipe format](#recipe-format) lists everything that a recipe can contain.

### Draft a recipe from two folders

```
AppRecipes capture --clean <folder> --modded <folder> --out <new folder> [--name <name>] [--registry <key>]...
```

We compare a clean folder with the same folder after you installed the mods, read the listed registry keys with the subkeys, and write a draft into a new folder:

- `payload\mods` contains every file that is new or different in the modded folder, as a hard link when the output is on the same drive, otherwise as a copy.
- `recipe.json` contains the steps for the mod files, then for the clean files with `"existing": "keep"`, and then for each junction and registry value.
- `private\` contains registry values whose key or name looks secret, for example `ergc`, a key or a serial. In the recipe they are read with `valueFromFile`.
- `capture-report.txt` is a list of what is not in the draft: files that are gone in the modded folder, symbolic links, and registry values of unsupported types. In it is also every place that contains your user folder, see [Find your user folder](#find-your-user-folder).

We never follow a link while reading, and write only into the new output folder.

### Draft a recipe from an installer

```
AppRecipes record --out <new folder> [--name <name>] -- <installer> [arguments]
AppRecipes draft-recording <recording.json> --out <new folder> [--name <name>]
```

With `record` you start an installer and get a list of the files and registry values that were written and deleted. You need administrator rights for this, because such a recording is not allowed without them in Windows. The recording is `recording.json` in the output folder, with a draft of the recipe in the folder `draft` next to it. With `draft-recording` you make a draft from an earlier recording again.

### Find your user folder

```
AppRecipes find-user-folder [<folder or file>]... [--registry <key>]...
```

In the settings of some apps there are full paths such as `C:\Users\Name\Saved Games`. Such a path is wrong on a PC with another user name. With this command you get a list of the files and registry values with the folder of the current user, and nothing changes. In many apps a wrong path is repaired at the next start, so check each place. Where it is not, add an `editText`, `registry` or `editRegistry` step with a variable such as `{Documents}` or `{Root}`.

### Use an AI agent

You can use an AI agent such as [Claude Code](https://claude.com/claude-code) to install an app from a setup file or a recipe, or to make a recipe and a setup file from an app on this PC. You copy a prompt from a window and paste it into the agent.

- With `AppRecipes agent` a window opens, in which you choose one of the two. In the hub, they are "Make a setup" and, under "More options", "Install an app with an AI agent".
- On the home screen of a setup window is the link "Install with an AI agent", with the prompt for that setup.
- With `AppRecipes agent install` and `AppRecipes agent make` you get the prompt for one task directly, and with `--print` it is printed instead.

The prompt begins with the questions that you answer first: which setup file or recipe to install, or which app to make a setup of. Then come the rules in [docs/agent-rules.md](docs/agent-rules.md) and the guide for the task, [docs/installing-a-setup.md](docs/installing-a-setup.md) or [docs/making-a-setup.md](docs/making-a-setup.md). We build these documents into the program.

## Pack a setup file

```
AppRecipes pack recipe.json [--payload <folder>] --out <setup.exe> [--compact]
AppRecipes convert <old setup.exe> --out <setup.exe>
```

A setup file contains a recipe and the payload, so another person can install it without this repository. It is three files with the same name. Keep them together, and rename all three when you rename one.

- `Name setup.exe` is this program, with the icon of the recipe when there is one.
- `Name setup.zip` is the data archive. It contains the payload files with `"mode": "link"`, which stay as they are, such as game files and mods, with `manifest.txt` and `README.txt`.
- `Name setup.user.zip` is the user archive. It contains the recipe folder under `recipe/` and the payload files with `"mode": "copy"`, such as settings and saves, with `user-manifest.txt`.

Each manifest has the SHA-256 of every other file of its archive. Both archives are ordinary zip files whose comment is 32 bytes: the start of the archive in its file, its length and the marker `APPRECIPES-PACK2`.

### Update a setup file

When you pack onto an existing setup, we update it. We write the program and the user archive again, because they are small. We compare the payload with `manifest.txt` and update the data archive in place: the new and changed files go after its end, followed by a new central directory that leaves out the files that are gone or replaced. The bytes of those files stay in the archive as unused space, so an update writes only the changed files, also on a network share. When the unused space passes a quarter of the archive and 16 MB, or with `--compact`, we copy the entries in use into a new archive. An update writes only after the old end of the archive, and while it runs, `Name setup.zip.update` holds the old length. When an update fails, we cut the archive back to that length, and the next pack does the same after an update that was killed.

### Setup files of an older version

Before version 0.3, a setup was one file, the program followed by one archive, or the program and one `.zip` file, with the marker `APPRECIPES-PACK1`. You can still open them with this version. With `convert` you turn such a setup into the three files of this version. We copy the compressed data of each file as it is, without unpacking it.

### How the archives are written

We compress the files in parallel, on every processor core, with the deflate of .NET, and write the zip entries ourselves, with zip64 sizes and offsets. A file that shrinks by less than a tenth in a test of its first megabyte, such as music or video, is stored without compression. The compressed data is first written to a work folder in `%TEMP%`, also when the setup goes to a network share. The libraries that App Recipes uses, [SharpZipLib](https://github.com/icsharpcode/SharpZipLib) (for CRC-32) and [SharpCompress](https://github.com/adamhathcock/sharpcompress), are inside `AppRecipes.exe`, embedded at build time by [Costura.Fody](https://github.com/Fody/Costura), so the program, every setup and every maintenance tool stay one file. We leave out the recipe's `private` folder and log files. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) has the licence of [SharpZipLib](https://github.com/icsharpcode/SharpZipLib).

### What happens when you start a setup file

Without a recipe path, we use the recipe in the user archive. Everything else is as in AppRecipes.exe, with the window, `--set`, `uninstall` and `backup-saves`. We first unpack the recipe into a new folder in `%LOCALAPPDATA%\AppRecipes\unpack`, and the payload only when it is necessary for the check or the plan. We check every unpacked file against the manifest of its archive. When a file does not match, we stop with the message that the setup file is damaged. When the setup closes, we delete the unpacked folder, one file and one empty folder at a time.

We make hard links to the unpacked files, so the install location must be on the same drive as `%LOCALAPPDATA%`. The plan stops with a message when it is not. The installed files stay complete after the unpacked folder is deleted, because each of them is a second name for the same data.

### Get the files out without installing

You can always get the files out. With `setup.exe --extract <new folder>` you unpack and check everything without installing, and you can open both archives with any zip tool, even when the program no longer runs. There is also a `README.txt` about this in every data archive. The full description is in [Getting the files out of a setup file](docs/getting-files-out-of-a-setup.md).

### Size

A setup is about as large as the payload after compression, plus the unused space of updates. On a FAT32 drive, such as some USB sticks, a file cannot be larger than 4 GB, so a large `.zip` needs NTFS or exFAT.

## Safety rules

These rules apply to every recipe, and there are tests for them:

- **We write only inside the folders listed in `writeRoots`.** We refuse a root that is the root of a drive, inside the Windows folder, or exactly Program Files, the user profile, Documents or AppData.
- **We never write, delete or rename through a junction or symbolic link.** We check every existing folder from the write root down to the file, and also refuse a write root inside a link.
- **We never follow a link in a source folder.** When there is a link in one, the install stops.
- **We never delete a folder together with the contents.** We remove single files, junctions and empty folders, and of a link only the link itself.
- **Every delete goes through one function** that opens the item without following links, checks through that handle that it is the expected kind of item and that its real location is exactly the given path, and then deletes through the same handle. A link anywhere on the path, even one created after our earlier checks, makes the delete fail.
- **Before we replace a file, we move it to `%LOCALAPPDATA%\AppRecipes\backups`,** so that you get it back when you uninstall. Other hard links to the same file stay as they are.
- **We delete a hard link without changing the read-only flag of the other links.** So a read-only original folder (Base) stays read-only.
- **Before we edit a file with other hard links, we make a separate copy of it,** so that the file in Base does not change.
- **We write registry values only inside the keys listed in `registryRoots`, with a vendor and a product, such as `Software\Vendor\Product`.** When the settings of a program are directly in `Software\Name`, list that exact key in `registryKeys`. You can then set values in it, but create no subkeys. Under `Software\Classes`, we write only the link handlers from `urlProtocol` steps. In Windows, the compatibility options of all programs are in one key, `Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers` under HKCU. We write there only for a `compatibility` step, and only for a program inside the `writeRoots`.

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

You can also list what is in the install under `contents`, for the person who installs it. Each entry has a `name`, and optionally:

| Field | Meaning |
|---|---|
| `version`, `date` | The release and its date. Required when the entry names a downloaded file. |
| `author`, `license` | Who made it, and its license. |
| `source` | The page about the add-on. |
| `download`, `file`, `sha256` | Where the file was downloaded from, its name, and its SHA-256. |
| `description` | What it does, in plain words. |
| `changes` | What we changed in it ourselves, one entry per change: a patched file, edited settings, our own build. |
| `usage` | How to use it or set it up: the keys, menus and settings files, one entry each. |
| `when` | The option for this entry. |

You find the list under "What's included" in the window, and in the plan on the command line. We also write it to `CONTENTS.md` next to the maintenance tool, with only the options that were installed. In the hub, you open that file with "More", "Guide and contents". It starts with the `usage` of every add-on, so the keys and menus are in one place. `notes` are for what the person must do by hand after the install.

![What's included, with how to use each mod and what I changed](docs/pictures/gtasa-contents.png)

### Parts

You can list `parts`, such as two builds of a game, each with an `id`, a `label`, a `folder` and optionally `when` with an option. With `"part"`, a save location is only for that part. Without it, the save location is for all parts. In the hub, the parts are listed under the app, and you can back up each one separately. With `backup-saves --part <id>` you back up the saves of that part and the shared ones, into a folder named after the part. In a backup of everything, there is a folder for each part and the folder Shared.

### Identity, icon and packager

Give a recipe an `id`, such as `"id": "gtaiv"`, with lower case letters, digits and dashes, and never change it. We find the install record by the `id` and the install location, so you can change the name, the step titles and the other write folders later. Without `id`, we use the name in lower case. An older record without an id is renamed at the next install or uninstall.

With `icon` you add an icon: a `.png` or `.ico` file directly in the recipe folder, such as `"icon": "icon.png"`. You see it in the setup window, the hub and the maintenance tool. With `AppRecipes icon <program.exe> --out icon.png` you save the icon of a program in the largest size.

With `packagedBy` you add the name of the person who made the setup. It is on the bottom line of the setup window, before the name, version and author of App Recipes. Those three are Product, Version and Company in the project file `engine\AppRecipes.csproj`.

### Options

Every step can have a `title` for the log, and a `when` with an option id. A step with `when` only runs when that option is ticked, so each step is written once, whatever the combination of options.

In `requires` you can list other options that are necessary for an option. When you tick it, those are ticked too, and when you untick one of them, it is unticked, in the window and on the command line. We refuse a recipe with an unknown option in `requires`, or with options that require each other in a circle.

Options that belong together, such as the builds of a game, can form a group in `optionGroups`, with a `label`, their `options` and a rule in `choose`: `atLeastOne` or `exactlyOne`. In the setup window, each group is under the label, with radio buttons for `exactlyOne`, and Next is disabled until the choice fits every group. We check the groups at every install, also on the command line. We refuse a recipe with an unknown option in a group, with an option in two groups, with two options of an `exactlyOne` group that require each other, or with default options that do not fit a group.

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
