# M2: Movement

Goal: the character feels good to move before anything fights back. See design.md, sections Combat and Controls.

## M2.1: Input layer and rebindable keys

Depends on: M1.2  
Gate: none

- Input actions for everything in the design's control table, using the default preset.
- An **input command** layer: raw input becomes timestamped commands (move vector, attack L/R, jump, dodge, guard, down attack, skill 1–9). Gameplay reads commands, never raw keys. This keeps co-op possible later.
- Input buffer (~0.3 s) and sequence matching live in `Ashgate.Combat` with unit tests (pure logic, no Godot).
- Rebinding UI can wait; bindings load from a config file.

Acceptance: unit tests for the buffer; a scenario feeding commands passes.

## M2.2: Third-person character controller and camera

Depends on: M1.3, M2.1  
Gate: SR playtest (movement feel)

- Camera behind the character, mouse-look, zoom on the wheel, collision so the camera doesn't clip into walls.
- Camera-relative WASD movement, smooth acceleration and turning, Ctrl shows the cursor.
- Jump with good air control. Landing state.

Acceptance: a scenario walks a square and jumps onto a ledge; screenshots in the PR.

## M2.3: Dodge with invulnerability frames

Depends on: M2.2  
Gate: SR playtest (dodge feel)

- Shift + direction dodges that way; Shift alone backsteps. Committed animation (placeholder motion), an invulnerability window, recovery frames.
- Frame data (startup, invulnerable frames, recovery, distance) lives in data, not code, and is unit-tested in `Ashgate.Combat`.
- A debug overlay shows the invulnerability window.

Acceptance: unit tests for the window timing; a scenario dodges through a test hitbox during the invulnerable frames and takes no damage, and the same dodge started late takes damage.

## M2.4: Dev cheat console

Depends on: M1.3, M2.1  
Gate: none

- A toggleable console (dev builds only): teleport, god mode, time scale, spawn dummy, show hitboxes.
- Commands go through one registry so milestone 8 can put role checks in front of them.

Acceptance: the console is compiled out of release exports; a scenario runs a command.

## M2.5: Playable Windows build

Depends on: M1.2  
Gate: none

Goal: SR and friends can play a milestone without opening the Godot editor.

- A Windows Desktop export preset (`export_presets.cfg`, text), release configuration, with the dev cheat console compiled out (once M2.4 has landed; until then there is nothing to strip).
- A CI job on `ubuntu-latest` (never a Windows runner: money rule) that downloads and caches the Godot 4.8 .NET export templates, exports the Windows build, and uploads it as a zip artifact. It runs on release PRs (`dev` → `main`) and when asked by hand (`workflow_dispatch`), not on every task PR, to save Actions minutes.
- When a `v0.*` tag is pushed, the same zip is attached to a GitHub Release.
- `CLAUDE.md` says how to export locally and where CI puts the zip.

Acceptance:
- A manual run of the workflow produces a zip that starts on Windows and shows the current game (checked by SR once, or by a chat running the exported `.exe` with `--headless --quit-after` locally).
- Export templates come from the official Godot download and are cached between runs.

## M2.6: Esc menu and mouse release

Depends on: M2.2  
Gate: none

From SR's M2.2 playtest (Windows build): the game captured the mouse and there was no way out. Esc did nothing and even the Windows key didn't release it, so the game had to be killed. Holding Ctrl shows the cursor, but nobody finds that.

- Esc opens a minimal system menu (design.md control table: "Esc | System menu"): it releases the mouse, pauses player input and camera, and offers Resume and Quit. Esc again (or Resume) closes it and re-captures the mouse.
- Find out why the Windows key / Alt+Tab didn't free the mouse and fix it: losing window focus must release the capture, and the game must not grab it back until the player clicks into the window or closes the menu.
- Works alongside the dev console (which also uses Esc to close) and Ctrl-to-show-cursor.
- Menu text is placeholder (PROVENANCE.md).

Acceptance: a scenario opens and closes the menu and checks mouse mode, input gating and Resume; a manual check on the Windows build that Esc, Alt+Tab and the Windows key all give the mouse back.
