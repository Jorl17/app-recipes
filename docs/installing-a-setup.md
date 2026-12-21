# Installing an app with App Recipes

This guide is for an AI agent that helps a person install an app from an App Recipes setup file or recipe. An example is a game with its mods. The person can also install it alone: a double-click on the setup file opens a window that goes through the same steps.

A setup file is a program named like `<Name> setup.exe`, with two archives of the same name next to it, `<Name> setup.zip` and `<Name> setup.user.zip`. The three files must stay together. A setup made before version 0.3 is one file, or the program with one `.zip` file. A recipe is a folder with a `recipe.json` file, and its files are in a payload folder.

In the commands below, `<setup>` stands for the full path of the setup file. For a recipe, use the App Recipes program with the path of `recipe.json` and `--payload <payload folder>` instead. `<setup> --help` lists every command. Follow the rules in [agent-rules.md](agent-rules.md).

## What to ask first

Ask these questions before you do anything else, and wait for the answers. Ask a few at a time.

1. Which setup file or recipe is it?
2. Where should the app go? The recipe has a default location, and the install changes only the folders that the recipe lists.
3. When the recipe has options, which ones does the person want? Explain each option first, and the rule of each group in `optionGroups`, for example "at least one of the builds".
4. Did the person download any files by hand that the recipe asks for?

## Steps

1. **Read the recipe** and explain to the person what it installs, its options, its notes and the files that the person must download by hand. A setup file is a standard zip archive, so you can read `recipe/recipe.json` from it without unpacking the rest, for example with `System.IO.Compression.ZipFile` in PowerShell.

2. **Run a dry run.** It unpacks and checks the files of a setup file in a temporary folder, compares the recipe with this PC, and prints what the install would change. It changes nothing.

   ```
   <setup> --dry-run --set Root=<install folder> [--option <id>]... [--no-options] [--file <name>=<path>]...
   ```

   Without `--option` or `--no-options`, the setup uses the options that the recipe ticks by default. The setup refuses options that break a group, and says which ones to change.

3. **Explain the plan,** above all the warnings, the files that the install would replace, and the downloads. When the app is already installed, offer to back up its settings and saves first with `<setup> backup-saves`, and tell the person where the backup is.

4. **Install only after the person says yes,** with the same command without `--dry-run` and with `--yes`. Show the person the last lines of the output and the path of the log.

5. **Tell the person what to do by hand,** from the notes of the recipe, and how to undo the install: the Start menu entry or the maintenance tool in the install folder, or `<setup> uninstall`. Uninstall also needs the person's permission, and `uninstall --dry-run` shows what it would undo.
