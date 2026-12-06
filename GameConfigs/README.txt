PER-GAME CONFIG FILES
=====================
Put one .json file per game in this folder and ship the folder next to LGULauncher.exe.
Files whose names start with "_" (like _example.json) are ignored - copy it, rename it, and edit it.

A config is matched to a download by the "zip" name (or, if "zip" is left out, by the .json file's name).

Fields (all optional except you need "zip" or a matching file name):
  zip           Name of the zip in your library, e.g. "Example Game.zip"
  displayName   Name shown in My Games (defaults to the zip name)
  installer     Path of the installer INSIDE the zip. Leave out to auto-detect.
  installedExe  List of places the installed game exe may end up. The first one that exists
                is used automatically after the installer closes, so the user is never asked.
                Environment variables are expanded: %ProgramFiles%, %ProgramFiles(x86)%,
                %LocalAppData%, %UserProfile%, ...
  arguments     Command-line arguments to start the game with.
  iconPath      An .exe or .ico to take the game's icon from. Only needed when the game starts from a
                .bat/.cmd file and there is no .exe next to it (the launcher asks once and saves it here).
  shortcutName  Name of the Start Menu shortcut the installer creates for the game (without ".lnk").
                If the installer creates a shortcut with this name, the launcher uses it automatically.

YOU DON'T HAVE TO WRITE THESE BY HAND
After an installer finishes, the launcher looks for the Start Menu / desktop shortcuts it created,
asks which one starts the game (only if there is more than one), and then writes installedExe and
shortcutName into this folder's config file for that game - creating the file if it doesn't exist.
Install each game once on your own PC, then ship the GameConfigs folder with the launcher.

How a user's PC picks the program after an install (first match wins):
  1. a new shortcut whose name equals "shortcutName"
  2. an "installedExe" path that exists
  3. the only new shortcut the installer created
  4. a list of the new shortcuts to choose from
  5. a file picker
