# LGU-Launcher
A launcher that can download and install all of my LGU releases from my NAS - made entirely by Claude

Claude's Readme is as follows

## Build
Install the .NET 8 SDK (or run Setup-BuildEnv.ps1 -Build), then:

    dotnet publish -c Release -r win-x64 --self-contained true ^
      -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

Output: bin\Release\net8.0-windows\win-x64\publish\
  LGULauncher.exe
  GameConfigs\        <- ship this folder with the exe

## How it works
1. Download a game's .zip from the library pane.
2. The launcher unpacks it to My Installers and asks whether to launch the installer.
3. When the installer closes, the launcher finds the Start Menu/desktop shortcuts it created,
   asks which one starts the game (if more than one), adds the game to My Games, and records
   the detected exe in GameConfigs\<game>.json.
4. You're asked whether to keep or delete the installer files.

User data lives in %LocalAppData%\LGU Launcher.
(The old "GameLibrary" folder from the previous version can be deleted.)
