#!/usr/bin/env python3
"""Catch jobs that can hold a pull request for hours, as dco did on #386."""
import pathlib
import re
import sys


def timeout_errors(name, text):
    """Check this repository's two-space workflow layout. Fail on an unreadable jobs block."""
    jobs = re.split(r"^jobs:[ \t]*(?:#.*)?$", text, maxsplit=1, flags=re.M)
    if len(jobs) < 2:
        return [f"{name}: no jobs block found"]
    body = re.split(r"^[^\s#]", jobs[1], maxsplit=1, flags=re.M)[0]
    parts = re.split(r"^  ([^\s#].*)$", body, flags=re.M)
    if len(parts) < 3:
        return [f"{name}: no jobs found under jobs:"]
    # A reusable workflow call has no runner of its own. A step's timeout or
    # action is nested deeper and cannot supply either job-level key.
    return [f"{name} job {header.split(':', 1)[0]}: missing timeout-minutes"
            for header, lines in zip(parts[1::2], parts[2::2])
            if not re.search(r"^    (?:timeout-minutes|uses):[ \t]+[^\s#]", lines, re.M)]


workflows = pathlib.Path(__file__).resolve().parents[1] / ".github" / "workflows"
errors = []
for path in sorted(workflows.glob("*.y*ml")):
    errors.extend(timeout_errors(path.name, path.read_text(encoding="utf-8")))
if errors:
    sys.exit("\n".join(errors))
