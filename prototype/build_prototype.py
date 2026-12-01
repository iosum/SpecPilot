"""Build prototype/index.html by embedding the demo dataset into template.html.

Usage: python prototype/build_prototype.py
"""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent
DATA_DIR = ROOT.parent / "demo-data"


def read_json(rel):
    return json.loads((DATA_DIR / rel).read_text(encoding="utf-8"))


def main() -> None:
    docs = read_json("eval/documents.json")
    documents = docs["documents"]
    texts = {k: (DATA_DIR / v["text"]).read_text(encoding="utf-8")
             for k, v in documents.items() if not v["text"].endswith(".json")}
    rel = lambda p: "../demo-data/" + p
    data = {
        "documents": documents,
        "texts": texts,
        "transcript": read_json("source/M05_transcript_golden.json")["segments"],
        "requirements": read_json("eval/requirements_golden.json")["requirements"],
        "detections": read_json("eval/detections_golden.json"),
        "questions": read_json("eval/qa_golden.json")["questions"],
        "media": {
            "W01": rel(documents["W01"]["input"]),
            "M04pdf": rel(documents["M04"]["input"]),
            "M04img": rel("source/M04_scan_preview.jpg"),
            "M05": rel(documents["M05"]["input"]),
        },
    }
    payload = json.dumps(data, ensure_ascii=False).replace("</", "<\\/")
    template = (ROOT / "template.html").read_text(encoding="utf-8")
    if "/*__DATA__*/null" not in template:
        raise SystemExit("placeholder not found in template.html")
    (ROOT / "index.html").write_text(template.replace("/*__DATA__*/null", payload), encoding="utf-8")
    print(f"wrote index.html ({len(payload):,} bytes of data)")


if __name__ == "__main__":
    main()
