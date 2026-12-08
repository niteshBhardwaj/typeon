"""Reconcile the manual TASK-50 findings with the inventory and host assignments."""

import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re

PLAN = Path(__file__).resolve().parent
ROOT = PLAN.parent.parent
EVIDENCE = ROOT / "evidence"
FINDINGS = EVIDENCE / "TASK-50-feature-findings.md"
REFERENCE_SCOPE = "TASK-50-reference-scope.md"
STATES = {"current", "retained", "limited", "failed", "blocked", "unsupported"}
HOST_BLOCKERS = {
    "IA": ("The retained iA Writer probe lacks the Windows editor and an isolated account.", "TASK-17-ia-writer.txt"),
    "TM": ("Teams retained separate unsent drafts and native Undo, but TypeOn could not access either tested composer. Other fields remain unverified.", "TASK-17-messaging/teams-test.md"),
    "DC": ("The retained Discord probe lacks an isolated session.", "TASK-17-discord.txt"),
    "WA": ("Two WhatsApp drafts stayed separate. UI Automation returned a pane without focus or editable text patterns in both chats.", "TASK-17-shortcut-retest/whatsapp.md"),
}
SKIPPED = {
    "OC": ("Classic Outlook is outside the current release scope. The retained compose run was blocked by its license.", "TASK-12-classic-outlook.txt"),
    "ON": ("New Outlook is outside the current release scope. No isolated live certification run was recorded.", "TASK-13-new-outlook.md"),
}


def read(path):
    return path.read_text(encoding="utf-8-sig")


def columns(line):
    return [cell.strip() for cell in line.strip().strip("|").split("|")]


def add_unique(target, key, value):
    if key in target:
        raise ValueError(f"Duplicate row or assignment {key}")
    target[key] = value


def inventory():
    features = {}
    pattern = r"^- \[[ xX]\].*?\*\*([A-Z]\d{2}) · (.+?)\*\* — \*\*(Covered|Partial|Missing)\*\*\. (.+)$"
    for key, name, design, acceptance in re.findall(pattern, read(PLAN / "07-feature-inventory.md"), re.M):
        add_unique(features, key, {"name": name, "design": design, "acceptance": acceptance})
    return features


def test_matrix():
    surfaces, checks = {}, {}
    hosts = []
    for line in read(PLAN / "08-windows-test-matrix.md").splitlines():
        if re.match(r"^\| [A-Z]{2,3} \|", line):
            key, name, scope = columns(line)
            add_unique(surfaces, key, {"name": name, "scope": scope})
        elif line.startswith("| Feature |"):
            hosts = columns(line)[1:]
            if len(hosts) != len(set(hosts)) or not set(hosts) <= surfaces.keys():
                raise ValueError(f"Invalid matrix header {line}")
        elif match := re.match(r"^\| \[([A-Z]\d{2})\]", line):
            feature = match[1]
            for host, assignment in zip(hosts, columns(line)[1:], strict=True):
                if assignment == "—":
                    continue
                if assignment not in {"T", "P", "N"}:
                    raise ValueError(f"Unknown assignment {feature}/{host}: {assignment}")
                add_unique(checks.setdefault(feature, {}), host, assignment)
    return surfaces, checks


def link_path(link, base):
    path = (base / link.partition("#")[0]).resolve()
    if not path.is_relative_to(ROOT) or not path.is_file():
        raise ValueError(f"Missing or non-repository evidence link {link}")
    return path.relative_to(ROOT).as_posix()


def findings(checks):
    reviewed = {}
    for line in read(FINDINGS).splitlines():
        if not re.match(r"^\| [A-Z]\d{2} \|", line):
            continue
        feature, ratings, links, gap = columns(line)
        if feature not in checks or not gap:
            raise ValueError(f"Invalid finding {line}")
        assigned = checks[feature]
        evidence = [link_path(link, EVIDENCE) for link in re.findall(r"\]\(([^)]+)\)", links)]
        if not evidence:
            raise ValueError(f"No evidence references for {feature}")
        states = {}
        for group in ratings.split(",") if ratings else []:
            state, *hosts = group.split()
            if state not in STATES or not hosts:
                raise ValueError(f"Invalid rating {feature}: {group}")
            all_hosts = hosts == ["*"]
            hosts = list(assigned) if all_hosts else hosts
            for host in hosts:
                if host not in assigned or (host in SKIPPED and not all_hosts):
                    raise ValueError(f"Rating outside this audit's scope: {feature}/{host}")
                add_unique(states, host, state)
        add_unique(reviewed, feature, {"states": states, "evidence": evidence, "remaining": gap})
    return reviewed


