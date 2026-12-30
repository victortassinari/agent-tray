# Contributing

You need the .NET 10 SDK, on any of the three systems.

```bash
dotnet build
dotnet run --project tests/AgentTray.Tests
dotnet run --project tests/AgentTray.Window.Tests   # AGENT_TRAY_SHOTS=<folder> keeps a picture of every screen
scripts/publish.ps1                                 # Windows: programs in dist/AgentTray
scripts/package.sh osx-arm64                        # macOS and Linux: linux-x64 and others
python3 tests/smoke/smoke.py <programs> <results>   # macOS and Linux: real terminals and a pretended restart
```

To try a build without touching your own data, set `AGENT_TRAY_HOME` to an empty folder before starting it.

- To support another CLI, add an adapter in `src/AgentTray.Core/Clis.cs` and a real, cleaned output in `tests/AgentTray.Tests/fixtures`.
- What stays running must stay light: no UI framework in `src/AgentTray`, and the window is a separate program.
- What the window does must also work in `atray`.
- Screen texts need English and Portuguese.
- Never commit names, phone numbers, tokens or paths of real people.
