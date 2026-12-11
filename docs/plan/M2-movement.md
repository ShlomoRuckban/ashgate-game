# M2: Movement

Goal: the character feels good to move before anything fights back. See design.md, sections Combat and Controls.

## M2.1: Input layer and rebindable keys

- Input actions for everything in the design's control table, using the default preset.
- An **input command** layer: raw input becomes timestamped commands (move vector, attack L/R, jump, dodge, guard, down attack, skill 1–9). Gameplay reads commands, never raw keys. This keeps co-op possible later.
- Input buffer (~0.3 s) and sequence matching live in `Ashgate.Combat` with unit tests (pure logic, no Godot).
- Rebinding UI can wait; bindings load from a config file.

Acceptance: unit tests for the buffer; a scenario feeding commands passes.

## M2.2: Third-person character controller and camera

- Camera behind the character, mouse-look, zoom on the wheel, collision so the camera doesn't clip into walls.
- Camera-relative WASD movement, smooth acceleration and turning, Ctrl shows the cursor.
- Jump with good air control. Landing state.

Acceptance: a scenario walks a square and jumps onto a ledge; screenshots in the PR.

## M2.3: Dodge with invulnerability frames

- Shift + direction dodges that way; Shift alone backsteps. Committed animation (placeholder motion), an invulnerability window, recovery frames.
- Frame data (startup, invulnerable frames, recovery, distance) lives in data, not code, and is unit-tested in `Ashgate.Combat`.
- A debug overlay shows the invulnerability window.

Acceptance: unit tests for the window timing; a scenario dodges through a test hitbox during the invulnerable frames and takes no damage, and the same dodge started late takes damage.

## M2.4: Dev cheat console

- A toggleable console (dev builds only): teleport, god mode, time scale, spawn dummy, show hitboxes.
- Commands go through one registry so milestone 8 can put role checks in front of them.

Acceptance: the console is compiled out of release exports; a scenario runs a command.
