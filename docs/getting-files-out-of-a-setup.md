# Getting the files out of a setup file

A setup that `AppRecipes pack` made contains everything for one install: the recipe and every file of the payload. You can get those files out without installing anything. You need this when an install goes wrong, when you want one file from the setup, or years later, when the program in the setup no longer runs.

A setup is three files with the same name, side by side:

- **`setup.exe`,** the program.
- **`setup.zip`,** the data archive: the files that the install places and never changes, such as game files and mods, with `manifest.txt` and `README.txt`.
- **`setup.user.zip`,** the user archive: the recipe and the files that the install copies, such as settings and saves, with `user-manifest.txt`.

Both archives are ordinary zip files. Keep the three files together, and rename all three when you rename one.

A setup made before version 0.3 is one file, `setup.exe`, with the program and one archive, or `setup.exe` and `setup.zip`, where `setup.zip` holds everything. `AppRecipes convert` writes such a setup as the three files of this version. For a one-file setup, open `setup.exe` itself with the zip tools below.

## Three ways to get the files out

### 1. With the setup itself

Open a command prompt in the folder with the setup file and run:

```
setup.exe --extract C:\Some\New\Folder
```

- The folder must not exist yet. We never write into an existing folder.
- We unpack the recipe, the payload, `manifest.txt`, `user-manifest.txt` and `README.txt`.
- We check every file against its SHA-256 in the manifest of its archive. When a file does not match, we stop and say that the setup file is damaged.
- Nothing is installed. No registry value, shortcut or install record changes.

### 2. With a zip tool, without running the setup

Open both `.zip` files with a zip tool, and extract them into the same folder. The tests check Windows `tar` with both archives on every run, also after an update in place.

- **Windows `tar`**, included in Windows 10 and later:

  ```
  mkdir C:\Some\New\Folder
  tar -xf setup.zip -C C:\Some\New\Folder
  tar -xf setup.user.zip -C C:\Some\New\Folder
  ```

  Run it in a command prompt (cmd.exe). In Git Bash, `tar` is a different program. Use `C:\Windows\System32\tar.exe` there.
- **7-Zip**: open each `.zip` file.
- **Python**: `python -c "import zipfile; [zipfile.ZipFile(f).extractall('out') for f in ('setup.zip', 'setup.user.zip')]"`

A zip tool does not check the SHA-256 values. To check a file yourself, compare `certutil -hashfile <file> SHA256` with its line in `manifest.txt` or `user-manifest.txt`.

### 3. By hand, when nothing else works

Each archive is a standard zip archive with a comment of 32 bytes. The last 32 bytes of each `.zip` file are that comment:

| Bytes | Contents |
|---|---|
| 1 to 8 | Where the zip archive starts in the file, as a 64-bit little-endian number. It is 0 in a `.zip` file. |
| 9 to 16 | The length of the archive without the comment, as a 64-bit little-endian number |
| 17 to 32 | The text `APPRECIPES-PACK2`, or `APPRECIPES-PACK1` in a setup made before version 0.3 |

Any program that reads zip archives can read the archive from there.

## What is inside

| Path in the archive | Contents |
|---|---|
| `README.txt` | In the data archive: a short version of this guide, so the setup explains itself without this repository. |
| `recipe/recipe.json` | In the user archive: the recipe in plain text (JSON). |
| `recipe/...` | The other files of the recipe folder, for example scripts that the recipe installs. The `private` folder of the recipe is never in a setup file. |
| `payload/...` | The files that the install places, in both archives. |
| `manifest.txt`, `user-manifest.txt` | One line per file of the data archive and of the user archive: its SHA-256, two spaces, and its path in the archive. In a setup of an update, the data archive also holds the earlier versions of changed files, which are no longer listed in the manifest and the central directory. |

## Installing by hand from the extracted files

The recipe lists the install as steps, in order. To install by hand, follow them in the same order:

- `variables` gives the folders, such as `"Root": "C:\\Games"`. A name in braces, such as `{Root}`, means the value of that variable. `{Payload}` is the `payload` folder that you extracted, and `{RecipeDir}` is the `recipe` folder.
- A `files` step copies every file from `from` to the same place under `to`.
- A `folder` step creates a folder, and a `junction` step creates a junction (`mklink /J path target`).
- A `moveFolder` step moves a folder, and a `readOnly` step makes the files in a folder read-only.
- A `registry` step sets a registry value. A value in `valueFromFile` comes from a private file that is not in the setup, such as a CD key.
- An `editText` step replaces text in a file, and an `editRegistry` step replaces text in a registry value. `find` is a regular expression, and `$1` in `replace` is its first group.
- A `download` step needs a file that is not in the setup. Its `url` or `page` is the address, and with the `sha256` you check that it is the right file.
- A step with `when` belongs to an option. Leave it out when you do not want that option.
- `notes` lists what to do by hand after the install, and `contents` says what the install contains.

The full list of step kinds is in the README of this repository, under "Recipe format".
