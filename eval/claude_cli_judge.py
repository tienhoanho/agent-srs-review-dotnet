"""Proxy kiểu OpenAI /v1/chat/completions -> `claude -p` (đăng nhập Claude CLI local) để làm giám khảo MLflow.

Hỗ trợ đủ cho judge của MLflow: messages (system/user/assistant), response_format json_schema. Không hỗ trợ tools.
"""
import http.server
import json
import subprocess
import sys
import tempfile
import time
import uuid

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 18766


def ask(body: dict) -> str:
    msgs = body.get("messages", [])
    system = "\n\n".join(_text(m) for m in msgs if m.get("role") == "system")
    user = "\n\n".join(f"[{m['role']}]\n{_text(m)}" if m.get("role") != "user" else _text(m)
                       for m in msgs if m.get("role") != "system")
    schema = None
    rf = body.get("response_format") or {}
    if rf.get("type") == "json_schema":
        schema = rf["json_schema"].get("schema")
        # prompt của judge MLflow yêu cầu rationale trước result; structured output sinh theo thứ tự schema,
        # để result trước thì model chốt kết luận trước khi lập luận (lật kết quả). Đưa rationale lên đầu.
        props = (schema or {}).get("properties", {})
        if "rationale" in props:
            schema = {**schema, "properties": {"rationale": props["rationale"],
                                               **{k: v for k, v in props.items() if k != "rationale"}}}
    args = ["claude", "-p", "--output-format", "json", "--tools", "", "--strict-mcp-config",
            "--no-session-persistence", "--model", body.get("model", "claude-sonnet-5-5")]
    # luôn đặt system prompt: không thì CLI dùng system prompt mặc định của Claude Code (nhiễu cho giám khảo)
    args += ["--system-prompt", system or "You are an impartial evaluation judge. Follow the user's instructions exactly."]
    if schema:
        args += ["--json-schema", json.dumps(schema)]
    with tempfile.TemporaryDirectory() as cwd:
        p = subprocess.run(args, input=user, capture_output=True, text=True, cwd=cwd, timeout=600)
    res = json.loads(p.stdout)
    if res.get("is_error"):
        raise RuntimeError(str(res.get("result"))[:500])
    if schema and isinstance(res.get("structured_output"), dict):
        return json.dumps(res["structured_output"], ensure_ascii=False)
    return str(res.get("result", ""))


def _text(m: dict) -> str:
    c = m.get("content", "")
    if isinstance(c, list):
        return "\n".join(x.get("text", "") for x in c if isinstance(x, dict))
    return str(c)


class H(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers.get("Content-Length", 0))))
        t0 = time.time()
        try:
            content = ask(body)
            out = {"id": f"chatcmpl-{uuid.uuid4().hex}", "object": "chat.completion", "created": int(t0),
                   "model": body.get("model"),
                   "choices": [{"index": 0, "finish_reason": "stop",
                                "message": {"role": "assistant", "content": content}}],
                   "usage": {"prompt_tokens": 0, "completion_tokens": 0, "total_tokens": 0}}
            code = 200
        except Exception as e:
            out, code = {"error": {"message": str(e), "type": "server_error"}}, 500
        data = json.dumps(out, ensure_ascii=False).encode()
        print(f"{self.path} {code} {time.time() - t0:.1f}s", file=sys.stderr, flush=True)
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *a):
        pass


http.server.ThreadingHTTPServer(("127.0.0.1", PORT), H).serve_forever()
