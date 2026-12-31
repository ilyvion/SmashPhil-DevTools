# DevTools (fork)

Fork of SmashPhil/DevTools (remote `phil`/`upstream`, branch `develop`); `origin` is ilyvion/SmashPhil-DevTools.

## Commit to a branch, never directly to `develop`

`develop` is `phil/develop`'s HEAD with the fork's `fork/*` branches merged onto it, and nothing else. It is rebuilt from them whenever upstream updates, so a commit made directly on it is lost.

Keep `develop` checked out here, since the mods build from this directory's working tree. Edit and test on it. Then, for a new feature as well as for an improvement or fix of an existing one:

1. Choose the branch the change belongs to. `.claude/skills/fork-branches/branches.txt` lists the branches with their themes, in the order they are merged onto `develop`. If the change belongs to none of them, it gets a new branch, added to that list.
2. Commit with the script, which puts the change on its branch and merges that branch onto `develop`:

   ```bash
   .claude/skills/fork-branches/fork_branches.py commit fork/<name> -m "<message>" -- <path>...
   ```

### Avoid tangling the branches

The branches exist so that each improvement can be offered to upstream on its own. Whenever possible, a branch starts from `phil/develop` and contains only its own commits, without merges of other `fork/*` branches.

- When a change seems to need code from another branch, first look for a way to write it, and its tests, without that code.
- Resolve conflicts between branches where they are merged onto `develop`, not by merging one branch into another.
- Start a branch from another one only when the change can't work without it. Ask the user before creating a branch that starts from several.

### Keep changes to upstream's code small

Upstream is unlikely to accept a pull request with huge changes. Change as little of the code that comes from upstream as the improvement needs: leave out refactoring, renaming, moving and reformatting that it can do without, and prefer adding code to rewriting what is there.

The `fork-branches` skill (`.claude/skills/fork-branches/SKILL.md`) describes how to choose or create a branch, how to rebuild `develop` when upstream updates, and how to retire a branch that upstream has merged.

## Update the reference docs with every change

Agents write the mods' tests by the reference in `/home/alex/Documents/Projects/RimWorld/rimworld-utils/devtools/`, not by this source. A change here to what it describes (attributes, assertions, helper types, command line, filters, test lifecycle, `Test.log` and reports, test plans, build) isn't finished until it matches:

1. Search all of `devtools/` for the names and behavior that changed, since the same fact is often in several files, and correct every place. The table in rimworld-utils' `tests.md` says which file covers what.
2. Once the change is committed, run `/home/alex/Documents/Projects/RimWorld/rimworld-utils/scripts/check_devtools_docs.py`. It lists what has been committed here since `devtools/` was last compared with this source. When `devtools/` matches all of it, run it with `--mark-checked`. If the change isn't committed in this session, tell the user that this step is left.

rimworld-utils is a repository of its own: tell the user which files changed there.

## Build and test launch setup

The build and launch tooling lives outside this repository, in `/home/alex/Documents/Projects/RimWorld/rimworld-utils`:

- `scripts/`: symlinked into each mod's root as `scripts`. `run_tests.sh` builds and installs a mod, starts RimWorld, waits for the test run and prints its result; `build.sh` only builds and installs.
- `running-tests.md`: `run_tests.sh`'s options and exit codes, and where the logs are.

DevTools is not installed as a mod of its own. Each mod with tests references `DevTools/DevTools.csproj` from its test project, which builds `DevTools.dll` into that mod's `<version>/Assemblies`. To try a change made here, run the tests of a mod that uses it. `build.sh` deletes every `DevTools.dll` in the RimWorld `Mods` folder before installing a mod, because the game loads every copy in active mods and a stale copy from another mod can handle the command line instead.

Results go to `<mod project>/.savedatafolder/<version>/Test.log`, next to `Player.log`.

## Testing the test adapter

After a change to `DevTools.TestAdapter/`, run `dotnet test DevTools.TestAdapter.Tests`. It takes a few seconds and doesn't need the game: the test executable takes the game's place (`StandInGame.cs`). The tests cover `TestSession` and discovery from the test assembly, not discovery with a manifest or by launching the game.

## Testing DevTools itself with RealisticOrbitalTrade

`/home/alex/Documents/Projects/RimWorld/RealisticOrbitalTrade` (RimWorld 1.6 and 1.7) is the best mod for checking DevTools changes. Run the scripts from its root:

- Its tests range from unit tests to in-game end-to-end tests, across several test assemblies, with test plans in `TestPlans/`.
- `scripts/run_tests.sh --filter 'class == BuyMoreTimeTests' [<version>]` is a quick filtered run, and `scripts/run_tests.sh --plan Smoke` runs a test plan. Use one foreground Bash call with `timeout: 600000`.

To tell whether a failure comes from a DevTools change, run the same tests on the previous DevTools commit.
