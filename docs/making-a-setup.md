# Making a setup with App Recipes

This guide is for an AI agent that helps a person turn an app installed on their PC, with its add-ons and settings, into an App Recipes recipe and a setup file. An example is a game with its mods. The setup installs the app again, on this PC or another one, and can undo the install.

In the commands below, `AppRecipes` stands for the full path of the App Recipes program. `AppRecipes --help` lists every command. Follow the rules in [agent-rules.md](agent-rules.md).

## What to ask first

Ask these questions before you do anything else, and wait for the answers. Ask a few at a time.

1. Which app is it?
2. Where is it installed, with the add-ons and settings that the setup should include?
3. Is there a clean copy, without add-ons? For a Steam game, the setup can use the Steam install instead. Otherwise, how can the person get a clean copy?
4. Where are the settings and saves of the app, if the person knows? Which registry keys are there for it?
5. Where should the recipe, the payload and the setup file go? The payload is the folder with the files that the setup installs, and it can be large.
6. Which name should be on the setup as the packager, if any?

## Steps

1. **Back up the settings and saves first,** and tell the person where the backup is. Copy them and compare the copy with the original.

2. **Capture a draft** from the clean copy, the installed folder and the registry keys.

   ```
   AppRecipes capture --clean <clean folder> --modded <installed folder> --out <new recipe folder> --name "<Name>" --registry <key>...
   ```

   This writes `recipe.json`, `payload\mods` and `capture-report.txt` into the new folder. Values that look secret go to `private\`. Files in `payload\mods` are hard links to the files of the installed folder when both are on the same drive. When the app changes one of those files in place, it also changes the payload, so copy any file that the app edits.

3. **Read `capture-report.txt`.** It lists files of the clean copy that the add-ons removed, symbolic links that we did not capture, and registry values of types that the registry step does not support. The draft does not remove files. Decide with the person what to do about each item.

   The report also lists files and registry values that contain the person's user folder, such as `C:\Users\Name`. That path is wrong on a PC with another user name. For each one, find out whether the app repairs the path itself. Where it does not, add a step that writes the path with a variable: `editText` for a file, `registry` for a whole registry value, and `editRegistry` for a part of one. A binary file cannot be edited in this way, so tell the person about it. Before you pack, search the payload and the recipe again with `AppRecipes find-user-folder <folder>... --registry <key>`.

4. **Edit the draft into a recipe.**
   - Give the recipe an `id` that never changes, such as `"id": "sonicorigins"`.
   - Add an icon: save the icon of the main program of the app with `AppRecipes icon <program.exe> --out <recipe folder>\icon.png` and set `"icon": "icon.png"`. Ask the person which program it should come from when the app has several.
   - Give every step a `title` that a person understands.
   - Replace the absolute paths in `variables` with a `Root` variable and paths below it. For a Steam game, use a `requireSteamApp` step for the clean files instead of a clean copy.
   - Use `mode: "copy"` for files that the app or the person edits, such as settings and saves. Use `mode: "link"` for everything else.
   - Add `options` for parts that the person may want to leave out, with `when` on their steps and `requires` between options. When some options belong together, such as two builds of a game, put them in `optionGroups` with `"choose": "atLeastOne"` or `"exactlyOne"`, so that the person cannot leave all of them out or tick two that exclude each other.
   - Add the `saves` section and `saveBackupFolder`.
   - Add `contents`, with one entry for each add-on. Write down every download while you work: the page, the download address, the file name, its SHA-256, the version, the release date, the author and the license. A download address can stop working or point to a newer file later, so record what you actually downloaded. An entry that names a downloaded file needs a version. Write every change you make to an add-on by someone else into `changes`: a patched file (which bytes and why), edited settings, or your own build of it. Write into `usage` how a person uses or sets up the add-on later: the keys, the menu in the app and the settings files. In the hub, this is the guide of the app.
   - Set `packagedBy` when the person gave a name.
   - Put what the person must do by hand in `notes`.
   - Keep `writeRoots` and `registryRoots` as narrow as possible.

5. **Check the recipe with a dry run against the installed app.** Every file must be already in place or an identical file to take over, and every other step already in place, apart from what you expect. Explain anything else to the person. An install takes over identical files without changing them, and a later uninstall removes them while they are unchanged.

   ```
   AppRecipes <recipe folder>\recipe.json --payload <payload folder> --dry-run
   ```

6. **Pack the setup.** `pack` writes three files with the same name: the program, `.zip` with the files the install links, and `.user.zip` with the recipe and the files the install copies, such as settings and saves. Keep the three files together. Packing again onto the same setup updates it in place and writes only what changed.

   ```
   AppRecipes pack <recipe folder>\recipe.json --payload <payload folder> --out "<folder>\<Name> setup.exe"
   ```

7. **Test a real install only with the person's permission,** into a separate test folder, for example with `--set Root=<test folder>`. Compare the result with the installed app, then uninstall the test and check that nothing is left.

8. **Tell the person what you did,** what you were unsure about, and what they should check.
