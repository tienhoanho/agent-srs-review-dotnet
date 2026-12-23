"""Eval agent thẩm định SRS bằng MLflow.

Gọi /dev/review của agent (DEV_ENDPOINTS=1) cho từng ca trong eval/data/gold.jsonl, so verdict từng tiêu chí với nhãn của
người thẩm định, ghi metric (accuracy, recall của "fail", tỷ lệ needs_human) và bảng chi tiết vào MLflow.
Lượt chạy là một "Evaluation run": mỗi tiêu chí một dòng, chỉ gồm mã tiêu chí, nhãn và kết luận (không có nội dung tài liệu).

gold.jsonl (không đưa vào git: tài liệu thật của khách hàng), mỗi dòng:
  {"case": "ioc", "files": {"srs": "samples/ioc_srs.docx", "urd": "samples/ioc_urd.docx"},
   "labels": {"SRS-A04": "fail", "SRS-A05": "pass", ...}}

Chạy:  cd eval && uv sync && uv run srs-eval --agent http://127.0.0.1:5080

Mặc định agent chỉ chấm bằng luật. Thêm --ai-model claude-sonnet-5-6 để chấm cả phần AI: agent phải chạy với DEV_REVIEW_AI=1,
nội dung tài liệu được gửi tới model qua Claude CLI của máy chạy agent, và chậm hơn nhiều.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path

# mặc định MLflow ghi nhiều luồng quá, hết kết nối database và rơi mất dòng chi tiết
os.environ.setdefault("MLFLOW_GENAI_EVAL_MAX_WORKERS", "4")

import httpx
import mlflow
import pandas as pd
from mlflow.genai.scorers import scorer


def review(agent: str, files: dict[str, str], root: Path, ai_model: str = "") -> dict:
    parts = {k: (Path(v).name, (root / v).read_bytes()) for k, v in files.items()}
    r = httpx.post(f"{agent}/dev/review", files=parts, data={"ai-model": ai_model} if ai_model else None,
                   timeout=7200 if ai_model else 600)
    if r.is_error:
        raise SystemExit(f"Agent trả {r.status_code}: {r.text[:500]}")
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


@scorer
def khop_nhan(outputs, expectations) -> bool:
    """Kết luận trùng nhãn; agent chưa chốt (needs_human, not_reviewed) tính là không trùng."""
    return outputs["verdict"] == expectations["verdict"]


@scorer
def da_chot(outputs) -> bool:
    return outputs["verdict"] in {"pass", "fail", "na"}


@scorer
def trich_dan_hop_le(outputs) -> bool:
    return outputs["citations_valid"]


def eval_data(rows: list[dict]) -> pd.DataFrame:
    return pd.DataFrame([{
        "inputs": {"case": r["case"], "criterion": r["criterion"]},
        "outputs": {"verdict": r["predicted"], "source": r["source"], "citations_valid": r["citations_valid"]},
        "expectations": {"verdict": r["gold"]},
    } for r in rows])


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--agent", default="http://127.0.0.1:5080")
    ap.add_argument("--gold", default="data/gold.jsonl")
    ap.add_argument("--experiment", default="srs-review")
    ap.add_argument("--ai-model", default="", help="gọi AI bằng model này (gửi nội dung tài liệu tới model); bỏ trống = chỉ luật")
    a = ap.parse_args()
    gold = Path(a.gold)
    mlflow.set_experiment(a.experiment)
    # tên file của build_gold.py --include-unconfirmed: nhãn AI cũ, phải nhìn ra ngay trên MLflow
    unconfirmed = "unconfirmed" in gold.name
    with mlflow.start_run(run_name="gold-eval-unconfirmed" if unconfirmed else "gold-eval"):
        mlflow.set_tag("eval.kind", "gold-unconfirmed" if unconfirmed else "gold")
        mlflow.log_params({"ai_model": a.ai_model or "(chỉ luật)", "gold_file": gold.name})
        rows: list[dict] = []
        calls = failed = 0
        for line in gold.read_text(encoding="utf-8").splitlines():
            case = json.loads(line)
            result = review(a.agent, case["files"], gold.parent.parent, a.ai_model)
            usage = result.get("usage") or {}
            calls += usage.get("calls", 0)
            failed += usage.get("failedCalls", 0)
            items = {i["criterionCode"]: i for i in result["items"]}
            for code, label in case["labels"].items():
                item = items.get(code, {})
                ev = item.get("evidence") or []
                rows.append({"case": case["case"], "criterion": code, "gold": label,
                             "predicted": item.get("verdict", "missing"), "confidence": item.get("confidence", 0),
                             "source": item.get("source", ""),
                             "citations_valid": all(e.get("citationValid", False) for e in ev) if ev else True})
        metrics = {**score(rows), "ai_calls": calls, "ai_failed_calls": failed}
        mlflow.log_metrics(metrics)
        res = mlflow.genai.evaluate(data=eval_data(rows), scorers=[khop_nhan, da_chot, trich_dan_hop_le])
        mlflow.log_table(pd.DataFrame(rows), "verdicts.json")
        print(json.dumps(metrics, indent=2))
        if lost := res.metrics.get("assessment_logging_error_count"):
            raise SystemExit(f"{lost:.0f}/{len(rows)} dòng chi tiết không ghi được lên MLflow; điểm tổng vẫn đúng")
        if a.ai_model and (failed or not calls):
            # AI lỗi thì agent giữ kết luận của luật: điểm không phản ánh phần AI
            raise SystemExit(f"AI không chạy trọn vẹn ({calls} lượt được, {failed} lượt lỗi): không dùng điểm này cho phần AI")


if __name__ == "__main__":
    main()