def workflow():
    progress = json.loads(read(PLAN / ".workflow/progress.json"))["Tasks"]
    tasks, owners = {}, {}
    for line in read(PLAN / "09-execution-workflow.md").splitlines():
        if not line.startswith("| TASK-"):
            continue
        key, title, dependencies, owner, _, features, _, _ = columns(line)
        requires = dependencies.split() if dependencies != "-" else []
        if not set(requires) <= tasks.keys():
            raise ValueError(f"Invalid prerequisite for {key}")
        stored = progress.get(key, {})
        state = stored.get("Status") or ("Ready" if all(tasks[dep]["state"] == "Done" for dep in requires) else "Waiting")
        row = {"title": title, "owner": owner, "state": state, "requires": requires}
        if "Reason" in stored:
            row["reason"] = stored["Reason"]
        if "Evidence" in stored:
            path = Path(stored["Evidence"]).resolve()
            row["evidence"] = path.relative_to(ROOT).as_posix() if path.is_relative_to(ROOT) else path.name
            if not path.is_relative_to(ROOT) or not path.is_file():
                row["receiptCheck"] = "missing"
            else:
                actual = sha256(path.read_bytes()).hexdigest()
                row["receiptCheck"] = "matched" if actual.upper() == stored.get("SHA256") else "changed"
        add_unique(tasks, key, row)
        for feature in features.split():
            if feature != "-":
                owners.setdefault(feature, []).append(key)
    return tasks, owners


def rate_surface(host, assignment, recorded):
    if host in SKIPPED:
        reason, source = SKIPPED[host]
        return {"status": "skipped", "note": reason, "evidence": [link_path(source, EVIDENCE)]}
    if recorded:
        return {"status": recorded}
    if host in HOST_BLOCKERS and assignment != "N":
        reason, source = HOST_BLOCKERS[host]
        return {"status": "blocked", "note": reason, "evidence": [link_path(source, EVIDENCE)]}
    return {"status": "unverified"}


def build_audit(date):
    features = inventory()
    surfaces, checks = test_matrix()
    reviewed = findings(checks)
    tasks, owners = workflow()
    if not features.keys() == checks.keys() == reviewed.keys() == owners.keys():
        raise ValueError("Inventory, matrix, findings and task ownership must contain the same feature IDs.")
    sizes = (len(features), len(surfaces), sum(map(len, checks.values())), len(tasks))
    if sizes != (76, 20, 676, 50):
        raise ValueError(f"The audited baseline changed: {sizes}")

    reference_evidence = link_path(REFERENCE_SCOPE, EVIDENCE)
    status_counts, assignment_counts, evidence_files = Counter(), Counter(), {reference_evidence}
    for key, definition in features.items():
        result = reviewed[key]
        definition.update(ownerTasks=owners[key], evidence=result["evidence"], remaining=result["remaining"], cells={})
        evidence_files.update(result["evidence"])
        for surface, assignment in checks[key].items():
            cell = rate_surface(surface, assignment, result["states"].get(surface))
            evidence_files.update(cell.get("evidence", []))
            status_counts[cell["status"]] += 1
            assignment_counts[assignment] += 1
            counts = surfaces[surface].setdefault("results", {})
            counts[cell["status"]] = counts.get(cell["status"], 0) + 1
            definition["cells"][surface] = {"assignment": assignment, **cell}
    hashes = {name: sha256((ROOT / name).read_bytes()).hexdigest() for name in sorted(evidence_files)}
    return {
        "auditDate": date,
        "workflowStatus": tasks["TASK-50"]["state"],
        "releaseScope": {
            "excludedHosts": ["Classic Outlook", "New Outlook", "Outlook on the web"],
            "excludedChecks": ["Enterprise sign-in and managed Windows deployment or policy delivery",
                               "Managed Word sensitivity-label qualification"],
            "deferredChecks": ["Knowledge Share in Word native Read Mode",
                               "Trusted publisher signing, signed update path and signed-candidate verification"],
        },
        "referenceComparison": {"matchedCells": 0, "status": "unverified", "evidence": reference_evidence,
                                "scope": "The audit records TypeOn evidence and vendor documentation. An eligible reference session was unavailable."},
        "totals": {"features": sizes[0], "surfaces": sizes[1], "assignedChecks": sizes[2], "tasks": sizes[3],
                   "assignments": dict(sorted(assignment_counts.items())),
                   "cellResults": dict(sorted(status_counts.items())),
                   "taskStates": dict(sorted(Counter(task["state"] for task in tasks.values()).items())),
                   "workflowReceiptChecks": dict(sorted(Counter(task["receiptCheck"] for task in tasks.values()
                                                                if "receiptCheck" in task).items()))},
        "surfaces": surfaces,
        "features": features,
        "workflow": tasks,
        "evidenceSha256": hashes,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--date", required=True, help="Local audit date in YYYY-MM-DD format")
    parser.add_argument("--output", type=Path, default=EVIDENCE / "TASK-50-matrix.json")
    args = parser.parse_args()
    report = build_audit(args.date)
    args.output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps({**report["totals"], "referenceMatched": report["referenceComparison"]["matchedCells"],
                      "workflowStatus": report["workflowStatus"]}, indent=2))


if __name__ == "__main__":
    main()
