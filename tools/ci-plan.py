#!/usr/bin/env python3
"""Decide whether client CI or the UI scenario shards need to run."""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

GATES = {"ci.yml": "build-test", "ui-scenarios.yml": "ui-scenarios"}
UI_WORKFLOW = ".github/workflows/ui-scenarios.yml"
# Only these can't change the screen. Everything else runs the UI shards: the workflow that starts
# them, and every file or folder nobody has named here, a new one under .github included.
SKIPPED_FILES = {
    ".github/workflows/ci.yml",
    ".github/workflows/dco.yml",
    ".github/workflows/preview-sweep.yml",
    ".github/workflows/whole-game-sweeps.yml",
    "tools/check-workflow-timeouts.py",  # only ci.yml calls it
}
SKIPPED_FOLDERS = ("docs/", ".github/ISSUE_TEMPLATE/", "tools/release/")
TREE_STEP = "Tested client tree "


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8", errors="surrogateescape", timeout=15)


def actions(path):
    return json.loads(subprocess.check_output(["gh", "api", "--method", "GET", path], timeout=15))


def affects_ui(path):
    root_markdown = "/" not in path and path.endswith(".md")
    return not (root_markdown or path in SKIPPED_FILES or path.startswith(SKIPPED_FOLDERS))


def cannot_change_ui(read_git):
    """Whether no file between HEAD's first parent and HEAD can change the screen."""
    # Both names of a rename, so moving a UI file out of the tested tree still runs it.
    paths = read_git("diff", "--name-only", "--no-renames", "-z", "HEAD^1", "HEAD", "--").split("\0")[:-1]
    return bool(paths) and not any(map(affects_ui, paths))


def check_pull_request_checkout(event, read_git):
    # HEAD is the merge of the pull request's head into main, so HEAD^1 is the main it was merged
    # into. That can be newer than the event's base.sha.
    parents = read_git("rev-parse", "HEAD^1", "HEAD^2").splitlines()
    if parents[1:] != [event["pull_request"]["head"]["sha"]]:
        raise ValueError("the checkout does not match the pull request merge")


def covered_run(repo, sha, tree, workflow, read):
    pulls = read(f"repos/{repo}/commits/{sha}/pulls?per_page=100")
    matches = [pr for pr in pulls
               if pr.get("merged_at") and pr.get("merge_commit_sha") == sha
               and pr["base"]["ref"] == "main" and pr["base"]["repo"]["full_name"] == repo]
    if len(matches) != 1:
        return None
    # The run's step name records the tree it really tested (the pull request's merge into main at
    # that moment), so the head's own tree doesn't matter.
    head = matches[0]["head"]["sha"]
    if not re.fullmatch(r"[0-9a-f]{40}", head):
        return None
    runs = read(f"repos/{repo}/actions/workflows/{workflow}/runs?event=pull_request&head_sha={head}&per_page=10")
    for run in runs["workflow_runs"]:
        if run["head_sha"] != head or run["event"] != "pull_request" or run["conclusion"] != "success":
            continue
        job_list = read(f"repos/{repo}/actions/runs/{run['id']}/jobs?per_page=100")
        if any(job["name"] == GATES[workflow] and job["conclusion"] == "success"
               and any(step["name"] == TREE_STEP + tree and step["conclusion"] == "success"
                       for step in job["steps"]) for job in job_list["jobs"]):
            return f"https://github.com/{repo}/actions/runs/{run['id']}"
    return None


def decide(workflow, env, event, tree, read=actions, read_git=git):
    try:
        kind = env["GITHUB_EVENT_NAME"]
        if kind == "pull_request" and workflow == "ui-scenarios.yml":
            check_pull_request_checkout(event, read_git)
            if cannot_change_ui(read_git):
                return "skip", "The pull request changes only files that can't change the screen."
        if kind == "push" and env["GITHUB_REF"] == "refs/heads/main" and tree:
            # One commit on the old main: judge it by its files, as its pull request was judged.
            if (workflow == "ui-scenarios.yml" and event.get("before")
                    and event["before"] == read_git("rev-parse", "HEAD^1").strip() and cannot_change_ui(read_git)):
                return "skip", "The push changes only files that can't change the screen."
            url = covered_run(env["GITHUB_REPOSITORY"], env["GITHUB_SHA"], tree, workflow, read)
            if url:
                return "skip", f"The pull request passed with this client tree: {url}."
    except (KeyError, OSError, ValueError, TypeError, subprocess.SubprocessError) as error:
        return "run", f"Could not verify coverage ({type(error).__name__}). Running the full suite."
    return "run", "Running the full suite."


def plan(workflow):
    tree = git("rev-parse", "HEAD^{tree}").strip()
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    suite, reason = decide(workflow, os.environ, event, tree)
    print(reason)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        output.write(f"tree={tree}\nsuite={suite}\n")


