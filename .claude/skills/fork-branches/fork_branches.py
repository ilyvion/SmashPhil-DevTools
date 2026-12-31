#!/usr/bin/env python3
"""Maintains develop as phil/develop with the fork/* branches merged onto it, in the order of branches.txt.

Usage:
  fork_branches.py status
      Fetches, then lists upstream's new commits, each branch's commits ("-": the same patch is upstream,
      "+": it isn't), and commits that would be lost by a rebuild.

  fork_branches.py commit fork/<name> [--new [<start>...]] (-m <message> | -F <file>) -- <path>...
      Commits the working tree's changes in the given paths to the branch and merges it into develop.
      The working tree's files aren't touched, and what is staged in other paths stays staged.
      --new creates the branch, from <start> or else from the upstream commit that develop is based on.
      With several, it starts from a merge of them. It must be in branches.txt already, with
      "from <start>, <start>" for those that are branches. Ends with a sync.

  fork_branches.py sync
      Merges each branch that others start from ("from" in branches.txt) into those that lack its latest
      commits, and merges them into develop. The content of develop stays the same.

  fork_branches.py rebuild [--retire fork/<name>]... [--discard-direct] [--force]
      Merges the branches onto phil/develop in a separate worktree, builds everything there, tags the
      result rebuild/<date> and moves develop to it. Does nothing if upstream has nothing new, unless
      --retire or --force is given.
      --retire leaves a branch out and renames it to retired/<name>. It must be gone from branches.txt.
      --discard-direct drops commits on develop that are on no branch.
  fork_branches.py rebuild --continue | --abort
      After a conflict is resolved and staged in the worktree, or after a failed build.

Exit codes: 0 done; 1 stopped, with the reason and the next step printed; 2 usage error.
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from datetime import date
from pathlib import Path

UPSTREAM = "phil/develop"
PREFIX = "fork/"
# The branches in the order they are merged, one per line, as "<branch>" or "<branch> from <the branches it
# starts from, separated by commas>"; "#" starts a comment.
ORDER = ".claude/skills/fork-branches/branches.txt"
CACHE = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "devtools-fork"
# Test_DevTools.csproj refers to its sibling projects through a folder named DevTools.
WORKTREE = CACHE / "DevTools"
STATE = CACHE / "rebuild.json"
LINT = Path.home() / ".claude/skills/commit-message/lint.sh"
# Records conflict resolutions and reuses them the next time the same conflict comes up.
RERERE = ["-c", "rerere.enabled=true", "-c", "rerere.autoupdate=true"]


class Stop(Exception):
    pass


def run_git(*args, cwd=None, env=None, stdin=None):
    return subprocess.run(["git", "-C", str(cwd or ROOT), *args], capture_output=True, encoding="utf-8",
                          env={**os.environ, **(env or {})}, input=stdin)


def git(*args, **kwargs):
    result = run_git(*args, **kwargs)
    if result.returncode != 0:
        raise Stop(f"git {' '.join(args[:3])} failed:\n{result.stderr.strip() or result.stdout.strip()}")
    return result.stdout.rstrip("\n")


def is_ancestor(older, newer):
    return run_git("merge-base", "--is-ancestor", older, newer).returncode == 0


def refs(pattern):
    return git("for-each-ref", "--format=%(refname)", pattern).splitlines()


def branches():
    return [ref.removeprefix("refs/heads/") for ref in refs(f"refs/heads/{PREFIX}")]


def entries():
    """The branches in branches.txt, each with a list of the branches it starts from."""
    result = []
    for line in (ROOT / ORDER).read_text(encoding="utf-8").splitlines():
        text = line.partition("#")[0].strip()
        if not text:
            continue
        name, separator, rest = text.partition(" from ")
        bases = [base.strip() for base in rest.split(",")] if separator else []
        if any(len(word.split()) != 1 for word in [name, *bases]):
            raise Stop(f"{ORDER} has a line that is neither '<branch>' nor '<branch> from <branch>, ...':\n  {line}")
        result.append((name.strip(), bases))
    return result


def listed():
    return [name for name, _ in entries()]


def behind():
    """Which branches lack commits of a branch they start from."""
    names = branches()
    return [f"{name} lacks commits of {base}, which it starts from; run fork_branches.py sync"
            for name, bases in entries() for base in bases
            if name in names and base in names and not is_ancestor(base, name)]


def shares_commits(name, other, bases):
    """Whether both branches have commits that are neither upstream's nor from the branches that name starts from."""
    common = run_git("merge-base", name, other).stdout.strip()
    return bool(common and git("rev-list", "--max-count=1", common, "--not", UPSTREAM, *bases))


