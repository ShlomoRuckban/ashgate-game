# 0004: clients claim hits, an engine-free resolver decides them

Date: 2026-12-12. Status: accepted.

## Decision

- **Hitboxes only detect.** A Godot `Hitbox` (`scripts/Hits/`) finds the `Hurtbox`es inside it and turns each overlap into a **hit claim**: attacker, target, attack id, attack activation (one swing), the world tick of the overlap, and the target's state as the client saw it (invulnerable, god mode; later guard and downed). A claim decides nothing.
- **An engine-free resolver decides.** `HitResolver` (`src/Ashgate.Combat/Damage/`) decides each claim and returns **hit events**: attacker, target, attack id, damage dealt, outcome, tick. The damage comes from the attack's data the resolver holds (`AttackSpec`), not from the claim. The target's state comes from the resolver's own view of the world; the claim's copy is only compared with it, a mismatch is reported and logged, and the resolver's state wins.
- **The authority opens activations.** Its own simulation opens each swing with `BeginActivation(attacker, attack, activation)` and closes it with `EndActivation` once the hitbox is off. A claim never opens one: claims naming an activation that was never opened or is already closed, an attack other than the one the activation was opened with, or the attacker as its own target are dropped and reported. So a client can't invent swings, re-hit after a swing ended, or pick a stronger attack.
- **Rules:** invulnerable beats god mode beats hit; a target takes at most one hit per activation; an avoided hit doesn't use the target up, so the same activation can still hit it once it is vulnerable. Each kind of avoid (invulnerable, god mode) is reported at most once per target per activation.
- **Teams (added in M3.5a, working assumption until SR confirms):** targets and activations carry a team (Players or Enemies), and a claim whose target is on the activation's team is dropped and reported as `SameTeam` (counted, not logged): no friendly fire between players, and enemies never hit each other.
- **Posture (added in M3.4a):** the target's state includes its posture (upright, downed, getting up). Claims on a target that is down or getting up are dropped as `PassedOver` (counted, not logged) without using the target up, so attacks pass over it. The down attack (added in M3.6) is the other way round: it hits only a downed target, and its claims on a target upright or getting up (so also during the get-up invulnerability) are dropped as `PassedOver` the same way. The resolver decides this from its own view of the target's posture. An attack's spec carries its kind (basic, launcher or down attack), and the hit event carries it to the target, which reacts by it (flinch, pop, launch; a down attack hit neither relaunches a downed target nor extends its downed time).
- **Order:** claims are resolved together once per world tick (the physics tick; the server's tick in M8), ordered by world tick, then attacker id, then target id. The result never depends on which hitbox reported first.
- **Presentation reacts only to resolved hit events**, never to overlaps: counters, flinch, overlay text, and later hit-stop, knockback, sparks and damage numbers.
- **Where it runs:** in solo the resolver runs locally (the `HitPipeline` autoload). In M8 the dungeon server runs the same code; clients send claims and receive events.
- **Hit-stop (M3.3a):** when hit-stops overlap on a character, the longest remaining one applies (max), never the sum. Hit-stop and knockback are attack data (`AttackSpec.Reaction`); the resolver copies them into a landed hit's event (an avoided hit carries none), so the authority decides them like damage; the resolver keeps them inside fixed limits (`HitReaction.Clamped`) whatever the client registers. Hit-stop is counted on the world tick ("frozen through world tick X"). One activation freezes its attacker once: only its first landed hit carries `StopsAttacker`, while every target it lands on freezes for its own hit-stop. Knockback pushes the target away from the attacker's position after the hit-stop.
- **Knockback direction (M8):** in solo the target works out the direction from the attacker's position. In M8 the authority decides the knockback direction and puts it in the hit event.
- **Clocks:** a hitbox's lifetime counts its owner's ticks (it advances only when the owner steps it), so hit-stop freezes a swing's hitbox with its owner.

## Why

design.md: "the server decides hits, damage and loot", and `Ashgate.Combat` is shared by client and servers. If the client decided outcomes, M8 would need a rewrite of every attack. Keeping the decision in an engine-free resolver from the first real hit means the server only has to run the same code. Ordering by world tick and ids makes the result deterministic, which the server and replays need. Taking the max of overlapping hit-stops stops a multi-hit or multi-target swing from freezing a character for the sum of its hits.

## Consequences

- Every attack needs an `AttackSpec` (id and damage) that the resolver knows; a hitbox registers its own on `_Ready` for now. Before M8 the attack data moves to a format the server can load.
- Ids are Godot instance ids in solo; M8 replaces them with server entity ids. Nothing in the resolver depends on what an id means.
- A claim whose target is gone, or that fails the activation checks above, is dropped and logged (rate-limited to one line per second, with a count of the rest).
- An attack id stands for one set of data. Registering the same id with different data is an error in every build, and that hitbox refuses to hit.
- A target takes damage, flinches or reacts to a hit only through hit events, so presentation and gameplay can't drift from the resolver.
