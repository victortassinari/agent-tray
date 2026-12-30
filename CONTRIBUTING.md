# Contributing

You need Windows and the .NET 10 SDK.

```powershell
dotnet build
dotnet run --project tests/AgentTray.Tests
scripts\publish.ps1          # programs in dist\AgentTray
scripts\demo.ps1             # the window with invented data
```

To try a build without touching your own data, set `AGENT_TRAY_HOME` to an empty folder before starting it.

- To support another CLI, add an adapter in `src/AgentTray.Core/Clis.cs` and a real, cleaned output in `tests/AgentTray.Tests/fixtures`.
- What stays running must stay light: no UI framework in `src/AgentTray`.
- Screen texts need English and Portuguese.
- Never commit names, phone numbers, tokens or paths of real people.
