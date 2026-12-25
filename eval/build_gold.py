"""Chuyển golden set của audit_srs_Electron (manifest.json + expected.json) thành gold.jsonl cho run_eval.py.

Mặc định chỉ lấy bộ đã có confirmed_by, và trong đó chỉ lấy dòng source = "expert". Nhãn "ai_seed" là kết quả AI cũ:
so với nó chỉ đo được độ giống AI cũ, không phải độ đúng. --include-unconfirmed xuất cả nhãn đó ra file riêng để chạy thử.
Nhãn "Cần người kiểm tra" bị bỏ qua vì không phải đáp án.

Chạy:  cd eval && uv run python build_gold.py [thư mục golden, mặc định data/golden] [--include-unconfirmed]
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

VERDICTS = {"Đạt": "pass", "Không đạt": "fail", "N/A": "na"}
UNDECIDED = "Cần người kiểm tra"


def build(folder: Path, include_unconfirmed: bool) -> tuple[dict | None, str]:
    manifest = json.loads((folder / "manifest.json").read_text(encoding="utf-8"))
    expected = json.loads((folder / "expected.json").read_text(encoding="utf-8"))
    if not expected.get("confirmed_by") and not include_unconfirmed:
        return None, "bỏ qua: chưa có chuyên gia xác nhận (confirmed_by trống)"
    labels, undecided, seed = {}, 0, 0
    for v in expected["verdicts"]:
        if v["source"] != "expert" and not include_unconfirmed:
            seed += 1
        elif v["verdict"] == UNDECIDED:
            undecided += 1
        else:
            labels[v["rule_id"]] = VERDICTS[v["verdict"]]  # nhãn lạ thì báo lỗi, không đoán
    files = {k.lower(): p for k, p in manifest["documents"].items()}
    missing = [p for p in files.values() if not (Path(__file__).parent / p).is_file()]  # tương đối: tính từ eval/, như run_eval.py
    if missing:
        raise SystemExit(f"{folder.name}: không thấy tài liệu {missing}")
    note = f"{len(labels)} nhãn, bỏ {undecided} dòng '{UNDECIDED}', {seed} dòng chưa rà"
    if not labels:
        return None, f"bỏ qua: {note}"
    return {"case": folder.name, "files": files, "labels": labels}, note


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("golden", type=Path, nargs="?", default=Path(__file__).parent / "data" / "golden")
    ap.add_argument("--include-unconfirmed", action="store_true")
    a = ap.parse_args()
    folders = sorted(p.parent for p in a.golden.glob("*/expected.json"))
    if not folders:
        raise SystemExit(f"Không có bộ nào trong {a.golden}")
    cases = []
    for folder in folders:
        case, note = build(folder, a.include_unconfirmed)
        print(f"{folder.name}: {note}")
        if case:
            cases.append(case)
    if not cases:
        raise SystemExit("Không có nhãn nào dùng được, không ghi file.")
    out = Path(__file__).parent / "data" / ("gold.unconfirmed.jsonl" if a.include_unconfirmed else "gold.jsonl")
    out.parent.mkdir(exist_ok=True)
    out.write_text("".join(json.dumps(c, ensure_ascii=False) + "\n" for c in cases), encoding="utf-8")
    print(f"Đã ghi {out}")


if __name__ == "__main__":
    main()
