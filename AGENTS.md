# Instructions for agents

This file is for an AI agent that works in this repository, most often to write a recipe for a new app. Read `README.md` for the engine and the recipe format, and `private/status.md`, when it exists, for the working rules and the current state. The rules there apply to you. The `private` folder is ignored by git and never published.

## Making a recipe

Follow [docs/agent-rules.md](docs/agent-rules.md) and [docs/making-a-setup.md](docs/making-a-setup.md), with the maintainer as the person. For an install, follow [docs/installing-a-setup.md](docs/installing-a-setup.md). App Recipes gives these documents to agents on other PCs, so keep them free of anything that only applies to this repository. In this repository, also follow these rules.

- Put the recipe in `recipes\<name>` and its payload in `payloads\<name>`.
- **Commit the recipe, not the payload.** `payloads\`, `private\` and logs are in `.gitignore`. Write a `Build-Payload.ps1` next to the recipe when the payload must be rebuilt from the installed files.
- **Do not create Claude memory files.** Write decisions and open points in `private/status.md`. Never put personal notes, messages or private links in a tracked file.
- Ask before opening a window on the screen.

## Changing the engine

- Build with `dotnet build -c Release` in `engine\`.
- Run `powershell -ExecutionPolicy Bypass -File tests\Test-Engine.ps1`. It only uses the command line and a temporary folder, and it cleans up after itself. Every check must pass.
- For a bug, add a check that fails first and commit it before the fix.
- Close every App Recipes window before building, because a running window locks the program file.
