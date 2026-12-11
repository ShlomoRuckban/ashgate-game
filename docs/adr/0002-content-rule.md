# 0002: Claude writes code; humans make what players see, hear or read

Date: 2026-12-11. Status: accepted.

## Context

A public Steam release is possible in the far future. Steam's AI disclosure (rewritten January 2026) covers AI-generated content that ships in the game or its marketing (art, audio, text players read), not AI-assisted code.

## Decision

- Claude writes the code.
- Shipped art, models, animations and audio are human-made: CC0 packs (Quaternius, KayKit, Kenney, Poly Haven, Mixamo) or human originals. No AI-generated shipped assets.
- All player-facing text written by Claude (names, descriptions, dialogue, lore, UI copy beyond plain labels) is a placeholder until a human writes or rewrites it.
- `PROVENANCE.md` tracks every asset's source, author and license and the status of player-facing text. The plan-reviewer agent checks it on every PR.

## Consequences

- Before a Steam release, a writing pass by SR and friends is required.
- Re-check Valve's current survey wording before submitting; the policy has changed before.
