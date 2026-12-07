# Project conventions (Banknote)

- Engine: Godot 4.7.2 .NET, C# only. `dotnet build` must pass before committing.
- 3D, first person, stylized low poly. Placeholder art is generated in code with `Scripts/Procedural/MeshBuilder.cs`
  (flat-shaded, vertex-coloured). Real models from Meshy.ai go under `Assets/` and replace placeholders without
  changing gameplay code (keep colliders/probes/interact areas).
- Branches: develop on `preview`. Only merge `preview` into `main` when the user explicitly approves; then continue on `preview`.
- Every new feature MUST:
  - register debug trainer entries with `DebugMenu.Register(this, "Category/Sub", p => ...)` and useful
    live values with `DebugMenu.Watch(...)`;
  - support keyboard/mouse AND gamepad: add bindings in `Scripts/Core/InputSetup.cs`, and use `Game.Glyph()` /
    `Game.Prompt()` for on-screen prompts (PS5 names are detected automatically);
  - block gameplay input while `DebugMenu.IsOpen`.
- Simulation must stay network-friendly: controllers take input through methods (e.g. `Ship.SetHelmInput`),
  weather is a single `WeatherState`, waves are deterministic from weather + time.
- Physics layers live in `Scripts/Core/Layers.cs` (World, Ship, Player, Interact). Ships never collide with players.
- Visual checks: `godot --path . -- --view=helm --weather=6 --capture=shot.png` (see `Scripts/Core/DevCommands.cs`).
