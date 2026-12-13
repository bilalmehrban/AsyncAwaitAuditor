#!/usr/bin/env python3
"""Validate the aspnetcore-async-auditor skill: structure, frontmatter, links, rule IDs, fixtures.

Usage:
  python -I scripts/validate-skill.py [--skill-dir DIR] [--check-links] [--skip-fixtures]

Exit code 0 = all checks passed, 1 = at least one failure.
Stdlib only. --check-links performs live HTTP HEAD/GET requests (network required).
"""
import argparse
import importlib.util
import json
import re
import sys
import urllib.request
from pathlib import Path

REQUIRED_FILES = [
    "SKILL.md", "README.md",
    "references/source-repository-overview.md", "references/async-await-antipatterns.md",
    "references/blocking-and-thread-pool-starvation.md", "references/fire-and-forget.md",
    "references/cancellation-propagation.md", "references/task-coordination.md",
    "references/concurrency-and-synchronization.md", "references/async-resource-management.md",
    "references/async-enumeration.md", "references/aspnetcore-lifecycle.md",
    "references/async-http-and-database-io.md", "references/modern-dotnet-guidance.md", "references/rule-id-map.md", "references/rule-id-map.json",
    "workflows/full-solution-audit.md", "workflows/focused-audit.md",
    "workflows/trace.md", "workflows/cancellation-audit.md", "workflows/concurrency-audit.md",
    "workflows/production-risk-audit.md", "workflows/remediation.md",
    "scripts/scan-antipatterns.py", "scripts/validate-skill.py",
    "tests/test-scenarios.md", "tests/expected-findings.md", "tests/expected-rules.json", "tests/scenario-coverage.json",
]
FRONTMATTER_NAME = re.compile(r"^[a-z0-9]+(-[a-z0-9]+)*$")
MD_LINK = re.compile(r"\[[^\]]*\]\(([^)\s]+)\)")
BARE_PATH = re.compile(r"`((?:references|workflows|scripts|tests)/[A-Za-z0-9_./-]+)`")
URL = re.compile(r"https?://[^\s)>\]\"'`]+")
RULE_ID = re.compile(r"\b(?:BLK|ASY|FF|CAN|CON|POOL|IO|RES|ENU|LIFE)\d{3}\b")
SECOND_PERSON = re.compile(r"\b(you should|you must|you need to|you can)\b", re.IGNORECASE)

failures: list[str] = []
passes = 0


def check(ok: bool, message: str) -> None:
    global passes
    if ok:
        passes += 1
        return
    failures.append(message)
    print(f"FAIL  {message}")


def parse_frontmatter(text: str) -> dict[str, str]:
    match = re.match(r"^---\r?\n(.*?)\r?\n---\r?\n", text, re.DOTALL)
    if not match:
        return {}
    fields: dict[str, str] = {}
    for line in match.group(1).splitlines():
        key, sep, value = line.partition(":")
        if sep and not line.startswith(" "):
            fields[key.strip()] = value.strip().strip('"')
    return fields


def body_of(text: str) -> str:
    return re.sub(r"^---\r?\n.*?\r?\n---\r?\n", "", text, count=1, flags=re.DOTALL)


def check_structure(root: Path) -> None:
    for rel in REQUIRED_FILES:
        path = root / rel
        check(path.is_file() and path.stat().st_size > 16, f"missing or empty required file: {rel}")


def check_skill_md(root: Path) -> None:
    text = (root / "SKILL.md").read_text(encoding="utf-8")
    fm = parse_frontmatter(text)
    check(bool(fm), "SKILL.md: frontmatter missing")
    name = fm.get("name", "")
    check(bool(FRONTMATTER_NAME.match(name)) and len(name) <= 64, f"SKILL.md: bad name '{name}'")
    check(name == root.name, f"SKILL.md: name '{name}' != directory '{root.name}'")
    desc = fm.get("description", "")
    check(0 < len(desc) <= 1024, f"SKILL.md: description length {len(desc)} not in 1..1024")
    check(desc.lower().startswith("this skill should be used"), "SKILL.md: description must be third person")
    check(desc.count('"') >= 6, "SKILL.md: description needs >= 3 quoted trigger phrases")
    check("argument-hint" in fm, "SKILL.md: argument-hint missing")
    body = body_of(text)
    words = len(body.split())
    check(words <= 3000, f"SKILL.md body is {words} words (limit 3000)")
    check("$ARGUMENTS" in body, "SKILL.md: does not use $ARGUMENTS")
    check(not SECOND_PERSON.search(body), "SKILL.md: second-person phrasing found")
    print(f"INFO  SKILL.md body: {words} words")