def self_test():
    from unittest.mock import Mock

    head, sha, tree, older = "a" * 40, "b" * 40, "c" * 40, "d" * 40
    repo = "Majik-Gaming/majik.client"
    push = {"GITHUB_EVENT_NAME": "push", "GITHUB_REF": "refs/heads/main", "GITHUB_SHA": sha, "GITHUB_REPOSITORY": repo}
    pr_event = {"pull_request": {"head": {"sha": head}}}
    merged = {"merged_at": "2026-12-28T12:00:00Z", "merge_commit_sha": sha,
              "base": {"ref": "main", "repo": {"full_name": repo}}, "head": {"sha": head}}
    run = {"id": 1, "event": "pull_request", "head_sha": head, "conclusion": "success"}
    ui = "ui-scenarios.yml"
    for workflow, gate in GATES.items():
        proof = {"name": TREE_STEP + tree, "conclusion": "success"}
        job = {"name": gate, "conclusion": "success", "steps": [proof]}
        for label, pulls, runs, jobs, expected in (
            ("tested tree", [merged], [run], [job], "skip"),
            ("direct push", [], [run], [job], "run"),
            ("ambiguous merge", [merged, merged], [run], [job], "run"),
            ("other merge", [dict(merged, merge_commit_sha=older)], [run], [job], "run"),
            ("failed run", [merged], [dict(run, conclusion="failure")], [job], "run"),
            ("cancelled run", [merged], [dict(run, conclusion="cancelled")], [job], "run"),
            ("run of an older head", [merged], [dict(run, head_sha=older)], [job], "run"),
            ("skipped check", [merged], [run], [dict(job, conclusion="skipped")], "run"),
            ("main moved: another tree was tested", [merged], [run], [dict(job, steps=[dict(proof, name=TREE_STEP + older)])], "run"),
            ("missing test evidence", [merged], [run], [dict(job, steps=[])], "run"),
        ):
            read = Mock(side_effect=[pulls, {"workflow_runs": runs}, {"jobs": jobs}])
            assert decide(workflow, push, {}, tree, read)[0] == expected, (workflow, label)
            if expected == "skip":
                assert [call.args[0] for call in read.call_args_list] == [
                    f"repos/{repo}/commits/{sha}/pulls?per_page=100",
                    f"repos/{repo}/actions/workflows/{workflow}/runs?event=pull_request&head_sha={head}&per_page=10",
                    f"repos/{repo}/actions/runs/1/jobs?per_page=100"]
        for error in (OSError(), subprocess.TimeoutExpired("gh", 15), subprocess.CalledProcessError(1, "gh")):
            suite, reason = decide(workflow, push, {}, tree, Mock(side_effect=error))
            assert suite == "run" and type(error).__name__ in reason, (workflow, reason)

    def checkout(paths, parents=f"{older}\n{head}\n"):
        def read_git(*args):
            if args[0] == "diff":
                assert args[-3:] == ("HEAD^1", "HEAD", "--"), args
                return paths
            return parents if "HEAD^2" in args else f"{older}\n"
        return read_git

    no_lookup = Mock(side_effect=AssertionError("This decision must not look up an old run"))
    nothing_found = lambda _: []
    pr = dict(push, GITHUB_EVENT_NAME="pull_request")
    metadata = ".github/workflows/ci.yml\0tools/release/publish-release.ps1\0tools/check-workflow-timeouts.py\0"
    documents = "docs/reference/visual-check.md\0README.md\0.github/ISSUE_TEMPLATE/bug_report.yml\0"
    for paths, skipped in ((metadata, True), (documents, True), (".github/workflows/dco.yml\0", True),
                           ("", False), (metadata + UI_WORKFLOW + "\0", False),
                           (metadata + "future-dir/new-file\0", False), (".github/actions/setup/action.yml\0", False),
                           (".github/workflows/new.yml\0", False), (".github/dependabot.yml\0", False),
                           ("tools/scenario-shard.ps1\0", False), ("tools/ci-plan.py\0", False),
                           ("src/Notes.md\0", False), ("game/Old.tscn\0tools/release/New.tscn\0", False)):
        # The pull request, then its merge: one commit on the old main.
        expected = "skip" if skipped else "run"
        assert decide(ui, pr, pr_event, tree, no_lookup, checkout(paths))[0] == expected, paths
        read = no_lookup if skipped else nothing_found
        assert decide(ui, push, {"before": older}, tree, read, checkout(paths))[0] == expected, paths
    # A push of more than the one commit, or with no known former head, is not judged by its files.
    for before in (head, "0" * 40, None):
        assert decide(ui, push, {"before": before}, tree, nothing_found, checkout(documents))[0] == "run", before
    # build-test has no path rule.
    assert decide("ci.yml", push, {"before": older}, tree, nothing_found, checkout(documents))[0] == "run"
    assert decide("ci.yml", pr, pr_event, tree, no_lookup)[0] == "run"
    # The event's base.sha may be older than the main the head was merged into; the head may not differ.
    stale = {"pull_request": {"base": {"sha": sha}, "head": {"sha": head}}}
    assert decide(ui, pr, stale, tree, no_lookup, checkout(documents))[0] == "skip"
    assert decide(ui, pr, pr_event, tree, no_lookup, checkout(documents, f"{older}\n{sha}\n"))[0] == "run"
    for kind in ("schedule", "workflow_dispatch", "merge_group"):
        assert decide(ui, dict(push, GITHUB_EVENT_NAME=kind), {}, tree, no_lookup)[0] == "run"
    assert decide(ui, dict(push, GITHUB_REF="refs/heads/other"), {}, tree, no_lookup)[0] == "run"
    print("ci-plan: event, path and tested-tree decisions ok")


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        self_test()
    elif len(sys.argv) == 2 and sys.argv[1] in GATES:
        plan(sys.argv[1])
    else:
        sys.exit("usage: ci-plan.py {ci.yml|ui-scenarios.yml|--self-test}")