def order_problems(retire=()):
    """Differences between branches.txt and the branches there are, apart from the ones being retired."""
    order = listed()
    names = [name for name in branches() if name not in retire]
    problems = [f"{name} is listed twice" for name in sorted(set(order)) if order.count(name) > 1]
    problems += [f"{name} is being retired, but still listed" for name in order if name in retire]
    problems += [f"{name} is listed, but there is no such branch" for name in order
                 if name not in names and name not in retire]
    problems += [f"{name} isn't listed" for name in names if name not in order]
    present = [name for name in order if name in names]
    problems += [f"{later} is listed after {earlier}, which starts from it"
                 for i, earlier in enumerate(present) for later in present[i + 1:] if is_ancestor(later, earlier)]
    for name, bases in entries():
        if name not in present:
            continue
        before = present[:present.index(name)]
        missing = [base for base in bases if base not in before]
        if missing:
            problems += [f"{name} starts from {base}, which isn't a branch listed before it" for base in missing]
            continue
        problems += [f"{name} has commits of {other}, but its line doesn't say 'from {other}'"
                     for other in before if other not in bases and shares_commits(name, other, bases)]
    return problems


def main_worktree():
    here = Path(__file__).resolve().parent
    listing = subprocess.run(["git", "-C", str(here), "worktree", "list", "--porcelain"],
                             capture_output=True, encoding="utf-8", check=True).stdout
    return Path(listing.splitlines()[0].removeprefix("worktree "))


def require_develop():
    if run_git("symbolic-ref", "--short", "HEAD").stdout.strip() != "develop":
        raise Stop(f"{ROOT} must have develop checked out")
    if run_git("rev-parse", "-q", "--verify", "MERGE_HEAD").returncode == 0:
        raise Stop(f"A merge is in progress in {ROOT}")


def require_clean():
    changes = git("status", "--short", "--untracked-files=no")
    if changes:
        raise Stop(f"{ROOT} has uncommitted changes:\n{changes}")


def direct_commits():
    """Commits on develop that are neither upstream's nor on a branch."""
    known = [UPSTREAM, *branches(), *refs("refs/heads/retired/")]
    return git("log", "--no-merges", "--format=%h %s", "develop", "--not", *known).splitlines()


def origin_problems():
    problems = []
    local = set(branches())
    retired = {ref.removeprefix("refs/heads/retired/") for ref in refs("refs/heads/retired/")}
    for ref in refs(f"refs/remotes/origin/{PREFIX}"):
        name = ref.removeprefix("refs/remotes/origin/")
        if name not in local:
            if name.removeprefix(PREFIX) not in retired:
                problems.append(f"{name} is on origin but not here")
        elif not is_ancestor(ref, name):
            problems.append(f"origin's {name} has commits that the local one lacks")
    if run_git("rev-parse", "-q", "--verify", "origin/develop").returncode == 0:
        unknown = git("log", "--no-merges", "--format=%h %s", "origin/develop",
                      "--not", UPSTREAM, "--branches", "--tags").splitlines()
        problems += [f"only on origin/develop: {line}" for line in unknown]
    return problems


def fetch():
    git("fetch", "phil")
    git("fetch", "origin")


