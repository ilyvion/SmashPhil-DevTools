---
name: fork-branches
description: |
  Use when adding a feature to this DevTools fork, improving or fixing an existing one, or committing any other change to it, when the user asks to sync with or pull in Phil's upstream (`phil/develop`), or when a branch of the fork may have been merged upstream.
  - Puts each change on its `fork/*` branch and merges it into `develop`.
  - Rebuilds `develop` from upstream's new HEAD and the fork's branches, retires branches that upstream has made obsolete, verifies the result on RimWorld 1.6 and 1.7, and brings the documentation up to date.
  - Any additional instructions provided are also taken into account.
argument-hint: "[ADDITIONAL-INSTRUCTIONS...]"
---

# The fork's branches

Additional instructions: $ARGUMENTS

`develop` is `phil/develop`'s HEAD with the `fork/*` branches merged onto it, and nothing else. The branches are never rebased, so their commits keep their hashes. `develop` gets new ones at each rebuild.

`branches.txt` in this folder lists the branches in the order they are merged, with the theme of each. Every rebuild follows it, so `develop` keeps the same shape. The script stops when the list and the branches that exist differ.

Each branch is meant to be offered to upstream by itself, so it contains only its own commits and starts from `phil/develop`. `fork/<name> from fork/<other>` marks the exception: a branch that can't work without another one, and so can only be offered after it. Never merge a `fork/*` branch into another. Later commits of the other branch meet it on `develop`.

`fork_branches.py` in this folder does the mechanical part. Run it with `--help` for its options. `RW` below is `/home/alex/Documents/Projects/RimWorld`.

## Add a feature, or improve or fix an existing one

The commit goes to the branch the change belongs to, and that branch is then merged onto `develop`. The script does both in one step.

1. Edit and test in this directory with `develop` checked out, since the mods build from it.
2. Choose the branch:
   - **It improves or fixes something the fork added:** the branch that added it. `git log --oneline phil/develop..fork/<name> -- <path>` shows which one has the commits.
   - **It is new, but fits a theme in `branches.txt`:** that theme's branch.
   - **It belongs to none of them:** a new branch. Add it to `branches.txt` with its theme, after the existing ones, but before `fork/tooling`, which stays last. Don't reorder the others. Pass `--new` in step 3. Then commit `branches.txt` to `fork/tooling` in the same way.
3. Commit with the script instead of `git commit`. List every changed file, new and deleted ones included:
   ```bash
   .claude/skills/fork-branches/fork_branches.py commit fork/<name> -m "<message>" -- <path>...
   ```
   A change that belongs to several branches is one commit per branch, each with its own files.

   If the script says that the change doesn't apply to the branch, find out why, in this order:
   - **It uses another branch's code, but can do without it:** rewrite the change, or its tests, so that it stands on the branch alone.
   - **It only touches lines next to another branch's:** commit it to the branch in a worktree of its own, then merge the branch onto `develop` and resolve the conflict there, with `git -c rerere.enabled=true merge --no-ff`, so that the next rebuild reuses the resolution.
   - **It extends what another branch added:** it belongs to that branch.
   - **It can't work without another branch, but is an improvement of its own:** a new branch that starts from that one. Its line in `branches.txt` says `from fork/<other>`, and step 3 gets `--new fork/<other>`. If it needs several, ask the user.

   Code that only RimWorld 1.6 needs belongs to `fork/rimworld-1.6`, since upstream targets 1.7 only. The other branches don't use `v1_6` or `v1_7`. `TcpBridge.v1_6.cs` is an example of how to avoid it: a stand-in for a class that 1.6 leaves out, so that the code using the class is the same for both versions.
4. Update the reference docs as `CLAUDE.md` says.

The merges made this way are on top of `develop` in the order the changes were made. The next rebuild replaces them with a single merge per branch, in the order of `branches.txt`.

## Rebuild develop when upstream updates

### 1. Decide what is still needed

Run `fork_branches.py status`. If upstream has nothing new, say so and stop. Read the whole upstream diff (`git diff $(git merge-base develop phil/develop) phil/develop`), then go through **every** commit on the branches:

- **Same patch upstream:** `status` marks it `-`.
- **Same problem, different solution:** git can't detect this, and it may merge without a conflict. Compare what the commit fixes with what upstream's code does now.
- **Still needed:** name the upstream code that still has the problem or lacks the feature. A clean merge is not evidence that a commit is needed, or that it still does the right thing on top of upstream's code.

