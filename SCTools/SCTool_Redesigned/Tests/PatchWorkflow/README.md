# Patch workflow regression checks

Offline end-to-end regression suite for user patch workflows without `SCToolsLib`:

- First install: Korean feature-composed release (`HasVariant == true`) and non-Korean source archive release (`HasVariant == false`, e.g. Russian/Chinese)
- Update: in-place upgrade from v1 to v2 (Korean and non-Korean), repair over disabled state, and rollback on corrupt/invalid package
- Uninstall and toggle: full uninstall (`data/` removal + `user.cfg` cleanup preserving unrelated user settings), partial/missing folder handling, and enable/disable toggle (`RevertLocalization`)
- Game folder discovery (`GameFolders`, `GameInfo`, `GameConstants`) and `settings.json` serialization compatibility

Run from `SCTool_Redesigned`:

```bash
dotnet run --project Tests/PatchWorkflow/PatchWorkflow.Tests.csproj
```
