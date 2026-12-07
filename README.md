# Banknote (working title)

A cozy-chaotic co-op fishing game set in the Bering Strait. Up to 4 friends crew a fishing boat: one steers
(or sets the autopilot), the others fish, someone has to cook in the galley, and when a Bering Sea storm rolls in
everyone is bailing water and running for the life rafts. Sell the catch in port, restock the freezer, upgrade the boat.

Stylized low-poly 3D, first person. Built with **Godot 4.7.2 (.NET / C#)**, targeting **Windows + Steam** first.

## Getting started

1. Install the **.NET 8 SDK** and **Godot 4.7.2 .NET** (the "mono" build).
2. Open `project.godot` in Godot, press **Build** (hammer, top right) once, then **Play** (F5).
3. A PS5 DualSense, Xbox or any SDL-compatible controller works out of the box, alongside keyboard and mouse.

## Controls

| Action | Keyboard / Mouse | PS5 | Xbox |
|---|---|---|---|
| Move / look | WASD / mouse | L-stick / R-stick | L-stick / R-stick |
| Jump / swim up | Space | Cross | A |
| Sprint | Shift | L3 | LS |
| Interact (take helm, climb ladder) | E | Square | X |
| Leave helm | Q (or E) | Circle | B |
| Throttle up / down (at helm) | W / S | R2 / L2 | RT / LT |
| Rudder (at helm) | A / D | L-stick | L-stick |
| Autopilot (heading hold) | T | Triangle | Y |
| All stop | X | R1 | RB |
| Ship camera / first person (at helm) | V | R3 | RS |
| Ship camera zoom (at helm) | Mouse wheel | D-pad up / down | D-pad up / down |
| Release mouse | Esc | | |
| **Debug trainer** | **F1** | **Create** | **View** |
| Watch overlay / noclip | F2 / F3 | | |

## Debug trainer

A GTA-style trainer menu that works fully on a controller: D-pad to navigate and adjust (hold to accelerate),
Cross/Enter to select or reset a value to its default, Circle/Backspace to go back. Every system adds its own
page: Game (time scale, pause, display, input info), Ocean, Weather (presets, manual sliders, time of day,
lightning), World, Ship (autopilot, mooring, chase camera, buoyancy probes, tuning), Player (noclip, teleports,
throw overboard), HUD and Audio.

## Command-line testing

Scenarios can be launched straight from the command line (handy for screenshots and repro steps):

```bash
godot --path . -- --weather=6 --time=13 --view=helm --throttle=0.8 --chase --capture=shot.png --capture-delay=20
```

`--view=helm3` starts at the helm in the third-person ship camera; `--view=helm1` starts in first person.
See `Scripts/Core/DevCommands.cs` for every option.

## Project layout

```
Scenes/            Main.tscn, Ship/Ship.tscn, Player/Player.tscn
Scripts/Core       Game autoload, input bindings, interactables, physics layers, dev commands
Scripts/DebugTools Trainer menu (autoload) and its item types
Scripts/Water      Gerstner ocean (CPU + GPU), reusable buoyancy
Scripts/Weather    Weather state/presets, sky/fog/lights/lightning, rain & snow
Scripts/Ships      Ship physics/handling, procedural placeholder crabber, helm, ladder
Scripts/Players    First-person controller, third-person helm camera, chase camera
Scripts/World      Placeholder port town, coastline and islands
Scripts/Audio      Procedural placeholder ambience and engine sound
Shaders/           ocean.gdshader
docs/ROADMAP.md    Milestones
```

## Branches

- `preview` is where new features land.
- `main` only receives merges from `preview` once a milestone has been play-tested and approved.
