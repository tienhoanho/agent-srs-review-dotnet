# Agent thẩm định SRS (.NET 10)

Agent A2A chấm tài liệu Đặc tả yêu cầu phần mềm (SRS, `.docx`) theo **41 tiêu chí** của sheet SRS trong
`Checklist_tham_dinh_URD_SRS_PRD v1.0.xlsx`, đối chiếu URD ↔ SRS, xuất `result.json` theo hợp đồng `agent-a2a/v1`,
báo cáo Markdown, đồ thị truy vết `truy-vet.graph.json` và checklist Excel đã điền cột Kết quả / Vị trí / Yêu cầu chỉnh sửa.

## Luồng 8 bước

1. Nhận lệnh `ar.run.v1` (JSON-RPC `SendMessage`), tải tệp qua URL ký sẵn, kiểm sha256.
2. Tách OOXML bằng `DocumentFormat.OpenXml`: tự dựng số tự động (numbering.xml), bỏ mục lục, nhận tiêu đề gõ sai style, trải bảng gộp ô, đếm hình.
3–4. Luật cho cả 41 tiêu chí (`src/SrsReview.Rules`, mỗi tiêu chí một lớp `[Criterion("SRS-xxx")]`).
5. Tiêu chí nhóm `rule_ai` mà luật chưa kết luận thì hỏi AI (structured output). Trích dẫn của AI được kiểm lại trong toàn văn:
   "Không đạt" không có trích dẫn thật thì hạ thành "Cần người kiểm tra". Độ tin cậy suy từ hạng căn cứ, không lấy số AI tự cho.
6. Đối chiếu URD ↔ SRS: mã xuất hiện nguyên văn (hạng A), khớp tên (hạng B, ngưỡng 0.85), vùng 0.6–0.85 chờ người xác nhận.
7. Dựng `ResultDocument`, findings, báo cáo.
8. Ghi khe đầu ra, gửi callback P3 (milestone, usage).

## Ba cách dùng LLM (card)

| Card | `AGENT_CARD_FILE` | Cách gọi AI |
|---|---|---|
| `agent-srs-review-gw` (SRSGW) | `cards/agent-card-gateway.yaml` | Qua LLM gateway của nền tảng (`vnpt_llm_v1`, run token) |
| `agent-srs-review` (SRSCL) | `cards/agent-card-direct.yaml` | Tự gọi Anthropic API (SDK chính thức) hoặc Claude CLI bằng khoá trong phong bì RSA-OAEP-256+A256GCM |
| `agent-srs-review-rule` (SRSRL) | `cards/agent-card-rule.yaml` | Không dùng AI: tiêu chí cần AI thành "Cần người kiểm tra" |

## Chạy

```bash
dotnet build
dotnet test                                   # 40 test; thêm SRS_SAMPLES_DIR=... để chạy hồi quy trên tài liệu thật
AR_API_KEY=dev DEV_ENDPOINTS=1 dotnet run --project src/SrsReview.Api
curl -F srs=@srs.docx -F urd=@urd.docx http://localhost:5000/dev/review   # chỉ chấm luật, trả result.json; thêm -F ai-model=... để gọi AI (cần DEV_REVIEW_AI=1)
dotnet run --project src/SrsReview.ExtractCli -- srs.docx --headings      # xem cây mục đã tách
```

Khi `DEV_ENDPOINTS=1` (hoặc môi trường Development), hoặc `OPENAPI_ENDPOINTS=1` (chỉ mở tài liệu, không mở `/dev/review`; Helm: `agent.openApi=true`), tài liệu OpenAPI của toàn bộ API (REST + JSON-RPC `/a2a`) có tại
`/openapi/v1.json`, xem bằng giao diện kiểu Swagger tại `/scalar/v1` (`http://localhost:5000/scalar/v1`).

