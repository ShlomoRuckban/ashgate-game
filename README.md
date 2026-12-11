# Ashgate (working title)

Original dark-fantasy action MMO for a group of friends. Private, non-commercial.

- Design: [`docs/design.md`](docs/design.md)
- Plan and how work is split into chats: [`docs/plan/README.md`](docs/plan/README.md)
- Progress: [`docs/progress.md`](docs/progress.md)
- Decisions: [`docs/adr/`](docs/adr/)
- Asset and text provenance: [`PROVENANCE.md`](PROVENANCE.md)
- Backend: the separate `ashgate-backend` repo

## Run it

Requires Godot 4.8 .NET and the .NET 10 SDK.

```bash
dotnet build Ashgate.sln
dotnet test Ashgate.sln
<path-to-godot>/Godot_v4.8-stable_mono_win64_console.exe --path .
```
