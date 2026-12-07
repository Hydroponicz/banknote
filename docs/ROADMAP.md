# Roadmap

Each milestone is developed on `preview`, play-tested, then merged to `main`.
Every feature ships with debug trainer support and full controller support.

## M1 — Foundation  ✅ (this milestone)
- Godot 4.7.2 C# project, Jolt physics, input map for keyboard/mouse + any gamepad (PS5 glyphs detected)
- Gerstner-wave ocean: identical CPU/GPU evaluation, phase integration (no jumps when the sea changes),
  low-poly flat shading, crest foam, sub-surface glow, hull water masking
- Weather: 8 presets from Calm to "Bering Bomb", dynamic drifting forecast, swell independent of wind,
  day/night cycle, fog, rain/snow (stops at roofs), lightning + delayed thunder
- Reusable probe buoyancy; ~24 m crabber with propeller immersion, rudder flow, keel drag, windage, mooring
- First-person crew: walk on a moving/rolling deck, swim when overboard, stern ladder, helm with
  telegraph throttle, spring-centred wheel, heading-hold autopilot
- Trainer debug menu + watch overlay + chase camera + command-line scenario capture
- Placeholder Port Kittiwake (pier, fish market, provisions, shipyard), coast and islands
- Procedural ambience (wind, rain, sea, thunder) and engine sound

## M2 — Multiplayer core (recommended next: retrofitting netcode later is painful)
- Host-authoritative model: host simulates ships & weather; clients send helm/interaction input
- Sync only weather state + ocean time; waves are deterministic so every client computes them locally
- Transport: ENet for LAN/dev testing, Steam Networking Sockets for release (Steam lobbies/invites)
- Player replication, interaction ownership (who holds the helm/stove), late join
- Proximity voice chat (friend slop essential) — evaluate Steam voice vs. a Godot voice addon

## M3 — Below deck
- Lower deck through the hatch: galley, walk-in freezer, break room, bunks
- Hunger & fatigue; sleeping in a bunk fast-forwards the trip back to port
- Break-room microwave + TV dinners as the "nobody wants to cook" fallback

## M4 — Cooking
- Ingredients stored in the freezer, prep/cook stations (stove, oven, cutting board), timers, burning,
  plating & serving; meals give buffs (warmth, stamina, luck); better ingredients = better buffs
- Physical items you carry with your hands (shared hold/drop/throw system with fishing)

## M5 — Fishing
- Rod fishing minigame from the rail; crab pots launched/hauled with the crane; longlines
- Bering species: pollock, Pacific cod, halibut, salmon, king crab, snow crab, rare catches
- Fish hold capacity, spoilage if the hold isn't iced, catch weight & quality

## M6 — Economy & progression
- Fish market (fluctuating prices), provisions store, shipyard upgrades & new boats, gear tiers
- Save/load (Steam Cloud later), trip summary screen

## M7 — Disasters (the chaos)
- Waves washing over the deck, deck water, compartment flooding, bilge pumps + buckets for bailing
- Hull damage, superstructure icing that must be chipped off (top-heavy boats capsize!)
- Sinking, abandon-ship, inflatable life rafts (reuse Buoyancy), EPIRB rescue
- Cold-water survival timer when overboard (Bering water is ~0–5°C)

## M8 — World
- Sea ice floes in winter, whales/birds/seals, other boats, more ports, fishing grounds & seasons

## M9 — AI crew for solo play
- Deckhand, cook and captain AI using the same interaction/helm APIs as players

## M10 — Steam release polish
- Settings & key rebinding, Steam Input glyphs, achievements, rich presence, store build/export presets
