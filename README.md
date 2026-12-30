# Hedgerow Command (working title)

A two-player WWII platoon game for Windows. Players share one computer for now; peer-to-peer play comes later.
Battles are fought on a 3D map where height affects sight, cover, movement and assaults.
Each side has two squads, a machine gun, a mortar, a sniper team and a lieutenant.
Units can enter, defend and storm two-storey houses.
Hold the flags at the end of each turn to score points; destroying units also scores.

- `rules/`: all game rules, no graphics. Numbers to balance are in `Tuning` and `Weapon` in `Model.cs`.
- `game/`: the Godot 4.7.2 (.NET) project. Open `game/project.godot` in Godot and press F5.
- `tests/`: run with `dotnet run --project tests`.
- `build/`: exported game (not in git). Keep the `.exe` and its `data_` folder together.

Export from the repository root:

    <godot console exe> --headless --path game --export-release Windows ../build/HedgerowCommand.exe
