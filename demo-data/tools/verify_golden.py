"""Check that every golden evidence quote / utterance actually exists in its source document.

Usage: python tools/verify_golden.py
"""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
docs = json.loads((ROOT / "eval" / "documents.json").read_text(encoding="utf-8"))["documents"]


def load(doc_id):
    meta = docs[doc_id]
    path = ROOT / meta["text"]
    if path.suffix == ".json":
        return {u["id"]: u["text"] for u in json.loads(path.read_text(encoding="utf-8"))["utterances"]}
    return path.read_text(encoding="utf-8")


errors, checked = [], 0


def check(ref, where):
    global checked
    checked += 1
    doc = ref["doc"]
    if doc not in docs:
        errors.append(f"{where}: unknown doc {doc}")
        return
    content = load(doc)
    if "utterance" in ref:
        if not isinstance(content, dict) or ref["utterance"] not in content:
            errors.append(f"{where}: utterance {ref['utterance']} not in {doc}")
    elif ref["quote"] not in content:
        errors.append(f"{where}: quote not found in {doc}: {ref['quote']}")


for doc_id, meta in docs.items():
    for key in ("input", "text", "transcript"):
        if key in meta and not (ROOT / meta[key]).exists():
            errors.append(f"documents.json: missing file {meta[key]}")

qa = json.loads((ROOT / "eval" / "qa_golden.json").read_text(encoding="utf-8"))["questions"]
for q in qa:
    for ev in q.get("evidence", []):
        check(ev, q["id"])
    for bad in q.get("must_not_say", []):
        pass

reqs = json.loads((ROOT / "eval" / "requirements_golden.json").read_text(encoding="utf-8"))
ids = {r["id"] for r in reqs["requirements"]}
for r in reqs["requirements"]:
    for s in r.get("sources", []) + r.get("history", []):
        check(s, r["id"])
    for rel in ("changed_by", "conflicts_with"):
        if r.get(rel) and r[rel] not in ids:
            errors.append(f"{r['id']}: {rel} -> unknown {r[rel]}")
for n in reqs["not_requirements"]:
    check(n, "not_requirements")

det = json.loads((ROOT / "eval" / "detections_golden.json").read_text(encoding="utf-8"))
for c in det["conflicts"] + det["duplicates"]:
    check(c["new_source"], c["id"])
    if c["existing_requirement"] not in ids:
        errors.append(f"{c['id']}: unknown requirement {c['existing_requirement']}")
for inj in det["prompt_injections"]:
    for d in inj["docs"]:
        check({"doc": d, "quote": inj["quote"]}, inj["id"])

counts = {}
for q in qa:
    counts[q["type"]] = counts.get(q["type"], 0) + 1
print(f"questions: {len(qa)} {counts}; requirements: {len(ids)}; references checked: {checked}")
if errors:
    print("FAILED:")
    print("\n".join("  " + e for e in errors))
    sys.exit(1)
print("OK: all evidence found")
