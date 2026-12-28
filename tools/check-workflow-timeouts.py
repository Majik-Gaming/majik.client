#!/usr/bin/env python3
"""Keep workflow jobs and checkout fetches bounded."""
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


def checkout_timeout_errors(name, text):
    # Workflows in this repository use block mappings with two-space indents.
    if not re.search(r'''^[ \t]+(?:-[ \t]+)?uses:[ \t]+['"]?actions/checkout@''', text, re.M | re.I):
        return []
    env = re.search(r"^env:[ \t]*(?:#[^\n]*)?\n((?:[ \t#].*\n|\n)*)", text + "\n", re.M)
    settings = {"GIT_HTTP_LOW_SPEED_LIMIT": "1", "GIT_HTTP_LOW_SPEED_TIME": "60"}
    return [f"{name}: add {key}: '{value}' to workflow-level env"
            for key, value in settings.items()
            if not env or not re.search(
                rf'''^  {key}:[ \t]+(?:'{value}'|"{value}")[ \t]*(?:#.*)?$''', env[1], re.M)]

workflows = pathlib.Path(__file__).resolve().parents[1] / ".github" / "workflows"
errors = []
for path in sorted(workflows.glob("*.y*ml")):
    text = path.read_text(encoding="utf-8")
    errors.extend(timeout_errors(path.name, text))
    errors.extend(checkout_timeout_errors(path.name, text))
if errors:
    sys.exit("\n".join(errors))
