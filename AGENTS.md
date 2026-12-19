# Instructions for agents

This file is for an AI agent that works in this repository, most often to write a recipe for a new app or game. Read `README.md` for the engine and the recipe format, and `private/status.md`, when it exists, for the working rules and the current state. The rules there apply to you. The `private` folder is ignored by git and never published.

## Rules you must never break

- **Ask the person before every step that changes the system.** This includes a real install or uninstall, a download, a registry change, and opening a window on the screen. A dry run, `capture` and reading files are fine without asking.
- **Never start a game or the app that a recipe installs.** The person starts it.
- **Never delete, move or write through a junction or symbolic link.** Use the engine for changes. When you must remove test files by hand, remove one file or one empty folder at a time, and remove a link as a link.
- **Never weaken a safety check to make a recipe work.** When a check refuses a recipe, change the recipe. If you believe the check is wrong, explain it to the person first.
- **Keep private values out of the repository.** CD keys, serial numbers and passwords go in the recipe's `private` folder, which git ignores and `pack` leaves out. Never print them.
- **Do not create Claude memory files.** Write decisions and open points in `private/status.md`. Never put personal notes, messages or private links in a tracked file.

## Writing a recipe

1. **Back up the saves and settings first.** Use `backup-saves` with an existing recipe, or copy them by hand and check the copy. Saves always include the game's settings and the mod settings.

2. **Capture a draft.** You need a clean folder, for example a fresh copy of the game, and the modded install. List the registry keys that the game or its mods use.

   ```
   AppRecipes capture --clean <clean folder> --modded <modded folder> --out recipes\<name>-draft --name "<Name>" --registry <key>...
   ```

   This writes `recipe.json`, `payload\mods` and `capture-report.txt` into a new folder. Values that look secret go to `private\`. Files in `payload\mods` are hard links to the files of the modded install when both are on the same drive. A game that changes one of those files in place also changes the payload, so copy any file that the game edits.

3. **Read `capture-report.txt`.** It lists files of the clean folder that the mod removed, symbolic links that we did not capture, and registry values of types that the registry step does not support. The draft does not remove files. Decide with the person what to do about each item.

4. **Edit the draft into a recipe.**
   - Give every step a `title` that a person understands.
   - Replace the absolute paths in `variables` with a `Root` variable and paths below it. For a Steam game, use a `requireSteamApp` step for the clean files instead of a clean folder.
   - Use `mode: "copy"` for files that the game or the player edits, such as settings and saves. Use `mode: "link"` for everything else.
   - Add `options` for parts that the person may want to leave out, with `when` on their steps and `requires` between options.
   - Add the `saves` section and `saveBackupFolder`.
   - Put what the person must do by hand in `notes`, for example a setting in the NVIDIA app.
   - Keep `writeRoots` and `registryRoots` as narrow as possible.

5. **Check the recipe with a dry run against the existing install.** It must report every step as already in place, apart from what you expect.

   ```
   AppRecipes recipes\<name>\recipe.json --payload payloads\<name> --dry-run
   ```

6. **Test a real install only with the person's permission,** into a separate test location, for example with `--set Root=C:\Games\_recipe-test`. Compare the result with the existing install, then uninstall the test and check that nothing is left. When the uninstall undid every change, it also deletes the install record of the test.

7. **Commit the recipe, not the payload.** `payloads\`, `private\` and logs are in `.gitignore`. Write a `Build-Payload.ps1` next to the recipe when the payload must be rebuilt from the installed files.

## Changing the engine

- Build with `dotnet build -c Release` in `engine\`.
- Run `powershell -ExecutionPolicy Bypass -File tests\Test-Engine.ps1`. It only uses the command line and a temporary folder, and it cleans up after itself. Every check must pass.
- For a bug, add a check that fails first and commit it before the fix.
- Close every AppRecipes window before building, because a running window locks the program file.
