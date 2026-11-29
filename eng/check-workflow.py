#!/usr/bin/env python3
"""Validate .woodpecker/validate.yaml without contacting a server.

The workflow is authored locally and only the owner activates it remotely, so this checker is
the gate that catches a broken graph before anyone registers the repository. It verifies:

  1. the file parses and declares only the approved events;
  2. the required labels (platform, backend, zone) are present;
  3. every step uses the product's pinned image with pull:false and installs no toolchain;
  4. depends_on targets exist and the step graph is acyclic;
  5. step names are unique and the required steps invoke the required scripts;
  6. only repository-scoped read-only feed credentials are referenced — never registry writes,
     release publishing, signing, deployment or the Docker socket.

A small indentation-based reader is used deliberately: the pinned CI image carries no YAML
library, and this file is machine-authored and strictly structured.

Usage: eng/check-workflow.py [path-to-validate.yaml]
"""
import re
import sys
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

ROOT = Path(__file__).resolve().parents[1]

DEFAULT_WORKFLOW = ROOT / ".woodpecker/validate.yaml"

EXPECTED_EVENTS = ["cron", "manual"]

EXPECTED_LABELS = {"platform": "linux/amd64", "backend": "docker", "zone": "local-checks"}

IMAGE = "heretical-beaver-damloader-ci:0.1.0"

REQUIRED_STEPS = {
    "verify": ["eng/verify.sh"],
    "build-executables": ["eng/publish.sh"],
}

REQUIRED_EDGES = {"build-executables": ["verify"]}

FORBIDDEN_PATTERNS = [
    (r"/var/run/docker\.sock|docker\b.*\bsocket\b", "Docker socket access"),
    (r"repo_(secrets|plugins)", "repository-wide secrets or plugins"),
    (r"registry login|registry push|docker push|nuget push|dotnet nuget", "registry or package publishing"),
    (r"release (create|upload|publish)|create a release|upload.*release", "release publishing"),
    (r"signtool|gpg --|signing key|code[- ]signing", "signing"),
    (r"\bdeploy(ment)?\b", "deployment"),
    (r"apt-get|apk add|dnf install|install-prerequisites|pip install|nuget install", "toolchain installation during steps"),
]


# ----------------------------------------------------------------------
# Minimal YAML reader: mappings, block sequences, flow sequences, scalars.
# ----------------------------------------------------------------------
def _scalar(text: str) -> Any:
    text = text.strip()

    if text.startswith("[") and text.endswith("]"):
        inner = text[1:-1].strip()

        if not inner:
            return []

        return [_scalar(item) for item in inner.split(",")]

    stripped = text.strip("\"'")

    if stripped != text:
        return stripped

    if stripped.lower() in ("true", "false"):
        return stripped.lower() == "true"

    return stripped


def _lines(text: str) -> List[Tuple[int, str]]:
    result: List[Tuple[int, str]] = []

    for raw in text.splitlines():
        if not raw.strip() or raw.lstrip().startswith("#"):
            continue

        indent = len(raw) - len(raw.lstrip(" "))

        result.append((indent, raw.strip()))

    return result


class Reader:
    def __init__(self, lines: List[Tuple[int, str]]) -> None:
        self.lines = lines

        self.index = 0

    def peek(self) -> Optional[Tuple[int, str]]:
        return self.lines[self.index] if self.index < len(self.lines) else None

    def parse_block(self, indent: int) -> Any:
        head = self.peek()

        if head is None or head[0] < indent:
            return None

        if head[1].startswith("- "):
            return self.parse_sequence(head[0])

        return self.parse_mapping(head[0])

    def parse_sequence(self, indent: int) -> List[Any]:
        items: List[Any] = []

        while True:
            head = self.peek()

            if head is None or head[0] != indent or not head[1].startswith("- "):
                return items

            self.index += 1

            items.append(_scalar(head[1][2:]))

    def parse_mapping(self, indent: int) -> Dict[str, Any]:
        mapping: Dict[str, Any] = {}

        while True:
            head = self.peek()

            if head is None or head[0] != indent or head[1].startswith("- "):
                return mapping

            key, separator, value = head[1].partition(":")

            if not separator:
                raise ValueError(f"expected 'key: value' at column {indent}: {head[1]!r}")

            self.index += 1

            key = key.strip()

            value = value.strip()

            if value:
                mapping[key] = _scalar(value)

                continue

            nested = self.peek()

            if nested is not None and nested[0] > indent:
                mapping[key] = self.parse_block(nested[0])

                continue

            # A key with no value and no nested block, for example a bare `depends_on:`.
            mapping[key] = None


def parse_workflow(text: str) -> Dict[str, Any]:
    reader = Reader(_lines(text))

    document = reader.parse_mapping(0)

    if not isinstance(document, dict):
        raise ValueError("the workflow root must be a mapping")

    return document


