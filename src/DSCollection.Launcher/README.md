# DSCollection launcher (Godot 4.7 .NET)

The launcher's main screen is a full inventory. The equipment slots are on the left and the character in 3D is in the middle. The item chooser and the attributes are on the right, and the three games are along the bottom. Pick a slot, pick an item, then pick a game. The **Multiplayer** tab sits next to it.

All the logic that does not need Godot is in `src/DSCollection.Launcher.Model`, which builds and tests with plain `dotnet`. This folder holds only the Godot scenes and UI code.

## Run it

You need:

1. **Godot 4.7.2, .NET edition** ("Godot Engine - .NET" from godotengine.org, `Godot_v4.7.2-stable_mono_win64.zip`). The standard edition can't run C#.
2. **The .NET 10 SDK** where Godot can find it. Godot builds the C# with `dotnet` from `PATH` and loads the runtime through `DOTNET_ROOT`. Michael's SDK is at `C:\Modding\EchoesOfLordran\workspace\tools\dotnet`, so start Godot like this:

```powershell
$env:DOTNET_ROOT = "C:\Modding\EchoesOfLordran\workspace\tools\dotnet"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
& "C:\path\to\Godot_v4.7.2-stable_mono_win64.exe" --path C:\Modding\DSCollection\src\DSCollection.Launcher
```

Click **Build** (the hammer icon), then **Run** (F5). The first build downloads the Godot C# SDK from NuGet.

You can also build without the editor to check that it compiles: `dotnet build src\DSCollection.Launcher`.

## What it reads

| What | Where (default) | Setting in `%LocalAppData%\DSCollection\launcher.json` |
|---|---|---|
| Saves | DS3 and DS2 under `%AppData%`. DSR under Documents, found through the Known Folder API, so the OneDrive-redirected Documents folder works | `Games.<Ds3/Ds2/Dsr>.SavePath`, `.Slot` |
| 3D models | `C:\Modding\BonfireCollection\data\ds3-build` (DS2 armor in DS3), then `...\data\ds3` (unpacked DS3), then the DS3 install's `Game` folder | `Ds3DataDirs` |
| Armor and weapon model ids | `C:\Modding\BonfireCollection\data\ds3-build\Data0.bdt`, then the game's | `Ds3Regulation` |
| How each game starts | `steam://rungameid/<app id>` | `Games.<game>.LaunchProgram`, `.LaunchArguments` |
| Skip-title boot DLL | `dscboot.dll` next to the launcher or in `%LocalAppData%\DSCollection` | `BootDll` |
| Mod files for the co-op password | `C:\Modding\BonfireCollection\data\ds3-build\package` | `ModRoot` |

The launcher only reads saves. When you click a game, it records the edited loadout in `%LocalAppData%\DSCollection\pending-loadout-<game>.json` and runs the pre-launch steps, and a failing step stops the launch. The save writer from the launcher-core work plugs in as one of those steps (`IPreLaunchStep`, registered in `UI/LauncherRoot.cs`). Until it does, a game starts with the character its own save already has, and the status line says so.

## The 3D character

The character is DS3's body in bind pose, built from your unpacked parts files:

- **Armor.** The four armor parts, chosen by `EquipParamProtector.equipModelId`. An empty slot uses its bare row (900000 to 903000).
- **Skin.** The skin and face come from `FC_M_0000`.
- **Hiding.** Each armor row's `MaskNN` fields hide the meshes whose material is tagged `#NN#`, as the game does.
- **Weapons.** The active weapon in each hand is hung on the `R_Weapon` and `L_Weapon` bones of `chr\c0000.chrbnd.dcx`.

Characters from DS2 and DSR are drawn through Bonfire Collection's DS2-to-DS3 rows (and Echoes of Lordran's DS1-to-DS2 map), or by matching the item name to a DS3 item. That mapping is for the preview only.

Not done yet:

- **Face.** Face, hair and beard come from facegen parts, so a bare head shows the skull without a face.
- **Pose.** The character stands in the bind pose, with no idle animation.
- **Materials.** Only the albedo texture is used. Normal maps and reflectance maps are not.
