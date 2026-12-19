# Making a setup with AppRecipes

This guide is for an AI agent that helps a person turn an app installed on their PC, with its add-ons and settings, into an AppRecipes recipe and a setup file. An example is a game with its mods. The setup installs the app again, on this PC or another one, and can undo the install.

In the commands below, `AppRecipes` stands for the full path of the AppRecipes program. `AppRecipes --help` lists every command.

## Rules you must never break

- **Ask the person before every step that changes the PC.** This includes a real install or uninstall, a download, a registry change, and copying or moving their files. Reading files, a dry run and `capture` are fine without asking, because they only write into the new recipe folder.
- **Never start the app.** The person starts it.
- **Never delete, move or write through a junction or symbolic link.** Use AppRecipes for changes. When you must remove test files by hand, remove one file or one empty folder at a time, and remove a link as a link.
- **Never weaken a safety check to make a recipe work.** When AppRecipes refuses a recipe, change the recipe. If you believe the check is wrong, explain it to the person first.
- **Keep private values out of the recipe.** Licence keys, serial numbers and passwords go in the `private` folder next to the recipe, which `pack` leaves out. Never print them.

## What to ask first

Ask these questions before you do anything else, and wait for the answers. Ask a few at a time.

1. Which app is it?
2. Where is it installed, with the add-ons and settings that the setup should include?
3. Is there a clean copy, without add-ons? For a Steam game, the setup can use the Steam install instead. Otherwise, how can the person get a clean copy?
4. Where does the app keep its settings and saves, if the person knows? Which registry keys does it use?
5. Where should the recipe, the payload and the setup file go? The payload is the folder with the files that the setup installs, and it can be large.
6. Which name should the setup show as its packager, if any?

## Steps

1. **Back up the settings and saves first,** and tell the person where the backup is. Copy them and compare the copy with the original.

2. **Capture a draft** from the clean copy, the installed folder and the registry keys.

   ```
   AppRecipes capture --clean <clean folder> --modded <installed folder> --out <new recipe folder> --name "<Name>" --registry <key>...
   ```

   This writes `recipe.json`, `payload\mods` and `capture-report.txt` into the new folder. Values that look secret go to `private\`. Files in `payload\mods` are hard links to the files of the installed folder when both are on the same drive. When the app changes one of those files in place, it also changes the payload, so copy any file that the app edits.

3. **Read `capture-report.txt`.** It lists files of the clean copy that the add-ons removed, symbolic links that we did not capture, and registry values of types that the registry step does not support. The draft does not remove files. Decide with the person what to do about each item.

4. **Edit the draft into a recipe.**
   - Give every step a `title` that a person understands.
   - Replace the absolute paths in `variables` with a `Root` variable and paths below it. For a Steam game, use a `requireSteamApp` step for the clean files instead of a clean copy.
   - Use `mode: "copy"` for files that the app or the person edits, such as settings and saves. Use `mode: "link"` for everything else.
   - Add `options` for parts that the person may want to leave out, with `when` on their steps and `requires` between options.
   - Add the `saves` section and `saveBackupFolder`.
   - Add `contents`, with the name, version and source of each add-on.
   - Set `packagedBy` when the person gave a name.
   - Put what the person must do by hand in `notes`.
   - Keep `writeRoots` and `registryRoots` as narrow as possible.

5. **Check the recipe with a dry run against the installed app.** It must report every step as already in place, apart from what you expect. Explain anything else to the person.

   ```
   AppRecipes <recipe folder>\recipe.json --payload <payload folder> --dry-run
   ```

6. **Pack the setup.** Above 4 GB, `pack` writes the program and a `.zip` with the same name side by side, because Windows does not start larger program files. Keep both files together.

   ```
   AppRecipes pack <recipe folder>\recipe.json --payload <payload folder> --out "<folder>\<Name> setup.exe"
   ```

7. **Test a real install only with the person's permission,** into a separate test folder, for example with `--set Root=<test folder>`. Compare the result with the installed app, then uninstall the test and check that nothing is left.

8. **Tell the person what you did,** what you were unsure about, and what they should check.