def local_targets(text: str) -> set[str]:
    found = {t.split("#")[0] for t in MD_LINK.findall(text) if not t.startswith(("http", "mailto:", "#"))}
    found |= {t for t in BARE_PATH.findall(text)}
    return {t for t in found if t and "*" not in t and "<" not in t}


def check_internal_links(root: Path) -> None:
    for md in root.rglob("*.md"):
        if "fixtures" in md.parts:
            continue
        for target in local_targets(md.read_text(encoding="utf-8")):
            resolved = (md.parent / target).resolve()
            ok = resolved.exists() or (root / target).exists()
            check(ok, f"{md.relative_to(root)}: dangling local reference '{target}'")


def load_scanner(root: Path):
    spec = importlib.util.spec_from_file_location("scanner", root / "scripts" / "scan-antipatterns.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules["scanner"] = module
    spec.loader.exec_module(module)
    return module


def check_rule_ids(root: Path, scanner) -> None:
    defined = set(scanner.RULES)
    documented: set[str] = set()
    for md in list((root / "references").glob("*.md")) + list((root / "workflows").glob("*.md")) + [root / "SKILL.md"]:
        documented |= set(RULE_ID.findall(md.read_text(encoding="utf-8")))
    check(not (documented - defined), f"rule IDs documented but not in scanner: {sorted(documented - defined)}")
    undocumented = defined - documented
    check(not undocumented, f"scanner rules never mentioned in references/workflows: {sorted(undocumented)}")


def scan_fixture_cli(root: Path, fixture: Path) -> list[dict]:
    import subprocess
    out = subprocess.run(
        [sys.executable, "-I", str(root / "scripts" / "scan-antipatterns.py"), str(fixture), "--ext", ".txt", "--format", "json"],
        capture_output=True, text=True, check=True)
    return json.loads(out.stdout)["candidates"]


def check_fixtures(root: Path) -> None:
    expectations = json.loads((root / "tests" / "expected-rules.json").read_text(encoding="utf-8"))["fixtures"]
    fixture_dir = root / "tests" / "fixtures"
    on_disk = {p.name for p in fixture_dir.glob("*.cs.txt")}
    check(on_disk == set(expectations), f"fixtures vs expectations mismatch: {sorted(on_disk ^ set(expectations))}")
    for name, exp in sorted(expectations.items()):
        candidates = scan_fixture_cli(root, fixture_dir / name)
        counts: dict[str, int] = {}
        for c in candidates:
            counts[c["rule"]] = counts.get(c["rule"], 0) + 1
        if exp.get("clean"):
            unsafe = [c for c in candidates if "likely_safe" not in c.get("flags", [])]
            check(not unsafe, f"{name}: must be clean but flagged {[(c['rule'], c['line']) for c in unsafe]}")
            continue
        for rule, minimum in exp.get("must_flag", {}).items():
            check(counts.get(rule, 0) >= minimum, f"{name}: expected >= {minimum} {rule}, got {counts.get(rule, 0)}")
        for rule in exp.get("must_not_flag", []):
            check(counts.get(rule, 0) == 0, f"{name}: must not flag {rule}, got {counts.get(rule, 0)}")
        for rule, flag in exp.get("required_flags", {}).items():
            bad = [c["line"] for c in candidates if c["rule"] == rule and flag not in c.get("flags", [])]
            check(not bad, f"{name}: {rule} candidates lacking flag '{flag}' at lines {bad}")
        for rule, fragment in exp.get("note_contains", {}).items():
            texts = [c.get("note", "") + c.get("snippet", "") for c in candidates if c["rule"] == rule]
            check(any(fragment.lower() in t.lower() for t in texts), f"{name}: no {rule} note/snippet containing '{fragment}'")
        print(f"INFO  {name}: {dict(sorted(counts.items()))}")


def check_rule_id_map(root: Path, scanner) -> None:
    mapping = json.loads((root / "references" / "rule-id-map.json").read_text(encoding="utf-8"))
    check(set(mapping) == set(scanner.RULES), f"rule-id-map vs scanner rules differ: {sorted(set(mapping) ^ set(scanner.RULES))}")
    for scanner_id, engine_ids in mapping.items():
        check(bool(engine_ids) and all(re.fullmatch(r"ASYNC\d{3}", e) for e in engine_ids), f"rule-id-map: bad engine IDs for {scanner_id}")
    text = (root / "references" / "rule-id-map.md").read_text(encoding="utf-8")
    check(all(f"`{k}`" in text for k in scanner.RULES), "rule-id-map.md is missing a scanner rule row")
    coverage = json.loads((root / "tests" / "scenario-coverage.json").read_text(encoding="utf-8"))["scenarios"]
    for entry in coverage:
        for skill_rule in entry["skill_rules"]:
            check(set(mapping[skill_rule]) & set(entry["engine_rules"]) or not entry["engine_rules"],
                  f"{entry['id']}: scanner rule {skill_rule} maps to {mapping[skill_rule]}, coverage lists {entry['engine_rules']}")


def check_scenario_coverage(root: Path, scanner) -> None:
    data = json.loads((root / "tests" / "scenario-coverage.json").read_text(encoding="utf-8"))["scenarios"]
    fixture_dir = root / "tests" / "fixtures"
    fired: dict[str, set[str]] = {}
    for path in sorted(fixture_dir.glob("*.cs.txt")):
        fired[path.name.split("_")[0]] = {c["rule"] for c in scan_fixture_cli(root, path)}
    for entry in data:
        sid = entry["id"]
        check(not (set(entry["skill_rules"]) - set(scanner.RULES)), f"{sid}: unknown skill rule in {entry['skill_rules']}")
        check((root / "references" / entry["reference"]).is_file(), f"{sid}: missing reference {entry['reference']}")
        check(entry["detection"] in ("scanner", "guidance"), f"{sid}: bad detection value")
        if entry["detection"] == "scanner":
            check(bool(entry["skill_rules"]) and bool(entry["fixtures"]), f"{sid}: scanner row needs skill_rules and fixtures")
            hits = set().union(*(fired.get(f, set()) for f in entry["fixtures"])) if entry["fixtures"] else set()
            check(bool(hits & set(entry["skill_rules"])), f"{sid}: none of {entry['skill_rules']} fires in fixtures {entry['fixtures']}")
        else:
            check(not entry["skill_rules"], f"{sid}: guidance row must not list scanner rules")
    print(f"INFO  scenario coverage: {len(data)} rows, {sum(e['detection'] == 'scanner' for e in data)} scanner-backed")


def check_urls(root: Path) -> None:
    urls: dict[str, str] = {}
    for md in root.rglob("*.md"):
        for u in URL.findall(md.read_text(encoding="utf-8")):
            urls.setdefault(u.rstrip(".,;:"), str(md.relative_to(root)))
    print(f"INFO  checking {len(urls)} external URLs")
    for url, origin in sorted(urls.items()):
        try:
            req = urllib.request.Request(url.split("#")[0], headers={"User-Agent": "skill-validator/1.0"})
            with urllib.request.urlopen(req, timeout=20) as resp:
                check(resp.status < 400, f"{origin}: {url} -> HTTP {resp.status}")
        except Exception as exc:
            check(False, f"{origin}: {url} -> {exc}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--skill-dir", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--check-links", action="store_true", help="also verify external URLs (network)")
    parser.add_argument("--skip-fixtures", action="store_true")
    args = parser.parse_args()
    root = args.skill_dir.resolve()

    check_structure(root)
    if (root / "SKILL.md").is_file():
        check_skill_md(root)
        check_internal_links(root)
    scanner = load_scanner(root)
    check_rule_ids(root, scanner)
    if not args.skip_fixtures:
        check_fixtures(root)
        check_scenario_coverage(root, scanner)
    check_rule_id_map(root, scanner)
    if args.check_links:
        check_urls(root)

    print(f"\n{passes} checks passed, {len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
