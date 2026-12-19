# Getting the files out of a setup file

A setup file that `AppRecipes pack` made contains everything for one install: the recipe and every file of the payload. You can get those files out without installing anything. You need this when an install goes wrong, when you want one file from the setup, or years later, when the program in the setup no longer runs.

A setup comes in one of two forms:

- **One file, `setup.exe`,** when everything fits well below 4 GB. It is a Windows program and a zip archive at the same time. The program part is at the start of the file. The zip archive follows it, and its internal positions count from the start of the file, as in self-extracting archives. So zip tools open the setup file as an archive, and Windows starts it as a program.
- **Two files, `setup.exe` and `setup.zip`,** with the same name side by side. Windows does not start a program file larger than 4 GB, so a large setup keeps its archive in a separate, ordinary zip file. `setup.exe` is the plain program of about 265 KB, and it finds the archive by its name. Keep both files together, and rename both when you rename one.

In both forms the archive is the same, and everything below applies to it.

## Three ways to get the files out

### 1. With the setup itself

Open a command prompt in the folder with the setup file and run:

```
setup.exe --extract C:\Some\New\Folder
```

- The folder must not exist yet. We never write into an existing folder.
- We unpack the recipe, the payload, `manifest.txt` and `README.txt`.
- We check every file against its SHA-256 in `manifest.txt`. When a file does not match, we stop and say that the setup file is damaged.
- Nothing is installed. No registry value, shortcut or install record changes.

### 2. With a zip tool, without running the setup

Open the `.zip` file of a two-file setup, or the single `setup.exe`, with a zip tool. A two-file setup's `.zip` is an ordinary zip file. A single `setup.exe` opens in any zip tool that reads self-extracting archives. The tests check Windows `tar` with both forms on every run.

- **Windows `tar`**, included in Windows 10 and later:

  ```
  mkdir C:\Some\New\Folder
  tar -xf setup.zip -C C:\Some\New\Folder
  ```

  Run it in a command prompt (cmd.exe). In Git Bash, `tar` is a different program. Use `C:\Windows\System32\tar.exe` there.
  For a single `setup.exe`, use `setup.exe` in place of `setup.zip`.
- **7-Zip**: open the `.zip` file. For a single `setup.exe`, right-click it and choose 7-Zip > Open archive, or rename a copy to `.zip` first.
- **Python**: `python -c "import zipfile; zipfile.ZipFile('setup.zip').extractall('out')"`

A zip tool does not check the SHA-256 values. To check a file yourself, compare `certutil -hashfile <file> SHA256` with its line in `manifest.txt`.

### 3. By hand, when nothing else works

The archive is a standard zip archive with a comment of 32 bytes. The last 32 bytes of the `.zip` file, or of a single `setup.exe`, are that comment:

| Bytes | Contents |
|---|---|
| 1 to 8 | Where the zip archive starts in the file, as a 64-bit little-endian number. It is 0 in a `.zip` file. |
| 9 to 16 | The length of the archive without the comment, as a 64-bit little-endian number |
| 17 to 32 | The text `APPRECIPES-PACK1` |

Any program that reads zip archives can read the archive from there.

## What is inside

| Path in the archive | Contents |
|---|---|
| `README.txt` | A short version of this guide, so the setup explains itself without this repository. |
| `recipe/recipe.json` | The recipe in plain text (JSON). |
| `recipe/...` | The other files of the recipe folder, for example scripts that the recipe installs. The recipe's `private` folder is never in a setup file. |
| `payload/...` | The files that the install places. |
| `manifest.txt` | One line per file: its SHA-256, two spaces, and its path in the archive. |

## Installing by hand from the extracted files

The recipe lists the install as steps, in order. To install by hand, follow them in the same order:

- `variables` gives the folders, such as `"Root": "C:\\Games"`. A name in braces, such as `{Root}`, means the value of that variable. `{Payload}` is the `payload` folder that you extracted, and `{RecipeDir}` is the `recipe` folder.
- A `files` step copies every file from `from` to the same place under `to`.
- A `folder` step creates a folder, and a `junction` step creates a junction (`mklink /J path target`).
- A `moveFolder` step moves a folder, and a `readOnly` step makes the files in a folder read-only.
- A `registry` step sets a registry value. A value in `valueFromFile` comes from a private file that is not in the setup, such as a CD key.
- A `download` step needs a file that is not in the setup. Its `url` or `page` says where to get it, and its `sha256` identifies the right file.
- A step with `when` belongs to an option. Leave it out when you do not want that option.
- `notes` lists what to do by hand after the install, and `contents` says what the install contains.

The full list of step kinds is in the README of this repository, under "Recipe format".
