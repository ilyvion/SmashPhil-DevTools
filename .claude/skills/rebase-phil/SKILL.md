---
name: rebase-phil
description: |
  Use when the user asks to rebase this DevTools fork onto Phil's upstream (`phil/develop`), sync with upstream, or pull in Phil's changes.
  - Rebases `develop`, drops fork commits that upstream has made obsolete, resolves conflicts, verifies the result on RimWorld 1.6 and 1.7, and brings the documentation up to date.
  - Any additional instructions provided are also taken into account.
argument-hint: "[ADDITIONAL-INSTRUCTIONS...]"
---

# Rebase onto phil/develop

Additional instructions: $ARGUMENTS

Goal: `develop` is `phil/develop` plus only the fork commits that are still needed, it works on RimWorld 1.6 and 1.7, and the documentation describes the result.

`RW` below is `/home/alex/Documents/Projects/RimWorld`.

## 1. Prepare

1. `git status -s` must be clean. If it isn't, ask the user what to do with the changes.
2. `git fetch phil` and `git fetch origin`. If `origin/develop` has commits that `develop` lacks, ask before continuing.
3. Record the old base and create a backup branch:
   ```bash
   git merge-base develop phil/develop
   git branch backup/develop-pre-rebase develop
   ```
   If the backup branch already exists, ask before replacing it.
4. List both sides: `git log --oneline <old-base>..phil/develop` and `git log --oneline <old-base>..develop`. If upstream has nothing new, say so, delete the backup branch you created and stop.

## 2. Decide which fork commits are still needed

Read the whole upstream diff (`git diff <old-base> phil/develop`), then go through **every** fork commit and decide keep, drop or reduce:

- **Same patch upstream:** Phil merges some fork fixes verbatim. `git rebase` skips those by itself and prints `skipped previously applied commit`.
- **Same problem, different solution:** git can't detect this, and it may not conflict. Compare what the commit fixes with what upstream's code does now. Drop the commit if upstream covers it fully; reduce it to the remaining part if upstream covers some of it.
- **Still needed:** name the upstream code that still has the problem or lacks the feature. A clean rebase is not evidence that a commit is needed.

Prefer upstream's version when both solve the problem equally well. If dropping a commit would lose behavior, ask the user.

## 3. Rebase

`git rebase phil/develop` flattens merge commits. Check any in the fork's range (`git log --merges <old-base>..develop`) with `git show --remerge-diff <merge>` first, since changes made in the merge itself are lost.

Interactive rebase is unavailable. Drop a commit with `git rebase --onto <commit>^ <commit> develop`, or with `git rebase --skip` when it stops on a conflict.

Resolve conflicts so that both upstream's intent and the fork commit's intent survive. Then compare the old and new series and account for every difference:

```bash
git range-diff <old-base>..backup/develop-pre-rebase phil/develop..develop
```

## 4. Build for both versions

Upstream targets 1.7 only, so its new code can break the fork's 1.6 build (net48, 1.6 game API) without any conflict. Build into the scratchpad, because the default `OutDir` is outside this repository:

```bash
for v in 1.6 1.7; do
  dotnet build DevTools/DevTools.csproj -p:RimWorldVersion=$v -p:OutDir=<scratchpad>/out$v/
done
```

Put a 1.6 fix in a fork commit of its own, or in the existing build commit it belongs to. `v1_6` and `v1_7` are the preprocessor symbols, and `DevTools.csproj` lists the files left out on 1.6.

Then build `DevTools.TestAdapter` and `Test_DevTools`, which are 1.7 only. `Test_DevTools` also builds `DevTools.Analyzer`, and takes `DevTools.dll` from its own `OutDir`, so give it the 1.7 output folder from above:

```bash
dotnet build DevTools.TestAdapter/DevTools.TestAdapter.csproj -p:OutDir=<scratchpad>/outadapter/
dotnet build Test_DevTools/Test_DevTools.csproj -p:OutDir=<scratchpad>/out1.7/
```

Duplicate assembly attribute errors (CS0579) mean a project compiles generated files from another `obj` subfolder. Each `.csproj` needs `obj\**` in `DefaultItemExcludes`, including any project upstream adds.

## 5. Test in the game

Read `RW/rimworld-utils/gabs.md` first, and follow its rules for waiting and for log files. Check with `games_status` that no game is running.

RealisticOrbitalTrade depends on the `ilyvion.Laboratory` mod, whose installed copy must contain an up-to-date build for both versions. Build and install it for every version it supports before the first run:

```bash
cd RW/ilyvion.Laboratory && OBJ_DIR=obj/agent ./.vscode/build_all.sh
```

It must exit with code 0. `Could not resolve type ... in assembly '0ilyvion.Laboratory` in a test log means the installed copy lacks that version.

Run the full RealisticOrbitalTrade suite once per version, one after the other: `games_start` with `gameId` `RealisticOrbitalTrade` and `launchInputs` `{"runTests": true, "rimworldVersion": "1.7"}`, then the same with `"1.6"`. If the rebase touched test plan code (`DevTools/Testing/Plan/`), also run a plan through the `testPlan` input; a plan has its own end marker.

Wait in the background with the log's absolute path:

```bash
D=/home/alex/Documents/Projects/RimWorld/RealisticOrbitalTrade/.savedatafolder/<version>
until [ ! -e "$D/launch-pending" ] && grep -q "Test runner finished. Result:" "$D/Test.log" 2>/dev/null; do sleep 2; done
```

Read the result line and the passed and failed counts. For a failure, run the same tests on `backup/develop-pre-rebase` to tell whether the rebase caused it, then check out `develop` again.

## 6. Update the documentation

Check these against the rebased code, not only against the upstream diff:

- `CLAUDE.md` in this repository
- `RW/rimworld-utils/devtools.md`
- `RW/rimworld-utils/tests.md`
- `RW/rimworld-utils/gabs.md`

`rimworld-utils` is a separate repository and may have uncommitted changes by the user; keep them.

For each upstream change and each dropped or altered fork commit, search `devtools.md` for every place that describes the behavior. The same fact often appears in several sections: test lifecycle, output format, exit codes, missing end line, gotchas, helper types and source map. Look specifically for:

- new, changed or removed attributes, CLI arguments, config fields and public helpers
- changes to what is written to `Test.log`; compare the documented format with a log from step 5
- changes to what fails, skips or aborts a run
- new files in `Test_DevTools/`, and the list of unmerged upstream branches (`git branch -r --no-merged phil/develop`)
- commit hashes of fork commits, which a rebase rewrites. Check each cited hash with `git merge-base --is-ancestor <hash> develop` and replace orphaned ones with the rebased commit's hash. Only move a "verified at" hash to a newer state if you verified the document against that state.

Describe current behavior only, without history. Fix older mistakes you come across too, and list them separately in the report.

## 7. Report

Don't push, and don't commit the documentation, unless the user asks. `origin/develop` needs `git push --force-with-lease origin develop` after a rebase. Keep the backup branch until the user is satisfied with the result.

Report:

- the fork commits dropped or reduced, with the upstream commit that replaces each, and why the others are still needed
- conflicts and how they were resolved
- build and test results per RimWorld version, including anything that wasn't run
- documentation changes, with corrections unrelated to the rebase listed separately
- problems that existed before the rebase, with enough detail to hand over to a new session
