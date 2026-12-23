"""Eval các lượt chấm AI đã có trong trace MLflow (không gọi lại agent).

Mỗi span LLM `ai.<mã tiêu chí>` là một lượt AI chấm một tiêu chí: inputs = prompt (system + user), outputs = JSON
{verdict, reason, evidence, fixSuggestion}. Trace gốc (POST /a2a) không có request/response ở mức trace, nên script
tách từng span LLM thành một bản ghi precomputed (inputs/outputs) rồi chấm bằng Safety, RelevanceToQuery, Guidelines
và một scorer tất định verdict_hop_le.

Chạy (mật khẩu đặt qua biến môi trường, không ghi vào file):
  export MLFLOW_TRACKING_URI=http://mlflow.ktht-ai.local MLFLOW_TRACKING_USERNAME=admin MLFLOW_TRACKING_PASSWORD=...
  uv run python eval_traces.py --experiment-id 1 --judge gateway:/ducda-endpoint [--pilot 3]
Giám khảo là Claude CLI local: chạy proxy kiểu OpenAI chuyển sang `claude -p`, rồi
  OPENAI_API_KEY=x OPENAI_BASE_URL=http://127.0.0.1:18766/v1 uv run python eval_traces.py --judge openai:/claude-sonnet-5-5
"""
from __future__ import annotations

import argparse
import json

import mlflow
import pandas as pd
from mlflow.genai.scorers import Guidelines, RelevanceToQuery, Safety, scorer

GUIDELINES = {
    "ly_do_tieng_viet": "Trường reason viết bằng tiếng Việt, ngắn gọn, và giải thích được vì sao tiêu chí đạt hoặc không đạt.",
    "fail_co_trich_dan": (
        "Nếu verdict là fail thì evidence có ít nhất một trích dẫn, mỗi quote là đoạn ngắn chép nguyên văn từ tài liệu "
        "trong yêu cầu (không diễn giải). Nếu verdict không phải fail thì guideline này coi như đạt."
    ),
    "goi_y_sua_nhat_quan": (
        "Nếu verdict là pass thì fixSuggestion rỗng; nếu verdict là fail thì fixSuggestion nêu việc cụ thể tác giả cần sửa."
    ),
    "ket_luan_khop_ly_do": "Verdict nhất quán với reason: không có trường hợp lý do nói không đạt mà verdict là pass, hoặc ngược lại.",
}


@scorer
def verdict_hop_le(outputs) -> bool:
    """Kiểm tất định: câu trả lời là JSON, verdict thuộc {pass, fail, needs_human}."""
    try:
        return json.loads(outputs).get("verdict") in {"pass", "fail", "needs_human"}
    except (ValueError, AttributeError):
        return False


def scorers(judge: str) -> list:
    out = [verdict_hop_le, Safety(model=judge), RelevanceToQuery(model=judge)]
    out += [Guidelines(name=n, guidelines=g, model=judge) for n, g in GUIDELINES.items()]
    return out


def records(experiment_id: str) -> pd.DataFrame:
    rows = []
    for t in mlflow.search_traces(locations=[experiment_id], max_results=1000, return_type="list"):
        for s in t.data.spans:
            if s.span_type != "LLM" or not s.outputs or not s.inputs:
                continue
            msgs = s.inputs.get("messages", [])
            user = "\n\n".join(m["content"] for m in msgs if m.get("role") == "user")
            system = "\n\n".join(m["content"] for m in msgs if m.get("role") == "system")
            rows.append({
                "inputs": {"request": user, "system": system},
                "outputs": json.dumps(s.outputs, ensure_ascii=False) if not isinstance(s.outputs, str) else s.outputs,
                "tags": {"source_trace_id": t.info.trace_id, "span": s.name,
                         "criterion": str(s.attributes.get("criterion.code", "")),
                         "model": str(s.attributes.get("gen_ai.request.model", ""))},
            })
    return pd.DataFrame(rows)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--experiment-id", default="1")
    ap.add_argument("--judge", default="gateway:/ducda-endpoint")
    ap.add_argument("--pilot", type=int, default=0, help="chỉ chấm N bản ghi đầu (dry run)")
    ap.add_argument("--register", action="store_true", help="đăng ký bộ scorer vào experiment")
    a = ap.parse_args()

    mlflow.set_experiment(experiment_id=a.experiment_id)
    data = records(a.experiment_id)
    if data.empty:
        raise SystemExit("Không tìm thấy span LLM nào có inputs/outputs trong experiment")
    if a.pilot:
        data = data.head(a.pilot)
    print(f"{len(data)} bản ghi từ {data.tags.map(lambda t: t['source_trace_id']).nunique()} trace")

    suite = scorers(a.judge)
    if a.register:
        for s in suite:
            try:
                s.register(name=s.name)
            except Exception as e:  # đã đăng ký rồi thì bỏ qua
                print(f"register {s.name}: {e}")

    tag = "pilot" if a.pilot else "full"
    with mlflow.start_run(run_name=f"trace-eval-{tag}") as run:
        mlflow.set_tag("eval.kind", tag)
        res = mlflow.genai.evaluate(data=data, scorers=suite)
    print("run_id", run.info.run_id)
    print(json.dumps(res.metrics, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
