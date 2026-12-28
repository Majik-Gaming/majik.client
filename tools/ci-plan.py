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
TREE_STEP = "Tested client tree "


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8", errors="surrogateescape", timeout=15)


def actions(path):
    return json.loads(subprocess.check_output(["gh", "api", "--method", "GET", path], timeout=15))


def affects_ui(path):
    # The UI workflow uses no local actions or release tools. The timeout checker
    # is only used by CI. Keep the existing documentation exclusions. New paths
    # run the UI suite unless covered here.
    if path == UI_WORKFLOW:
        return True
    documentation = path.startswith("docs/") or ("/" not in path and path.endswith(".md"))
    return not (documentation or path.startswith((".github/", "tools/release/"))
                or path == "tools/check-workflow-timeouts.py")


def pull_request_paths(event, read_git):
    pr = event["pull_request"]
    base = pr["base"]["sha"]
    head = pr["head"]["sha"]
    parents = read_git("rev-parse", "HEAD^1", "HEAD^2").splitlines()
    if parents != [base, head]:
        raise ValueError("the checkout does not match the pull request merge")
    # Report both names of a rename so moving a UI file out of the tested tree still runs it.
    return read_git("diff", "--name-only", "--no-renames", "-z", base, "HEAD", "--").split("\0")[:-1]


def covered_run(repo, sha, tree, workflow, read):
    pulls = read(f"repos/{repo}/commits/{sha}/pulls?per_page=100")
    matches = [pr for pr in pulls
               if pr.get("merged_at") and pr.get("merge_commit_sha") == sha
               and pr["base"]["ref"] == "main" and pr["base"]["repo"]["full_name"] == repo]
    if len(matches) != 1:
        return None
    head = matches[0]["head"]["sha"]
    if not re.fullmatch(r"[0-9a-f]{40}", head):
        return None
    if read(f"repos/{repo}/git/commits/{head}")["tree"]["sha"] != tree:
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
            paths = pull_request_paths(event, read_git)
            if paths and not any(map(affects_ui, paths)):
                return "skip", "The pull request changes only workflow, release, documentation or CI check files."
        if kind == "push" and env["GITHUB_REF"] == "refs/heads/main" and tree:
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
    pr_event = {"pull_request": {"base": {"sha": older}, "head": {"sha": head}}}
    merged = {"merged_at": "2026-12-28T12:00:00Z", "merge_commit_sha": sha,
              "base": {"ref": "main", "repo": {"full_name": repo}}, "head": {"sha": head}}
    run = {"id": 1, "event": "pull_request", "head_sha": head, "conclusion": "success"}
    ui = "ui-scenarios.yml"
    for workflow, gate in GATES.items():
        proof = {"name": TREE_STEP + tree, "conclusion": "success"}
        job = {"name": gate, "conclusion": "success", "steps": [proof]}
        for label, pulls, head_tree, runs, jobs, expected in (
            ("tested tree", [merged], tree, [run], [job], "skip"),
            ("direct push", [], tree, [run], [job], "run"),
            ("ambiguous merge", [merged, merged], tree, [run], [job], "run"),
            ("other merge", [dict(merged, merge_commit_sha=older)], tree, [run], [job], "run"),
            ("different PR tree", [merged], older, [run], [job], "run"),
            ("failed run", [merged], tree, [dict(run, conclusion="failure")], [job], "run"),
            ("stale green run", [merged], tree, [dict(run, head_sha=older)], [job], "run"),
            ("skipped check", [merged], tree, [run], [dict(job, conclusion="skipped")], "run"),
            ("different tested tree", [merged], tree, [run], [dict(job, steps=[dict(proof, name=TREE_STEP + older)])], "run"),
            ("missing test evidence", [merged], tree, [run], [dict(job, steps=[])], "run"),
        ):
            read = Mock(side_effect=[pulls, {"tree": {"sha": head_tree}}, {"workflow_runs": runs}, {"jobs": jobs}])
            assert decide(workflow, push, {}, tree, read)[0] == expected, (workflow, label)
            if expected == "skip":
                assert [call.args[0] for call in read.call_args_list] == [
                    f"repos/{repo}/commits/{sha}/pulls?per_page=100", f"repos/{repo}/git/commits/{head}",
                    f"repos/{repo}/actions/workflows/{workflow}/runs?event=pull_request&head_sha={head}&per_page=10",
                    f"repos/{repo}/actions/runs/1/jobs?per_page=100"]
        assert decide(workflow, push, {}, tree, Mock(side_effect=OSError))[0] == "run"

    read = Mock(side_effect=AssertionError("This event must not look up an old run"))
    pr = dict(push, GITHUB_EVENT_NAME="pull_request")
    metadata = ".github/workflows/ci.yml\0tools/release/publish-release.ps1\0tools/check-workflow-timeouts.py\0"
    for paths, expected in ((metadata, "skip"), ("docs/reference/visual-check.md\0README.md\0", "skip"),
                            ("", "run"), (metadata + UI_WORKFLOW + "\0", "run"),
                            (metadata + "future-dir/new-file\0", "run"), ("tools/scenario-shard.ps1\0", "run"),
                            ("tools/ci-plan.py\0", "run"), ("game/Old.tscn\0tools/release/New.tscn\0", "run")):
        read_git = Mock(side_effect=[f"{older}\n{head}\n", paths])
        assert decide(ui, pr, pr_event, tree, read, read_git)[0] == expected, paths
    assert decide(ui, pr, pr_event, tree, read, Mock(return_value=f"{older}\n{sha}\n"))[0] == "run"
    for kind in ("schedule", "workflow_dispatch", "merge_group"):
        assert decide(ui, dict(push, GITHUB_EVENT_NAME=kind), {}, tree, read)[0] == "run"
    assert decide("ci.yml", pr, pr_event, tree, read)[0] == "run"
    assert decide(ui, dict(push, GITHUB_REF="refs/heads/other"), {}, tree, read)[0] == "run"
    print("ci-plan: event, path and tested-tree decisions ok")


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        self_test()
    elif len(sys.argv) == 2 and sys.argv[1] in GATES:
        plan(sys.argv[1])
    else:
        sys.exit("usage: ci-plan.py {ci.yml|ui-scenarios.yml|--self-test}")
