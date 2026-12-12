# Provenance

Every asset that ships in the game, and the status of player-facing text. See `docs/adr/0002-content-rule.md`.

Rules:
- Shipped art, models, animation and audio: human-made only (CC0 packs or human originals). Never AI-generated.
- Text written by Claude is a placeholder until a human writes or rewrites it.
- Add a row in the same PR that adds the asset or text.

## Assets

| Path | What | Source | Author | License | Added |
|---|---|---|---|---|---|
| `scenes/kit/*.tscn` | Throwaway placeholder greybox kit: capsule character (with a ground facing arrow, added in M2.2), greatsword (removed in M3.2c, replaced by the sword and shield below), training dummy, floor/wall tiles, ledge (M2.2), pillar, torch, lighting preset, sparring post (M3.5a). To be replaced with human-made art before shipping (ADR 0002) | Godot built-in primitive meshes, lights and environment (no imported meshes or textures) | Arranged by Claude from engine primitives | MIT (engine) | 2026-12-12 |
| `scenes/kit/Sword.tscn`, `scenes/kit/Shield.tscn` | Throwaway placeholder one-handed sword (box blade and guard, cylinder grip, sphere pommel) and round shield (flat cylinder face, torus rim, sphere boss) for the Warrior, replacing the greybox greatsword (M3.2c). Their swing poses are procedural code in `scripts/Characters/AttackSwing.cs`, no animation assets. To be replaced with human-made art before shipping (ADR 0002) | Godot built-in primitive meshes (`BoxMesh`, `CylinderMesh`, `SphereMesh`, `TorusMesh`) with the kit materials | Arranged by Claude from engine primitives | MIT (engine) | 2026-12-12 |
| `scenes/kit/materials/*.tres` | Throwaway placeholder flat-colour greybox materials. To be replaced with human-made art before shipping (ADR 0002) | Godot `StandardMaterial3D` | Colours set by Claude | MIT (engine) | 2026-12-12 |
| `scenes/TestRoom.tscn` | Throwaway placeholder greybox test room built from the kit; enlarged to 30 x 30 m in M3.12 (floor tiles drawn as MultiMeshes of the kit tile mesh and materials, walls as single boxes in the kit wall material). To be replaced with human-made art before shipping (ADR 0002) | Godot primitives (via the kit) | Arranged by Claude | MIT (engine) | 2026-12-12 |
| `scripts/Dev/DevConsole.cs`, `scripts/Dev/HitboxOverlay.cs` | Dev console panel, cheat corner tag and hitbox wireframes (debug builds only, compiled out of release exports) | Godot built-in controls with the engine default theme, `StyleBoxFlat` and `StandardMaterial3D` colours set in code | Colours set by Claude | MIT (engine) | 2026-12-12 |
| `scripts/UI/SystemMenu.cs` | Throwaway placeholder system menu panel (dimmed screen, dark panel, two buttons). To be replaced with human-made UI art before shipping (ADR 0002) | Godot built-in controls with the engine default theme, `StyleBoxFlat` colours set in code | Colours set by Claude | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m2.6-system-menu.png` | Engine render of the system menu for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `scripts/Feedback/HitSpark.cs`, `scripts/Feedback/DamageNumber.cs` | Throwaway placeholder hit spark (CPU particle burst of glowing quads and a shrinking flash sphere) and floating damage numbers (engine default font). To be replaced before shipping (ADR 0002) | Godot `CPUParticles3D`, `QuadMesh`, `SphereMesh`, `StandardMaterial3D` and `Label3D`, colours set in code | Colours and motion set by Claude | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m3.3b-*.png` | Engine renders of a hit on the training dummy (spark, damage number, shake on) for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.3a-*.png` | Engine renders of hit-stop on the training dummy and of knockback against a wall (head-on and at 45°) for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `scripts/UI/ComboHud.cs`, `scenes/kit/TrainingDummy.tscn` (`HpLabel`) | Throwaway placeholder combo HUD text (top right) and HP text over the training dummy. To be replaced with human-made UI art before shipping (ADR 0002) | Godot `Label` and `Label3D` with the engine default font, colours and outline set by Claude | Colours set by Claude | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m3.6-down-attack.png` | Engine render of the down attack landing on the downed training dummy (damage number, debug attack bar), for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.10-*.png` | Engine renders of the camera on the left shoulder, on the right shoulder, and on the right shoulder next to a wall, for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.11-hit-jolt.png` | Engine render of the airborne training dummy jolting from an L1 hit that didn't pop it, side view, for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.4a-*.png` | Engine renders of the launched training dummy at the top of its launch and lying downed, for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.4b-*.png` | Engine renders of the aerial juggle (second aerial hit), the air slam's drop and the slammed dummy lying downed, for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.7-*.png` | Engine renders of the M3.7 dummy HP and combo HUD for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `scripts/Characters/GuardPose.cs` | Throwaway placeholder guard pose: the shield socket raised in front of the chest while guarding (no animation assets). To be replaced before shipping (ADR 0002) | Transform set in code on the existing primitive shield | Pose set by Claude | MIT (engine) | 2026-12-12 |
| `scripts/Feedback/GuardSpark.cs` | Throwaway placeholder guard flash at the shield on a block (cold, small) and a perfect guard (bright, larger): a CPU particle burst of quads and a shrinking flash sphere. To be replaced before shipping (ADR 0002) | Godot `CPUParticles3D`, `QuadMesh`, `SphereMesh`, `StandardMaterial3D`, colours set in code | Colours and motion set by Claude | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m3.5b-*.png` | Engine renders of a block and a perfect guard against the sparring post for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.1b-hitbox-overlay.png` | Engine render of the hitbox overlay's enabled and disabled shape colours for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m2.4-dev-console.png` | Engine render of the dev console and hitbox overlay for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `scripts/Hits/PracticeHazard.cs`, `scripts/Hits/Hitbox.cs` (`ShowVolume`), `scripts/Characters/DodgeOverlay.cs` | Throwaway practice-strip and test hitbox boxes (translucent red, the strip brightening before it fires) and the dodge debug overlay (frame-data bar, cyan invulnerability tint, hit text). To be replaced before shipping (ADR 0002) | Godot `BoxMesh`, `StandardMaterial3D` and engine-default-theme `Label`s, colours set in code | Colours set by Claude | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m3.2c-*.png` | Engine renders of each basic chain step (L1-L3, R1-R2) from the `attack_chain` scenario for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `scripts/Characters/SparringPost.cs` | Throwaway red and orange attack warning markers on the floor (unlit glowing quads: red solid with a thin edge, orange striped with a thick edge) and the post's placeholder arm swing. To be replaced before shipping (ADR 0002) | Godot `PlaneMesh` with a `ShaderMaterial` written in code, colours set in code | Shader and colours by Claude | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m3.8-*.png` | Engine renders of the M3.8 holster scenarios for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.5a-*.png` | Engine renders of the M3.5a sparring post markers for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m2.3-*.png` | Engine renders of the M2.3 dodge scenarios for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m1.3-test-room.png` | Engine render of the test room for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m3.12-*.png` | Engine renders of the enlarged test room from the player start and at the top of a launch, for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `scenes/enemies/BasicEnemy.tscn`, `scripts/Enemies/Enemy.cs` | Throwaway placeholder basic test enemy (capsule body, sphere head, box arms, glowing box eyes), its spawn-in effect (a glowing floor ring, the model rising out of the floor), its death pose and fade, and the HP bar over it (a camera-facing quad drawn by a shader written in code). To be replaced before shipping (ADR 0002) | Godot `CapsuleMesh`, `SphereMesh`, `BoxMesh`, `TorusMesh`, `QuadMesh`, `StandardMaterial3D` and a `ShaderMaterial` written in code, colours set by Claude | Arranged by Claude from engine primitives | MIT (engine) | 2026-12-12 |
| `docs/screenshots/m4.1b-spawning.png`, `m4.1b-hp-bar.png`, `m4.1b-dead.png`, `m4.1b-fading.png`, `m4.1b-on-head.png` | Engine renders of the enemy base scenarios (spawning in, the HP bar after a hit, the killing hit, the dead body fading out, a launched enemy landing on another's head) for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m2.2-*.png` | Engine renders of the M2.2 movement and camera scenarios for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |
| `docs/screenshots/m4.1e-down-attack-head-end.png` | Engine render of a down attack hitting the downed training dummy from past its head end, for the PR (docs only, not shipped) | Rendered by the game | n/a | n/a | 2026-12-12 |

## Player-facing text

| Where | What | Written by | Status |
|---|---|---|---|
| `project.godot` | Game title "Ashgate" | Claude | Placeholder |
| `docs/design.md` | Names: Duskblade, Warden of Ash, Wrath | Claude | Placeholder |
| `scripts/Characters/DodgeOverlay.cs` | Dodge debug overlay text: frame-data line, phase names, hit counts, `HIT`, `DODGED`, `GOD MODE`, `BLOCKED`, `PERFECT GUARD`, `GUARD BROKEN`, the `Guard UP/down, guarded N (perfect N)` line (M3.5b); attack bar text (M3.2c): `Attack L1: startup ...` line, step names `L1`-`R2`, `Launcher`, `DownAttack` (M3.6), `A1`-`A2` and `Slam` (M3.4b), `STARTUP`, `ACTIVE`, `RECOVERY`, `CHAIN`, `CANCEL`, `Hits dealt` | Claude | Placeholder |
| `scripts/UI/ComboHud.cs`, `scripts/Characters/TrainingDummy.cs` | Combo HUD text `Combo N` / `Max combo N` and the dummy's `HP N / M` | Claude | Placeholder |
| `scenes/enemies/BasicEnemy.tscn`, `scripts/Dev/DevCheats.cs` | Enemy name and kind `basic` (node name `BasicEnemy`, the `spawn_enemy` kind) | Claude | Placeholder |
| `scripts/UI/SystemMenu.cs` | System menu text: "Menu", "Resume", "Quit" | Claude | Placeholder |
| `scripts/Dev/DevConsole.cs`, `scripts/Dev/DevCheats.cs`, `src/Ashgate.Combat/Commands/` | Dev console text: command names, usage, help and result messages, and the `CHEATS: ...` corner tag (debug builds only) | Claude | Placeholder |
| `scripts/Feedback/DamageNumber.cs` | Damage number style: the damage dealt as plain digits, no unit or prefix | Claude | Placeholder |