Prefer upstream's version when both solve the problem equally well. If dropping a commit would lose behavior, ask the user.

### 2. Retire what upstream covers

- **A whole branch:** remove it from `branches.txt`, commit that to `fork/tooling`, and pass `--retire fork/<name>` to `rebuild`. It is left out and renamed to `retired/<name>`.
- **Part of a branch:** create a new branch from `phil/develop` in a worktree of its own, cherry-pick the commits that are still needed, put it in the old one's place in `branches.txt`, and retire the old branch.

Don't delete branches, here or on `origin`, unless the user asks.

### 3. Rebuild

`git status -s` must show no changes to tracked files. If it does, ask the user what to do with them. Then run `fork_branches.py rebuild`, in one foreground Bash call with `timeout: 600000`. The mods keep building from the old `develop` until everything has been merged and built.

- **A conflict:** resolve it in the worktree the script names, so that both upstream's intent and the branch's intent survive. Stage the files and run `rebuild --continue`. The resolution is recorded and reused in later rebuilds; the script prints reused ones, so check them.
- **A failed build:** upstream targets 1.7 only, so its new code can break the 1.6 build (net48, 1.6 game API) without a conflict. Run `rebuild --abort`, and fix it in a commit on a branch, made in a worktree of its own. If the fix touches code that only upstream's new version has, it needs a new branch that starts from `phil/develop`, listed in `branches.txt`. `v1_6` and `v1_7` are the preprocessor symbols, and `DevTools.csproj` lists the files left out on 1.6. Then rebuild again.
- **Duplicate assembly attributes (CS0579):** a project compiles generated files from another `obj` subfolder. Each `.csproj` needs `obj\**` in `DefaultItemExcludes`, including any project upstream adds.

Compare the result with the old `develop` using the command the script prints, and account for every difference by an upstream change or a retired commit.

### 4. Test in the game

Run the full RealisticOrbitalTrade suite once per version and a test plan, one after the other, each in one foreground Bash call (`timeout: 600000`):

```bash
cd RW/RealisticOrbitalTrade && scripts/run_tests.sh 1.7
cd RW/RealisticOrbitalTrade && scripts/run_tests.sh 1.6
cd RW/RealisticOrbitalTrade && scripts/run_tests.sh --plan Smoke
```

`RW/rimworld-utils/running-tests.md` has the exit codes. For a failure, run the same tests on the old `develop` to tell whether the rebuild caused it: `git checkout --detach <its replaced/* or rebuild/* tag>`, then `git checkout develop`.

### 5. Update the documentation

Check these against the code, not only against the upstream diff:

- `CLAUDE.md` in this repository
- every file in `RW/rimworld-utils/devtools/`
- `RW/rimworld-utils/tests.md`
- `RW/rimworld-utils/running-tests.md`

`rimworld-utils` is a separate repository and may have uncommitted changes by the user; keep them.

`RW/rimworld-utils/scripts/check_devtools_docs.py` lists what changed since `devtools/` was last compared with the source, and prints the command that shows the changes. For each of them and each retired or altered commit, search `devtools/` for every place that describes the behavior. The same fact often appears in several files. Look specifically for:

- new, changed or removed attributes, CLI arguments, config fields and public helpers
- changes to what is written to `Test.log`; compare the documented format with a log from step 4
- changes to what fails, skips or aborts a run
- the list of unmerged upstream branches (`git branch -r --no-merged phil/develop`)

When `devtools/` matches all the changes, and `develop` is final, run `check_devtools_docs.py --mark-checked`, which records the commit that is checked out. Name no other DevTools commit or version in the documents.

Describe current behavior only, without history. Fix older mistakes you come across too, and list them separately in the report.

### 6. Report

Don't push, and don't commit in rimworld-utils, unless the user asks. When they ask for a push: the branches and tags are pushed normally. `develop`, and a branch that replaces one of the same name on `origin`, need `git push --force-with-lease origin <branch>`. Push the replaced branch's `retired/<name>` first.

Report:

- the commits and branches retired, with the upstream commit that replaces each, and why the others are still needed
- conflicts and how they were resolved
- build and test results per RimWorld version, including anything that wasn't run
- documentation changes, with corrections unrelated to the rebuild listed separately
- problems that existed before the rebuild, with enough detail to hand over to a new session