# ----------------------------------------------------------------------
# Checks.
# ----------------------------------------------------------------------
def main() -> int:
    path = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_WORKFLOW

    errors: List[str] = []

    if not path.is_file():
        print(f"workflow not found: {path}", file=sys.stderr)

        return 1

    text = path.read_text(encoding="utf-8")

    try:
        document = parse_workflow(text)
    except ValueError as ex:
        print(f"workflow does not parse: {ex}", file=sys.stderr)

        return 1

    # 1. Events.
    when = document.get("when")

    events: List[Any] = []

    if isinstance(when, dict):
        declared = when.get("event")

        events = declared if isinstance(declared, list) else [declared]

    if sorted({str(event) for event in events}) != EXPECTED_EVENTS:
        errors.append(f"workflow events are {sorted({str(e) for e in events})}, expected {EXPECTED_EVENTS}")

    # 2. Labels.
    labels = document.get("labels")

    if not isinstance(labels, dict):
        errors.append("the workflow declares no labels mapping")

        labels = {}

    for key, expected in EXPECTED_LABELS.items():
        actual = str(labels.get(key, ""))

        if actual != expected:
            errors.append(f"label {key} is {actual or 'missing'}, expected {expected}")

    # 3/4/5. Steps.
    steps = document.get("steps")

    if not isinstance(steps, dict) or not steps:
        errors.append("the workflow declares no steps")

        steps = {}

    for name, step in steps.items():
        if not isinstance(step, dict):
            errors.append(f"step {name!r} is not a mapping")

            continue

        image = str(step.get("image", ""))

        if image != IMAGE:
            errors.append(f"{name}: image {image or 'missing'} is not the pinned {IMAGE}")

        if step.get("pull") is not False:
            errors.append(f"{name}: pull must be false so the pinned image is never re-pulled")

        commands = step.get("commands")

        joined = " ".join(str(item) for item in (commands if isinstance(commands, list) else []))

        if not joined.strip():
            errors.append(f"{name}: declares no commands")

        for pattern, description in FORBIDDEN_PATTERNS:
            for match in re.finditer(pattern, joined, re.IGNORECASE):
                errors.append(f"{name}: {description} is not permitted ({match.group(0)!r})")

        required_scripts = REQUIRED_STEPS.get(name)

        if required_scripts is not None:
            for script in required_scripts:
                if script not in joined:
                    errors.append(f"{name} must invoke {script}; found {joined!r}")

    for name in REQUIRED_STEPS:
        if name not in steps:
            errors.append(f"required step {name!r} is missing")

    names = list(steps)

    # depends_on validity and acyclicity.
    edges: Dict[str, List[str]] = {}

    for name, step in steps.items():
        dependencies = (step or {}).get("depends_on") if isinstance(step, dict) else None

        if dependencies is None:
            edges[name] = []

            continue

        if not isinstance(dependencies, list):
            dependencies = [dependencies]

        resolved = [str(item) for item in dependencies]

        edges[name] = resolved

        for dependency in resolved:
            if dependency not in steps:
                errors.append(f"{name}: depends_on references unknown step {dependency!r}")

    for name, required in REQUIRED_EDGES.items():
        if name not in edges:
            continue

        for dependency in required:
            if dependency not in edges[name]:
                errors.append(f"{name} must depend on {dependency}; found {edges[name]}")

    visiting: List[str] = []

    visited = set()

    def visit(node: str) -> None:
        if node in visiting:
            errors.append(f"dependency cycle: {' -> '.join(visiting + [node])}")

            return

        if node in visited:
            return

        visiting.append(node)

        for dependency in edges.get(node, []):
            if dependency in edges:
                visit(dependency)

        visiting.pop()

        visited.add(node)

    for node in edges:
        visit(node)

    # 6. Every injected secret must be a read-only package-feed credential.
    for match in re.finditer(r"from_secret:\s*([A-Za-z0-9_]+)", text):
        entry = match.group(1)

        if "NUGET" not in entry.upper() and "FEED" not in entry.upper():
            errors.append(f"secret {entry!r} is not a package-feed credential")

    for match in re.finditer(r"^\s*secrets:\s*\[([^\]]*)\]", text, re.MULTILINE):
        for entry in [item.strip().strip("\"'") for item in match.group(1).split(",") if item.strip()]:
            if "NUGET" not in entry.upper() and "FEED" not in entry.upper():
                errors.append(f"secret {entry!r} is not a package-feed credential")

    if re.search(r"^\s*secrets:\s*$", text, re.MULTILINE):
        for name, step in steps.items():
            if isinstance(step, dict) and step.get("secrets") is not None:
                for entry in step["secrets"] if isinstance(step["secrets"], list) else [step["secrets"]]:
                    if "NUGET" not in str(entry).upper() and "FEED" not in str(entry).upper():
                        errors.append(f"{name}: secret {entry!r} is not a package-feed credential")

    if errors:
        print("Workflow check failed:", file=sys.stderr)

        for error in errors:
            print("  - " + error, file=sys.stderr)

        return 1

    print(f"Workflow OK: {len(names)} steps ({', '.join(names)}), acyclic, pinned {IMAGE}, read-only scope")

    return 0


if __name__ == "__main__":
    sys.exit(main())
