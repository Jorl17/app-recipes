# Rules for an AI agent that uses App Recipes

These rules apply when you install an app with App Recipes and when you make a setup.

- **Ask the person before every step that changes the PC.** This includes a real install or uninstall, a download, a registry change, and copying or moving their files. Reading files, a dry run and `capture` are fine without asking. A dry run changes nothing, and `capture` only writes into a new recipe folder.
- **Never start the app.** The person starts it.
- **Never delete, move or write through a junction or symbolic link.** Use App Recipes for changes. When you must remove test files by hand, remove one file or one empty folder at a time, and remove a link as a link.
- **Never weaken a safety check to make a recipe work.** When App Recipes refuses a recipe, change the recipe. If you believe the check is wrong, explain it to the person first.
- **Keep private values out of the recipe.** Licence keys, serial numbers and passwords go in the `private` folder next to the recipe, which `pack` leaves out. Never print them.