def status(_):
    fetch()
    print(f"Upstream's commits that develop lacks:\n{indent(git('log', '--format=%h %s', f'develop..{UPSTREAM}'))}")
    names = [name for name in listed() if name in branches()]
    names += [name for name in branches() if name not in names]
    for name in names:
        contained = [other for other in names if other != name and is_ancestor(other, name)
                     and git("rev-parse", other) != git("rev-parse", name)]
        own = set(git("rev-list", "--no-merges", name, "--not", UPSTREAM, *contained).splitlines())
        lines = [f"{mark} {sha[:9]} {subject}" for mark, sha, subject in
                 (line.split(" ", 2) for line in git("cherry", "-v", UPSTREAM, name).splitlines()) if sha in own]
        based = f" (starts from {', '.join(contained)})" if contained else ""
        merged = "" if is_ancestor(name, "develop") else " NOT MERGED INTO develop"
        print(f"{name}{based}{merged}:\n{indent(chr(10).join(lines))}")
    print(f"Problems with {ORDER}:\n{indent(chr(10).join(order_problems()))}")
    print(f"Branches that are behind the one they start from:\n{indent(chr(10).join(behind()))}")
    print(f"Commits on develop that are on no branch:\n{indent(chr(10).join(direct_commits()))}")
    print(f"On origin, but not here:\n{indent(chr(10).join(origin_problems()))}")
    if STATE.exists():
        print(f"A rebuild is in progress in {WORKTREE}")
    return 0


def indent(text):
    return "\n".join(f"  {line}" for line in text.splitlines()) or "  (none)"


def commit_tree(tree, parents, message, sign=True):
    signed = sign and run_git("config", "--type=bool", "commit.gpgsign").stdout.strip() == "true"
    args = ["commit-tree", tree]
    for parent in parents:
        args += ["-p", parent]
    return git(*args, *(["-S"] if signed else []), "-F", "-", stdin=message)


def require_no_rebuild():
    if STATE.exists():
        raise Stop("A rebuild is in progress; finish or abort it first")


def require_not_checked_out(name):
    if f"branch refs/heads/{name}" in git("worktree", "list", "--porcelain").splitlines():
        raise Stop(f"{name} is checked out in another worktree")


def sync(_):
    require_develop()
    require_no_rebuild()
    if not sync_branches():
        print("Every branch has the commits of the one it starts from")
    return 0


def sync_branches():
    """Merges each branch into those that start from it, and those into develop. Returns whether it did anything."""
    names = branches()
    changed = False
    for name, base in [(name, base) for name, bases in entries() for base in bases]:
        if name not in names or base not in names:
            continue
        old = tip = git("rev-parse", name)
        if not is_ancestor(base, name):
            require_not_checked_out(name)
            merged = run_git("merge-tree", "--write-tree", "--name-only", name, base)
            if merged.returncode != 0:
                raise Stop(f"{name} starts from {base}, but {base}'s latest commits conflict with it, so it still "
                           f"lacks them:\n{indent(merged.stdout + merged.stderr)}\n"
                           "Merge them in a worktree, resolve the conflicts the way develop has it, and commit:\n"
                           f"  git worktree add <folder> {name}\n"
                           f"  git -C <folder> merge {base}\n"
                           "Then remove the worktree and run fork_branches.py sync")
            tip = commit_tree(merged.stdout.splitlines()[0], [old, base], f"Merge branch '{base}' into {name}")
        if is_ancestor(tip, "develop"):
            continue
        develop = git("rev-parse", "develop")
        tree = git("rev-parse", f"{develop}^{{tree}}")
        merged = run_git("merge-tree", "--write-tree", develop, tip)
        if merged.returncode != 0 or merged.stdout.splitlines()[0] != tree:
            raise Stop(f"{name} with {base}'s latest commits doesn't merge into develop without changing develop's "
                       f"files, so {name} and develop were left as they are. Merge {base} into {name} in a "
                       f"worktree if it isn't yet, then run git merge --no-ff {name} on develop and check the result")
        merge = commit_tree(tree, [develop, tip], f"Merge branch '{name}' into develop")
        git("update-ref", "--stdin", stdin=f"update refs/heads/{name} {tip} {old}\n"
                                           f"update refs/heads/develop {merge} {develop}\n")
        print(f"{name} has the latest commits of {base}, and is merged into develop ({merge[:9]})")
        changed = True
    return changed


