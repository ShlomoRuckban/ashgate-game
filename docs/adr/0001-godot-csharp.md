# 0001: Godot 4 with C#, combat rules in an engine-free library

Date: 2026-12-11. Status: accepted.

## Context

Claude writes all the code and SR reviews it. Unreal Engine 5.8 was the first pick because it ships strong combat tooling (GAS, motion warping, Niagara) and built-in replication. But much of an Unreal project lives in binary assets (levels, Blueprints, animation setup, materials) that can't be written by an agent or reviewed as a diff, compiles are slow, and packaging a dedicated server needs a source-built engine.

## Decision

- **Godot 4.8 (.NET)**, game code in **C# on .NET 10**. Scenes, resources and animations are text files, so everything is writable and reviewable in PRs, and the engine runs headless in seconds for automated tests. Dedicated server export works with the stock editor.
- **`Ashgate.Combat`**: combat rules (damage, chains, sequences, rune math, frame data) in a pure C# library with no Godot references, unit-tested with xUnit, shared by the client and the future servers.

## Consequences

- No GAS: we build a lean ability/effect system in C#. Our skills (input sequences, runes, Wrath) needed custom code anyway.
- Visual ceiling is lower than Unreal's. Acceptable: the target is late-2000s action-MMO feel with stylized CC0 assets.
- Godot's high-level multiplayer is less battle-tested for action combat; we keep logic engine-free and input as commands so replication can be done carefully in M8.
