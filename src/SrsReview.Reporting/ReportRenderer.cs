using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Reporting;

/// <summary>Bước 7: báo cáo Markdown, đồ thị truy vết (graph.json) và checklist Excel điền cột G/H/I.</summary>
public sealed class ReportRenderer : IReportRenderer
{
    public static string VerdictLabel(Verdict v) => v switch
    {
        Verdict.Pass => "Đạt",
        Verdict.Fail => "Không đạt",
        Verdict.Na => "N/A",
        Verdict.NeedsHuman => "Cần người kiểm tra",
        Verdict.NotReviewed => "Chưa thẩm định (thiếu đầu vào)",
        _ => "Chưa chấm",
    };

    public string Markdown(ReviewContext context, ResultDocument result)
    {
        var sb = new StringBuilder();
        var defs = context.Criteria.Items.ToDictionary(d => d.Code);
        sb.AppendLine($"# Kết quả thẩm định SRS: {context.Srs.FileName}");
        sb.AppendLine();
        var counts = result.Items.GroupBy(i => i.Verdict).ToDictionary(g => g.Key, g => g.Count());
        int N(Verdict v) => counts.GetValueOrDefault(v);
        var red = result.Items.Count(i => i.RedLight);
        sb.AppendLine($"Bộ tiêu chí {context.Criteria.SetId} v{context.Criteria.Version}, agent {context.AgentVersion}.");
        sb.AppendLine();
        sb.AppendLine($"| Đạt | Không đạt | Cần người kiểm tra | N/A | Chưa thẩm định | Đèn đỏ (Không đạt mức Chính) |");
        sb.AppendLine("|---|---|---|---|---|---|");
        sb.AppendLine($"| {N(Verdict.Pass)} | {N(Verdict.Fail)} | {N(Verdict.NeedsHuman)} | {N(Verdict.Na)} | {N(Verdict.NotReviewed)} | {red} |");
        sb.AppendLine();
        if (context.Trace is { } t)
        {
            sb.AppendLine($"Truy vết URD ↔ SRS: {t.UrdRequirements.Count} yêu cầu URD, {t.Links.Count} khớp, {t.Pending.Count} chờ xác nhận.");
            sb.AppendLine();
        }

        foreach (var section in result.Items.GroupBy(i => defs.TryGetValue(i.CriterionCode, out var d) ? d.Section : ""))
        {
            sb.AppendLine($"## {section.Key}");
            sb.AppendLine();
            foreach (var i in section)
            {
                var title = defs.TryGetValue(i.CriterionCode, out var d) ? d.Title : "";
                sb.AppendLine($"### {i.CriterionCode} · {VerdictLabel(i.Verdict)}{(i.RedLight ? " · đèn đỏ" : "")}");
                sb.AppendLine();
                sb.AppendLine($"_{Escape(title)}_");
                sb.AppendLine();
                sb.AppendLine($"{Escape(i.Reason)} (nguồn: {i.Source.ToString().ToLowerInvariant()}, độ tin cậy {i.Confidence:0.00})");
                sb.AppendLine();
                foreach (var e in i.Evidence.Take(5))
                {
                    sb.AppendLine($"- {Escape(e.Location)}: \"{Escape(ResultAssembler.Clip(e.Quote, 300))}\"{(e.CitationValid ? "" : " (trích dẫn không khớp tài liệu)")}");
                }

                if (i.FixSuggestion is { Length: > 0 } fix)
                {
                    sb.AppendLine();
                    sb.AppendLine($"**Cần sửa:** {Escape(fix)}");
                }

                sb.AppendLine();
            }
        }

        if (result.Findings.Count > 0)
        {
            sb.AppendLine("## Danh sách phát hiện");
            sb.AppendLine();
            sb.AppendLine("| Tiêu chí | Mức | Phát hiện | Vị trí |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var f in result.Findings.Take(300))
            {
                sb.AppendLine($"| {f.ItemCode} | {f.Level.ToString().ToLowerInvariant()} | {Cell(f.Title)} | {Cell(f.Evidence.Location)} |");
            }
        }

        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\r", "").Replace("\n", " ");

    private static string Cell(string s) => Escape(s).Replace("|", "\\|");

    /// <summary>Đồ thị truy vết dạng nodes/edges: cạnh EXTRACTED (khớp mã) hoặc INFERRED (khớp tên, chờ xác nhận).</summary>
    public byte[] TraceGraphJson(ReviewContext context)
    {
        var nodes = new JsonArray();
        var edges = new JsonArray();
        var t = context.Trace;
        if (t is not null)
        {
            foreach (var (r, doc) in t.UrdRequirements.Select(r => (r, "urd")).Concat(t.SrsRequirements.Select(r => (r, "srs"))))
            {
                nodes.Add(new JsonObject
                {
                    ["id"] = $"{doc}:{r.Key}",
                    ["label"] = r.Code.Length > 0 ? $"{r.Code} {r.Name}" : r.Name,
                    ["doc"] = doc,
                    ["kind"] = r.Kind.ToString().ToLowerInvariant(),
                    ["location"] = r.Location,
                });
            }

            foreach (var (l, status) in t.Links.Select(l => (l, "matched")).Concat(t.Pending.Select(l => (l, "matched_pending"))))
            {
                edges.Add(new JsonObject
                {
                    ["source"] = $"urd:{l.Urd.Key}",
                    ["target"] = $"srs:{l.Srs.Key}",
                    ["relation"] = "specified_by",
                    ["confidence"] = l.Method == MatchMethod.ExactCode ? "EXTRACTED" : "INFERRED",
                    ["method"] = l.Method.ToString().ToLowerInvariant(),
                    ["score"] = l.Score,
                    ["grade"] = l.Grade.ToString(),
                    ["status"] = status,
                });
            }
        }

        var graph = new JsonObject
        {
            ["schema"] = "srs-trace-graph/v1",
            ["srs"] = context.Srs.FileName,
            ["urd"] = context.Urd?.FileName,
            ["nodes"] = nodes,
            ["edges"] = edges,
        };
        return JsonSerializer.SerializeToUtf8Bytes(graph, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>
    /// Checklist Excel: có tệp mẫu (sheet SRS, mã ở cột B) thì điền cột G/H/I theo mã; không có thì tạo sổ mới cùng bố cục.
    /// </summary>
    public byte[] ChecklistXlsx(ReviewContext context, ResultDocument result, byte[]? template)
    {
        using var wb = Open(template) ?? NewWorkbook(context);
        var ws = wb.Worksheets.FirstOrDefault(w => w.Name.Trim().Equals("SRS", StringComparison.OrdinalIgnoreCase)) ?? wb.Worksheet(1);
        var byCode = result.Items.ToDictionary(i => i.CriterionCode);
        foreach (var row in ws.RowsUsed())
        {
            var code = row.Cell("B").GetString().Trim();
            if (!byCode.TryGetValue(code, out var item))
            {
                continue;
            }

            row.Cell("G").Value = item.Verdict switch
            {
                Verdict.Pass => "Đạt",
                Verdict.Fail => "Không đạt",
                Verdict.Na => "N/A",
                _ => VerdictLabel(item.Verdict),
            };
            row.Cell("H").Value = ResultAssembler.Clip(string.Join("\n", item.Evidence.Take(5).Select(e => $"{e.Location}: {ResultAssembler.Clip(e.Quote, 200)}")), 32000);
            var note = item.Verdict == Verdict.Na ? $"Lý do N/A: {item.Reason}" : item.Reason;
            if (item.FixSuggestion is { Length: > 0 } fix)
            {
                note += $"\nCần sửa: {fix}";
            }

            row.Cell("I").Value = ResultAssembler.Clip(note, 32000);
            if (item.RedLight)
            {
                row.Cell("G").Style.Font.FontColor = XLColor.Red;
                row.Cell("G").Style.Font.Bold = true;
            }
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Mở tệp checklist người chạy tải lên; hỏng hoặc không phải .xlsx thì dùng sổ mới thay vì làm hỏng lượt chạy.</summary>
    private static XLWorkbook? Open(byte[]? template)
    {
        if (template is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            return new XLWorkbook(new MemoryStream(template));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static XLWorkbook NewWorkbook(ReviewContext context)
    {
        var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("SRS");
        ws.Cell(1, 1).Value = "CHECKLIST THẨM ĐỊNH TÀI LIỆU ĐẶC TẢ YÊU CẦU PHẦN MỀM (SRS)";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] header = ["STT", "Mã", "Nội dung kiểm tra", "Hướng dẫn kiểm tra", "Mức độ", "Áp dụng", "Kết quả", "Vị trí / bằng chứng", "Yêu cầu chỉnh sửa / ghi chú"];
        for (var i = 0; i < header.Length; i++)
        {
            ws.Cell(4, i + 1).Value = header[i];
            ws.Cell(4, i + 1).Style.Font.Bold = true;
        }

        var r = 5;
        var n = 0;
        foreach (var g in context.Criteria.Items.GroupBy(d => d.Section))
        {
            ws.Cell(r, 1).Value = g.Key;
            ws.Cell(r, 1).Style.Font.Bold = true;
            r++;
            foreach (var d in g)
            {
                ws.Cell(r, 1).Value = ++n;
                ws.Cell(r, 2).Value = d.Code;
                ws.Cell(r, 3).Value = d.Title;
                ws.Cell(r, 4).Value = d.Guidance;
                ws.Cell(r, 5).Value = d.Severity == Severity.Major ? "Chính" : "Phụ";
                ws.Cell(r, 6).Value = d.Applies == Applicability.Upgrade ? "Nâng cấp" : "Tất cả";
                r++;
            }
        }

        ws.Column(3).Width = 60;
        ws.Column(4).Width = 40;
        ws.Columns(7, 9).Width = 50;
        ws.Columns(3, 9).Style.Alignment.WrapText = true;
        return wb;
    }
}