def start_commit(name, starts):
    """The commit that the new branch name starts from: the only start, or a merge of them."""
    commits = [git("rev-parse", "--verify", f"{start}^{{commit}}") for start in starts]
    for start, sha in zip(starts, commits):
        if not is_ancestor(sha, "develop"):
            raise Stop(f"develop doesn't contain {start}; merge that first")
    tip = commits[0]
    for start, sha in zip(starts[1:], commits[1:]):
        merged = run_git("merge-tree", "--write-tree", "--name-only", tip, sha)
        if merged.returncode != 0:
            raise Stop(f"{start} conflicts with the other branches that {name} starts from. Nothing was changed.\n"
                       f"{merged.stdout}{merged.stderr}")
        tip = commit_tree(merged.stdout.splitlines()[0], [tip, sha], f"Merge branch '{start}' into {name}")
    return tip


def commit(args):
    require_develop()
    require_no_rebuild()
    name = args.branch
    if not name.startswith(PREFIX):
        raise Stop(f"The branch's name must start with {PREFIX}")
    exists = name in branches()
    if args.new is None:
        if not exists:
            raise Stop(f"{name} doesn't exist; pass --new to create it. Existing: {', '.join(branches())}")
        tip = git("rev-parse", name)
        if not is_ancestor(tip, "develop"):
            raise Stop(f"develop doesn't contain {name}'s latest commit; merge that first")
    else:
        if exists:
            raise Stop(f"{name} already exists")
        if name not in listed():
            raise Stop(f"Add {name} to {ORDER} first, at the place where it should be merged")
        if sorted(dict(entries())[name]) != sorted(start for start in args.new if start in branches()):
            raise Stop(f"{ORDER} and --new differ about the branches that {name} starts from")
        tip = start_commit(name, args.new) if args.new else git("merge-base", "develop", UPSTREAM)
    require_not_checked_out(name)

    message = Path(args.file).read_text(encoding="utf-8") if args.file else args.message
    message = git("stripspace", stdin=message)
    if not message:
        raise Stop("The commit message is empty")
    if LINT.exists():
        lint = subprocess.run([str(LINT), message], cwd=ROOT, capture_output=True, encoding="utf-8")
        if lint.returncode != 0:
            raise Stop(f"The commit message was rejected:\n{lint.stdout}{lint.stderr}")

    develop = git("rev-parse", "develop")
    paths = [os.path.relpath(Path(path).absolute(), ROOT) for path in args.paths]
    with tempfile.TemporaryDirectory() as folder:
        env = {"GIT_INDEX_FILE": str(Path(folder) / "index")}
        git("read-tree", develop, env=env)
        git("add", "-A", "--", *paths, env=env)
        tree = git("write-tree", env=env)
    if tree == git("rev-parse", f"{develop}^{{tree}}"):
        raise Stop("The given paths have no changes")

    change = commit_tree(tree, [develop], "change", sign=False)
    picked = run_git("merge-tree", "--write-tree", "--name-only", f"--merge-base={develop}", tip, change)
    if picked.returncode != 0:
        raise Stop(f"The change doesn't apply to {name} by itself, so it probably needs code from another "
                   f"branch. Nothing was changed.\n{picked.stdout}{picked.stderr}")
    on_branch = commit_tree(picked.stdout.splitlines()[0], [tip], message)
    merged = run_git("merge-tree", "--write-tree", develop, on_branch)
    if merged.returncode != 0 or merged.stdout.splitlines()[0] != tree:
        raise Stop(f"Merging {name} into develop wouldn't give the working tree's content. Nothing was changed.")
    merge = commit_tree(tree, [develop, on_branch], f"Merge branch '{name}' into develop")

    old = tip if exists else "0" * 40
    git("update-ref", "--stdin", stdin=f"update refs/heads/{name} {on_branch} {old}\n"
                                       f"update refs/heads/develop {merge} {develop}\n")
    git("reset", "-q", "--", *paths)
    print(git("show", "--stat", "--format=%h %s", on_branch))
    print(f"{name} is merged into develop ({merge[:9]})\ngit status -s:\n{indent(git('status', '--short'))}")
    sync_branches()
    return 0


