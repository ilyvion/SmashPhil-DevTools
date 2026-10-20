# DevTools (fork)

Fork of SmashPhil/DevTools (remote `phil`/`upstream`, branch `develop`); `origin` is ilyvion/SmashPhil-DevTools.

## Build and test launch setup

The build and launch tooling lives outside this repository, in `/home/alex/Documents/Projects/RimWorld/rimworld-utils`:

- `build.sh` and `gabs-launch.sh`: symlinked into each mod project's `.vscode/`. `gabs-launch.sh` runs `build.sh`, then launches RimWorld (Flatpak Steam) under GABS.
- `devtools.md`: reference for using DevTools from a mod (attributes, CLI args, `Test.log` format, gotchas, GABS test workflow). Keep it in sync when changing DevTools' CLI, attributes or output.
- `gabs.md`: GABS workflow rules, including how to wait for and read a test run's result.

GABS game definitions are in `~/.gabs/config.json`. Each mod's game id is its project name, with launch inputs `runTests` (`--test --exit`), `testFilter` (`--where <expr>`), `testPlan` (`--test-plan <name> --exit`) and `rimworldVersion`.

DevTools is not installed as a mod of its own. Each mod with tests references `DevTools/DevTools.csproj` from its test project, which builds `DevTools.dll` into that mod's `<version>/Assemblies`. To try a change made here, build and launch a mod that uses it. `build.sh` deletes every `DevTools.dll` in the RimWorld `Mods` folder before installing a mod, because the game loads every copy in active mods and a stale copy from another mod can handle the command line instead.

Results go to `<mod project>/.savedatafolder/<version>/Test.log`, next to `Player.log`.

## Testing DevTools itself with RealisticOrbitalTrade

`/home/alex/Documents/Projects/RimWorld/RealisticOrbitalTrade` (GABS game id `RealisticOrbitalTrade`, RimWorld 1.6 and 1.7 through the `rimworldVersion` launch input) is the best mod for checking DevTools changes:

- Its tests range from unit tests to in-game end-to-end tests, across several test assemblies, with test plans in `TestPlans/`.
- `testFilter: "class == BuyMoreTimeTests"` is a quick filtered run.
- Its `Test.log` is in that mod's folder, so a wait started from this repository needs the log's absolute path.

To tell whether a failure comes from a DevTools change, run the same tests on the previous DevTools commit.