Biến môi trường: `AR_API_KEY`, `AGENT_PUBLIC_URL`, `AGENT_CARD_FILE`, `LLM_GATEWAY_URL`, `AGENT_LLM_PRIVATE_KEY_FILE`,
`AGENT_LLM_KEY_ID`, `AI_TIMEOUT_S` (960), `AI_MAX_OUTPUT_TOKENS` (8192), `AI_MAX_INPUT_CHARS`, `AI_MAX_PARALLEL` (4),
`AI_EFFORT` (high), `OTEL_EXPORTER_OTLP_ENDPOINT` (bật trace gửi MLflow / collector), `DEV_ENDPOINTS=1`,
`DEV_REVIEW_AI=1` (cho `/dev/review` gọi AI bằng đăng nhập Claude CLI của máy chạy agent; endpoint không có khoá nên chỉ bật trên máy cá nhân).

## Cài lên Kubernetes (Helm)

Chart ở `deploy/helm/agent-srs-review`, dùng image `ghcr.io/tienhoanho/agent-srs-review-dotnet`.

```bash
# Card gateway (mặc định)
helm upgrade --install srs-review deploy/helm/agent-srs-review \
  -n srs-review --create-namespace \
  --set secrets.arApiKey='<X-API-Key nền tảng>' \
  --set agent.llmGatewayUrl=http://llm-gateway.llm.svc:8080 \
  --set image.tag=sha-<7 ký tự>

# Card direct (khoá LLM bọc envelope): thêm khoá riêng RSA
  --set agent.cardFile=cards/agent-card-direct.yaml \
  --set-file secrets.agentLlmPrivateKeyPem=./agent-llm-key.pem

# Chỉ luật, không LLM
  --set agent.cardFile=cards/agent-card-rule.yaml
```

- Dùng secret có sẵn: `--set secrets.existingSecret=<tên>`, secret cần khoá `ar-api-key` (và `agent-llm-key.pem` nếu chạy direct).
- Mở ra ngoài: `--set ingress.enabled=true --set ingress.host=srs.example.vn`. Ingress chỉ mở `/.well-known/agent-card.json`, `/health`, `/a2a`.
- Giữ `replicaCount: 1`: task A2A nằm trong bộ nhớ của pod.
- Ghi đè bộ tiêu chí: `--set-file config.criteria=./criteria-srs.yaml`.
- CoreDNS của cluster không resolve được host nội bộ của nền tảng (vd `agent-review.<miền-nội-bộ>`, dùng để tải file đầu vào
  và gửi webhook): thêm ánh xạ tĩnh bằng `hostAliases`, ví dụ
  `--set-json 'hostAliases=[{"ip":"10.171.132.139","hostnames":["agent-review.ktht-ai.local"]}]'`.

## Cấu trúc

```
src/SrsReview.Domain          mô hình tài liệu, kết quả, lỗi, nhận diện bìa / bảng ký / lịch sử, mã yêu cầu
src/SrsReview.Application     use case ReviewSrs, cổng (ports), registry tiêu chí, ma trận truy vết
src/SrsReview.Extraction      đọc .docx (OOXML): numbering, style, field, bảng, hình
src/SrsReview.CrossCheck      đối chiếu URD ↔ SRS
src/SrsReview.Rules           41 luật
src/SrsReview.Ai              hỏi AI + kiểm trích dẫn
src/SrsReview.Reporting       Markdown, graph.json, xlsx (ClosedXML)
src/SrsReview.Infrastructure  object store, push, LLM gateway / Anthropic / Claude CLI, phong bì khoá, YAML
src/SrsReview.Api             Minimal API: /health, /.well-known/agent-card.json, /a2a, /dev/review, /openapi, /scalar
config/                       criteria-srs.yaml (41 tiêu chí + tham số + danh mục pháp lý), bieu-mau-srs.yaml
cards/                        3 agent card
eval/                         eval bằng MLflow (Python, uv)
```

## Lưu ý

- Tài liệu thật của khách hàng (`samples/`, `eval/data/`) không đưa vào git.
- Danh mục pháp lý trong `config/criteria-srs.yaml` cần bộ phận pháp chế rà soát định kỳ.
- `documentCodePattern` (A03) đang để trống vì chưa có quy tắc đặt mã: A03 trả "Cần người kiểm tra".