def rebuild(args):
    if args.abort:
        remove_worktree()
        STATE.unlink(missing_ok=True)
        print("The rebuild was aborted; develop is unchanged")
        return 0
    require_develop()
    require_clean()
    if args.resume:
        if not STATE.exists():
            raise Stop("No rebuild is in progress")
        state = json.loads(STATE.read_text(encoding="utf-8"))
        if state["develop"] != git("rev-parse", "develop"):
            raise Stop("develop has changed since the rebuild began; run rebuild --abort and start again")
        finish_merge()
    else:
        state = start(args)
        if state is None:
            return 0
    for name, tip in state["branches"]:
        merge_branch(name, tip)
    build()
    publish(state)
    return 0


def start(args):
    if STATE.exists():
        raise Stop(f"A rebuild is in progress in {WORKTREE}; use rebuild --continue or --abort")
    fetch()
    names = branches()
    for name in args.retire:
        if name not in names:
            raise Stop(f"{name} doesn't exist")
        if run_git("rev-parse", "-q", "--verify", f"refs/heads/retired/{name.removeprefix(PREFIX)}").returncode == 0:
            raise Stop(f"retired/{name.removeprefix(PREFIX)} already exists")
        for other in names:
            if other not in args.retire and is_ancestor(name, other):
                raise Stop(f"{other} contains {name}, so {name} can't be retired alone")
    problems = order_problems(args.retire)
    if problems:
        raise Stop(f"Correct {ORDER} and commit it to its branch:\n{indent(chr(10).join(problems))}")
    if behind():
        raise Stop("\n".join(behind()))
    problems = origin_problems()
    if problems:
        raise Stop(f"origin has work that isn't here:\n{indent(chr(10).join(problems))}")
    direct = direct_commits()
    if direct and not args.discard_direct:
        raise Stop("These commits on develop are on no branch, and a rebuild would lose them. Put them on a "
                   f"branch, or pass --discard-direct:\n{indent(chr(10).join(direct))}")
    if is_ancestor(UPSTREAM, "develop") and not args.retire and not args.force:
        print("Upstream has nothing new")
        return None
    kept = listed()
    if not kept:
        raise Stop(f"{ORDER} lists no branches to merge")
    state = {
        "develop": git("rev-parse", "develop"),
        "branches": [[name, git("rev-parse", name)] for name in kept],
        "retire": [[name, git("rev-parse", name)] for name in args.retire],
    }
    remove_worktree()
    CACHE.mkdir(parents=True, exist_ok=True)
    git("worktree", "add", "--detach", str(WORKTREE), UPSTREAM)
    STATE.write_text(json.dumps(state), encoding="utf-8")
    return state


def remove_worktree():
    if WORKTREE.exists():
        git("worktree", "remove", "--force", str(WORKTREE))
    git("worktree", "prune")


def unmerged():
    return git("diff", "--name-only", "--diff-filter=U", cwd=WORKTREE)


def finish_merge():
    if run_git("rev-parse", "-q", "--verify", "MERGE_HEAD", cwd=WORKTREE).returncode != 0:
        return
    if unmerged():
        raise Stop(f"Still unresolved in {WORKTREE}, or not staged:\n{indent(unmerged())}")
    git(*RERERE, "commit", "--no-edit", cwd=WORKTREE)


def merge_branch(name, tip):
    if run_git("merge-base", "--is-ancestor", tip, "HEAD", cwd=WORKTREE).returncode == 0:
        return
    result = run_git(*RERERE, "merge", "--no-ff", "-m", f"Merge branch '{name}' into develop", tip, cwd=WORKTREE)
    if result.returncode == 0:
        print(f"Merged {name}")
        return
    if run_git("rev-parse", "-q", "--verify", "MERGE_HEAD", cwd=WORKTREE).returncode != 0:
        raise Stop(f"Merging {name} failed:\n{result.stdout}{result.stderr}")
    if unmerged():
        raise Stop(f"{name} conflicts in:\n{indent(unmerged())}\n"
                   f"Resolve them in {WORKTREE}, stage them and run rebuild --continue")
    git(*RERERE, "commit", "--no-edit", cwd=WORKTREE)
    print(f"Merged {name}, with conflict resolutions from an earlier rebuild; check them:\n"
          f"{indent(git('show', '--remerge-diff', '--format=', 'HEAD', cwd=WORKTREE))}")


