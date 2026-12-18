"""Eval agent thẩm định SRS bằng MLflow.

Gọi /dev/review của agent (DEV_ENDPOINTS=1) cho từng ca trong eval/data/gold.jsonl, so verdict từng tiêu chí với nhãn của
người thẩm định, ghi metric (accuracy, recall của "fail", tỷ lệ needs_human) và bảng chi tiết vào MLflow.

gold.jsonl (không đưa vào git: tài liệu thật của khách hàng), mỗi dòng:
  {"case": "ioc", "files": {"srs": "samples/ioc_srs.docx", "urd": "samples/ioc_urd.docx"},
   "labels": {"SRS-A04": "fail", "SRS-A05": "pass", ...}}

Chạy:  cd eval && uv sync && uv run srs-eval --agent http://127.0.0.1:5080
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import httpx
import mlflow
import pandas as pd


def review(agent: str, files: dict[str, str], root: Path) -> dict:
    parts = {k: (Path(v).name, (root / v).read_bytes()) for k, v in files.items()}
    r = httpx.post(f"{agent}/dev/review", files=parts, timeout=600)
    r.raise_for_status()
    return r.json()


def score(rows: list[dict]) -> dict[str, float]:
    df = pd.DataFrame(rows)
    decided = df[df.predicted.isin(["pass", "fail", "na"])]
    gold_fail = df[df.gold == "fail"]
    return {
        "accuracy_decided": float((decided.predicted == decided.gold).mean()) if len(decided) else 0.0,
        "fail_recall": float((gold_fail.predicted == "fail").mean()) if len(gold_fail) else 0.0,
        "false_fail_rate": float(((df.predicted == "fail") & (df.gold == "pass")).mean()),
        "needs_human_rate": float((df.predicted == "needs_human").mean()),
        "citation_valid_rate": float(df.citations_valid.mean()),
    }


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--agent", default="http://127.0.0.1:5080")
    ap.add_argument("--gold", default="data/gold.jsonl")
    ap.add_argument("--experiment", default="srs-review")
    a = ap.parse_args()
    gold = Path(a.gold)
    mlflow.set_experiment(a.experiment)
    with mlflow.start_run():
        rows: list[dict] = []
        for line in gold.read_text(encoding="utf-8").splitlines():
            case = json.loads(line)
            result = review(a.agent, case["files"], gold.parent.parent)
            items = {i["criterionCode"]: i for i in result["items"]}
            for code, label in case["labels"].items():
                item = items.get(code, {})
                ev = item.get("evidence") or []
                rows.append({"case": case["case"], "criterion": code, "gold": label,
                             "predicted": item.get("verdict", "missing"), "confidence": item.get("confidence", 0),
                             "source": item.get("source", ""),
                             "citations_valid": all(e.get("citationValid", False) for e in ev) if ev else True})
        mlflow.log_metrics(score(rows))
        mlflow.log_table(pd.DataFrame(rows), "verdicts.json")


if __name__ == "__main__":
    main()
