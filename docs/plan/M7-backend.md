# M7: Backend (game-side task)

M7 lives in `ashgate-backend`: its plan is `ashgate-backend/docs/plan/M7-backend.md` (accounts, roles, characters, server-only progress writes, the OpenAPI contract). This file holds the one M7 task in this repo, M7.4, refined against the game repo and the backend contract `v1` on 2026-12-18. The backend plan's M7.4 entry is kept in step by the backend's own chats (asked on `ashgate-backend` #9).

## M7.4: Game-side backend client (#38)

Depends on: backend M7.5 (merged)  
Gate: none

A client for the backend's contract `v1` (`ashgate-backend/contract/openapi.json`): dev login and character reads for the game client, and progress writes for game-server code (M8). Backend M7.3b merged during this task and added a character's skill tree state (`/characters/{id}/skills`: read by either caller, written by game servers only, sharing the character's version with progress writes), so the client covers it too: it is a character read and a server-only progress write. Nothing in the game calls it yet: M8.2 (login and character select) and the M8 game servers wire it in.

### Decisions

- **Hand-written, not generated.** The client needs 10 operations. The .NET generators either don't fully read OpenAPI 3.1 (the contract uses `type: ["null", "string"]`) or add a tool plus runtime packages, and their output would need exemptions from nullable and warnings-as-errors. A conformance test against a copy of the contract catches drift instead.
- **Engine-free project** `src/Ashgate.BackendClient` (no Godot, no packages beyond .NET's own `HttpClient` and `System.Text.Json`), tests in `tests/Ashgate.BackendClient.Tests`. The Godot project doesn't reference it yet; M8.2 does.
- **Contract copy:** `contract/backend-openapi-v1.json` is a byte copy of the backend's `contract/openapi.json`, refreshed with `tools/sync-backend-contract.sh`. A backend contract change reaches this repo when someone refreshes the copy; the conformance test then names what no longer matches.
- **Two clients, one per caller kind:**
  - Player client (game client): dev login, logout, `GET /accounts/me`, `GET /characters`, `GET /characters/{id}`, `GET /characters/{id}/skills`. Sends the session as `Authorization: Bearer`, never a server key.
  - Game-server client (game-server code): `GET /characters/{id}` and `GET /characters/{id}/skills` (any character), and `PUT /characters/{id}/progress` and `PUT /characters/{id}/skills` with the `version` it read. Sends `X-Game-Server-Key`, never a session. The key is passed in by the caller (the M8 server reads it from its own configuration); it is never committed, logged, or put in an error message.
- **Not in M7.4:** creating and deleting characters (M8.2 adds them with character select), the Admin account endpoints (`GET /accounts`, `PUT /accounts/{id}/role`), Steam login (M8.9), and any game code that saves progress (only game servers write progress; they arrive in M8).
- **Outcomes, not exceptions:** every call returns either the result or one failure kind: unauthorized (401, or no session yet), forbidden (403), not found (404, also a disabled dev login), conflict (409, a stale character version), invalid (400, with the field errors), rejected (422, a well-formed write that breaks a stored rule: a level below 10 with an advanced class), unreachable (connection error or timeout), bad response (a body that doesn't fit the contract: malformed JSON, a missing required field, an unknown enum value) or unexpected status. Only the caller's own cancellation, or disposing the client during a call, throws.
- **No redirects, strict reading:** the client never follows a redirect (.NET would forward the server key to the new host); a 3xx is an unexpected status. Enum names, property names and date-time offsets are read exactly as the contract writes them.
- **Configuration:** the base URL (absolute `http` or `https`; may carry a path, but no user info, query or fragment) and the timeout (default 10 s) come from the caller. A missing or bad base URL fails at construction with a message naming it.

### Acceptance

1. Unit tests with a fake HTTP handler (no network): for every operation, the method, path, headers and exact JSON body sent; parsing of a contract-shaped response; and every failure kind above, including a missing required field, a null where the contract has no null, an unknown enum value, a timeout and a refused connection.
2. A conformance test reads `contract/backend-openapi-v1.json` and fails when: an operation the client calls is missing from the contract with that method; its security doesn't match the client that calls it (player client: `Session` only; game-server client: `GameServer` allowed); its success status isn't the one the client expects; it lists an error status the client has no failure kind for; or a request or response type's JSON property names, required fields, nullability or JSON types differ from the schema (enum values included). Proved red-first by changing the contract copy in the test (a removed property, a renamed path, a dropped security scheme, a new error status).
3. A live check against a local backend (local PostgreSQL, `dotnet run` with dev login on and a local server key): dev login, `/accounts/me`, list and read characters, a progress write that is stored, a stale-version write that returns conflict, a skill write with a branch, a level-down below 10 rejected until a skill write clears the branch, a player session refused on the progress and skill writes, and the server key refused on `/accounts/me`. It runs only when `ASHGATE_BACKEND_URL` is set and shows as skipped otherwise; the PR records one passing run.
4. The project has no Godot reference, nullable on and warnings as errors. `CLAUDE.md` says how to refresh the contract copy and run the live check.