def build():
    out = CACHE / "out"
    shutil.rmtree(out, ignore_errors=True)
    # Test_DevTools takes DevTools.dll from its own output folder, so it shares that of the 1.7 build.
    for label, project, options in (
            ("DevTools for 1.6", "DevTools", ["-p:RimWorldVersion=1.6", f"-p:OutDir={out}/1.6/"]),
            ("DevTools for 1.7", "DevTools", ["-p:RimWorldVersion=1.7", f"-p:OutDir={out}/1.7/"]),
            ("the test adapter", "DevTools.TestAdapter", [f"-p:OutDir={out}/adapter/"]),
            ("Test_DevTools", "Test_DevTools", [f"-p:OutDir={out}/1.7/"])):
        result = subprocess.run(["dotnet", "build", f"{project}/{project}.csproj", *options],
                                cwd=WORKTREE, capture_output=True, encoding="utf-8")
        if result.returncode != 0:
            errors = sorted({line.strip() for line in result.stdout.splitlines() if "error" in line})
            raise Stop(f"Building {label} failed in {WORKTREE}:\n{indent(chr(10).join(errors) or result.stdout)}")
        print(f"Built {label}")


def unused_tag(name):
    number, tag = 1, name
    while run_git("rev-parse", "-q", "--verify", f"refs/tags/{tag}").returncode == 0:
        number += 1
        tag = f"{name}.{number}"
    return tag


def publish(state):
    require_clean()
    new = git("rev-parse", "HEAD", cwd=WORKTREE)
    old = state["develop"]
    for name, tip in state["branches"] + state["retire"]:
        if git("rev-parse", name) != tip:
            raise Stop(f"{name} has changed since the rebuild began; run rebuild --abort and start again")
    if not git("tag", "--contains", old):
        replaced = unused_tag(f"replaced/{date.today()}")
        git("tag", "--no-sign", replaced, old)
        print(f"Tagged the old develop {replaced}")
    git("reset", "--keep", new)
    tag = unused_tag(f"rebuild/{date.today()}")
    git("tag", "--no-sign", tag, new)
    for name, _ in state["retire"]:
        git("branch", "-m", name, f"retired/{name.removeprefix(PREFIX)}")
        print(f"Renamed {name} to retired/{name.removeprefix(PREFIX)}")
    remove_worktree()
    STATE.unlink()
    print(f"develop is now {new[:9]}, tagged {tag}. It was {old[:9]}. Compare them with:\n"
          f"  git diff {old[:9]} {tag}")


def parse(argv):
    parser = argparse.ArgumentParser(usage=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("status").set_defaults(run=status)

    command = commands.add_parser("commit")
    command.add_argument("branch")
    command.add_argument("--new", nargs="*", metavar="START")
    text = command.add_mutually_exclusive_group(required=True)
    text.add_argument("-m", dest="message")
    text.add_argument("-F", dest="file")
    command.add_argument("paths", nargs="+")
    command.set_defaults(run=commit)

    commands.add_parser("sync").set_defaults(run=sync)

    command = commands.add_parser("rebuild")
    command.add_argument("--retire", action="append", default=[])
    command.add_argument("--discard-direct", action="store_true")
    command.add_argument("--force", action="store_true")
    step = command.add_mutually_exclusive_group()
    step.add_argument("--continue", dest="resume", action="store_true")
    step.add_argument("--abort", action="store_true")
    command.set_defaults(run=rebuild)
    return parser.parse_args(argv)


if __name__ == "__main__":
    arguments = parse(sys.argv[1:])
    ROOT = main_worktree()
    try:
        sys.exit(arguments.run(arguments))
    except (OSError, Stop) as error:
        print(f"Stopped: {error}", file=sys.stderr)
        sys.exit(1)
