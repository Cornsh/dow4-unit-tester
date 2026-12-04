# Building

The plugin compiles against the game's own assemblies, which BepInEx generates on your machine. It can only be built on a PC with the game installed.

1. **Requirements**
   - Dawn of War IV (Steam, Windows).
   - The BepInEx 6 IL2CPP pack for Dawn of War IV (Nexus Mods, mod 2), extracted into the game folder (the folder that contains `DawnOfWar4.exe`).
   - .NET SDK 6.0 or newer (`dotnet --list-sdks`).
2. **Generate the interop assemblies.** Start the game once with BepInEx enabled (`enabled = true` in `doorstop_config.ini`, or the Steam launch option `--doorstop-enabled true`). After the first start, `BepInEx\interop\` exists in the game folder.
3. **Build**
   ```
   dotnet build DOW4UnitTester.csproj -c Release -p:GameDir="<folder with DawnOfWar4.exe>"
   ```
   Or set the environment variable `DOW4_GAME_DIR` to that folder first. The project references `BepInEx\core\*.dll` and `BepInEx\interop\*.dll` from the game folder; nothing is copied into the output.
4. **Install.** Copy `bin\Release\net6.0\DOW4UnitTester.dll` to `<game folder>\BepInEx\plugins\DOW4UnitTester\DOW4UnitTester.dll`.

The Nexus release is built from this source with the same command.
