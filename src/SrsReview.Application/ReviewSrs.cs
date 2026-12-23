using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Application;

public sealed record Outcome(bool Ok, IReadOnlyList<string> Slots, ErrorDocument? Error = null);

/// <summary>Đầu vào khai trong card: khoá → nhãn.</summary>
public static class Inputs
{
    public const string Srs = "srs";
    public const string Urd = "urd";
    public const string Prd = "prd";
    public const string SrsPrevious = "srs-truoc";
    public const string Template = "bieu-mau";
    public const string Checklist = "checklist";
}

public static class Telemetry
{
    /// <summary>Hằng số: đọc không kích hoạt khởi tạo tĩnh (listener được gọi ngược ngay trong lúc tạo Source).</summary>
    public const string SourceName = "SrsReview";

    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>Ghi prompt (đã che) và câu trả lời AI vào span (mlflow.spanInputs/Outputs). Mặc định tắt: tài liệu SRS đi theo trace.</summary>
    public static bool RecordPrompts { get; set; }

    /// <summary>
    /// Span criterion.*: luôn ghi kết luận và lý do của luật (mlflow.spanOutputs) để xem trên MLflow;
    /// trích dẫn tài liệu và đoạn gửi AI chỉ ghi khi <see cref="RecordPrompts"/>.
    /// </summary>
    public static void TagRule(Activity a, CriterionDefinition def, RuleOutcome o)
    {
        var verdict = o.Verdict?.ToString() ?? "ask_ai";
        a.SetTag("mlflow.spanType", "TOOL");
        a.SetTag("criterion.code", def.Code);
        a.SetTag("criterion.group", def.Group.ToString());
        a.SetTag("rule.reason", ResultAssembler.Clip(o.Reason, 1000));
        a.SetTag("mlflow.spanInputs", JsonSerializer.Serialize(new { code = def.Code, title = def.Title, group = def.Group.ToString() }));
        a.SetTag("mlflow.spanOutputs", JsonSerializer.Serialize(new
        {
            verdict,
            reason = o.Reason,
            grade = o.Grade?.ToString(),
            findings = o.Findings.Count,
            evidence = RecordPrompts ? o.Evidence.Take(5).Select(e => new { e.Location, quote = ResultAssembler.Clip(e.Quote, 400) }) : null,
            aiFocus = RecordPrompts && o.AiFocus is { } f ? ResultAssembler.Clip(f, 2000) : null,
        }, TraceJson));
    }

    private static readonly JsonSerializerOptions TraceJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>
/// Use case "Thẩm định SRS theo checklist": điều phối 8 bước, chỉ nói chuyện qua cổng.
/// 1 nhận lệnh · 2 tách OOXML · 3–4 luật · 5 AI · 6 đối chiếu · 7 dựng kết quả · 8 ghi khe.
/// </summary>
public sealed class ReviewSrs(
    IObjectStore objects,
    IDocumentParser parser,
    ILlmFactory llms,
    ITraceBuilder tracer,
    IAiReviewer ai,
    IReportRenderer reports,
    CriterionRegistry registry,
    TemplateProfile template,
    string agentVersion,
    bool includeFindings = true)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Chạy trọn một lệnh. Trả Outcome (đã ghi đầu ra hoặc error.json); null nếu bị huỷ.</summary>
    public async Task<Outcome?> ExecuteAsync(RunCommand cmd, IProgressSink progress, CancellationToken ct)
    {
        using var activity = Telemetry.Source.StartActivity("review");
        activity?.SetTag("command.id", cmd.CommandId);
        var usage = new Usage();
        try
        {
            var (result, context) = await ReviewAsync(cmd, progress, usage, ct);
            return await WriteAsync(cmd, context, result, progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Hợp đồng (CancelTask): nếu đã gọi AI, ghi error.json có usage để nền tảng tính đúng token đã tốn.
            if (usage.Any)
            {
                await FailAsync(cmd, AgentError.Canceled(), usage, CancellationToken.None);
            }

            return null;
        }
        catch (AgentError e)
        {
            return await FailAsync(cmd, e, usage, ct);
        }
        catch (Exception e)
        {
            activity?.SetStatus(ActivityStatusCode.Error, e.GetType().Name);
            return await FailAsync(cmd, AgentError.Internal($"Lỗi nội bộ của agent: {e.GetType().Name}"), usage, ct);
        }
    }

    /// <summary>Bước 1–7 không ghi khe: dùng cho /dev/review và eval. <paramref name="devLlm"/>: phiên LLM do /dev/review tự mở, thay cho phiên suy từ lệnh.</summary>
    public async Task<(ResultDocument Result, ReviewContext Context)> ReviewAsync(
        RunCommand cmd, IProgressSink progress, Usage usage, CancellationToken ct, ILlm? devLlm = null)
    {
        progress.Report("read_started", "Đọc tài liệu SRS và tài liệu đối chiếu");
        var context = await LoadAsync(cmd, ct);
        progress.Report("read_completed",
            $"Đã đọc SRS: {context.Srs.Sections.Count} mục, {context.Srs.Tables.Count()} bảng, {context.Srs.DrawingCount} hình");

        if (context.Urd is not null)
        {
            using var a = Telemetry.Source.StartActivity("pipeline.step.trace");
            context = context with { Trace = tracer.Build(context.Urd, context.Srs) };
        }

        progress.Report("scoring_started", "Chấm theo luật");
        var set = registry.Set;
        var outcomes = new Dictionary<string, RuleOutcome>();
        var n = 0;
        foreach (var def in set.Items)
        {
            ct.ThrowIfCancellationRequested();
            using var a = Telemetry.Source.StartActivity($"criterion.{def.Code}");
            outcomes[def.Code] = Evaluate(def, context);
            a?.SetTag("verdict", outcomes[def.Code].Verdict?.ToString() ?? "ask_ai");
            if (a is not null)
            {
                Telemetry.TagRule(a, def, outcomes[def.Code]);
            }
            progress.Report("scoring_progress", $"Luật {def.Code}", ++n, set.Items.Count);
        }

        var items = new Dictionary<string, ItemResult>();
        foreach (var def in set.Items)
        {
            items[def.Code] = ResultAssembler.FromRule(def, outcomes[def.Code], context);
        }

        var pending = set.Items
            .Where(d => d.Group == CriterionGroup.RuleAi && outcomes[d.Code].Verdict is null)
            .Select(d => new PendingAi(d, outcomes[d.Code]))
            .ToList();
        var llm = devLlm ?? llms.ForTask(cmd);
        if (llm is not null && pending.Count > 0)
        {
            progress.Report("scoring_progress", $"AI chấm {pending.Count} tiêu chí luật chưa kết luận");
            using var a = Telemetry.Source.StartActivity("pipeline.step.ai");
            foreach (var (code, item) in await ai.ReviewAsync(context, pending, llm, usage, progress, ct))
            {
                items[code] = item;
            }
        }

        var result = new ResultDocument
        {
            JobId = cmd.JobId.Length > 0 ? cmd.JobId : "SRSREVIEW",
            CommandId = cmd.CommandId,
            Mode = cmd.Mode,
            Items = set.Items.Select(d => ResultAssembler.Conform(d, items[d.Code])).ToList(),
            // findings[] không bắt buộc theo hợp đồng; tắt thì nền tảng không hiện tab "Phát hiện".
            Findings = includeFindings
                ? outcomes.Values.SelectMany(o => o.Findings).GroupBy(f => f.Fingerprint).Select(g => g.First()).ToList()
                : null,
            Usage = usage.ToDocument(),
        };
        return (result, context);
    }

    private RuleOutcome Evaluate(CriterionDefinition def, ReviewContext context)
    {
        if (def.Applies == Applicability.Upgrade && !context.IsUpgrade)
        {
            return RuleOutcome.NotApplicable("Chỉ áp dụng dự án nâng cấp; lượt này không khai loai-du-an = nang-cap và không có SRS bản trước");
        }

        try
        {
            return registry[def.Code].Evaluate(context);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return RuleOutcome.Human($"Luật lỗi khi chấm ({e.GetType().Name}); cần người kiểm tra");
        }
    }

    private async Task<ReviewContext> LoadAsync(RunCommand cmd, CancellationToken ct)
    {
        var srsFile = cmd.File(Inputs.Srs) ?? throw AgentError.MissingInput(Inputs.Srs, "tài liệu SRS");
        var srs = await ParseAsync(srsFile, ct);
        var urd = await ParseOptionalAsync(cmd, Inputs.Urd, ct);
        var prd = await ParseOptionalAsync(cmd, Inputs.Prd, ct);
        var prev = await ParseOptionalAsync(cmd, Inputs.SrsPrevious, ct);
        var tpl = template;
        if (cmd.File(Inputs.Template) is { } t)
        {
            tpl = TemplateFromDocument(await ParseAsync(t, ct));
        }

        return new ReviewContext
        {
            Srs = srs,
            Urd = urd,
            Prd = prd,
            SrsPrevious = prev,
            Criteria = registry.Set,
            Template = tpl,
            Options = cmd.Options,
            AgentVersion = agentVersion,
        };
    }

    /// <summary>Biểu mẫu người chạy tải lên: mọi tiêu đề cấp 1–2 là mục bắt buộc.</summary>
    public static TemplateProfile TemplateFromDocument(DocModel doc) => new(doc.Sections
        .Where(s => s.Level <= 2 && s.Source != HeadingSource.Pseudo)
        .Select(s => new TemplateHeading(s.Title, s.Level, true, []))
        .ToList());

    private async Task<DocModel?> ParseOptionalAsync(RunCommand cmd, string key, CancellationToken ct) =>
        cmd.File(key) is { } f ? await ParseAsync(f, ct) : null;

    private async Task<DocModel> ParseAsync(InputFile f, CancellationToken ct)
    {
        var format = f.Format.Length > 0 ? f.Format : Path.GetExtension(f.Name).TrimStart('.').ToLowerInvariant();
        if (format != "docx")
        {
            throw AgentError.Unsupported(f.Key, format.Length > 0 ? format : "không rõ");
        }

        var bytes = await objects.GetAsync(f.Ref, ct);
        using var a = Telemetry.Source.StartActivity("pipeline.step.extract");
        a?.SetTag("input", f.Key);
        return parser.Parse(bytes, f.Name.Length > 0 ? f.Name : $"{f.Key}.docx");
    }

    private async Task<Outcome> WriteAsync(RunCommand cmd, ReviewContext context, ResultDocument result,
        IProgressSink progress, CancellationToken ct)
    {
        progress.Report("publish_started", "Ghi kết quả");
        var resultUrl = cmd.SlotUrl("result") ?? throw AgentError.BadCommand("Thiếu khe result");
        await objects.PutAsync(resultUrl, JsonSerializer.SerializeToUtf8Bytes(result, Json), "application/json", ct);
        var slots = new List<string> { "result" };
        if (cmd.SlotUrl("artifact-1") is { } md)
        {
            await objects.PutAsync(md, Encoding.UTF8.GetBytes(reports.Markdown(context, result)), "text/markdown", ct);
            slots.Add("artifact-1");
        }

        if (cmd.SlotUrl("artifact-2") is { } graph)
        {
            await objects.PutAsync(graph, reports.TraceGraphJson(context), "application/json", ct);
            slots.Add("artifact-2");
        }

        if (cmd.SlotUrl("artifact-3") is { } xlsx)
        {
            byte[]? tpl = cmd.File(Inputs.Checklist) is { } c ? await objects.GetAsync(c.Ref, ct) : null;
            await objects.PutAsync(xlsx, reports.ChecklistXlsx(context, result, tpl),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ct);
            slots.Add("artifact-3");
        }

        return new Outcome(true, slots);
    }

    private async Task<Outcome> FailAsync(RunCommand cmd, AgentError e, Usage usage, CancellationToken ct)
    {
        var doc = e.ToDocument(usage);
        if (cmd.ErrorUrl is { Length: > 0 } url)
        {
            try
            {
                await objects.PutAsync(url, JsonSerializer.SerializeToUtf8Bytes(doc, Json), "application/json", ct);
            }
            catch (Exception)
            {
                // không ghi được error.json vẫn báo FAILED qua callback
            }
        }

        return new Outcome(false, [], doc);
    }
}

/// <summary>Quy RuleOutcome thành ItemResult; độ tin cậy suy từ hạng căn cứ, không lấy số AI tự cho.</summary>
public static class ResultAssembler
{
    public static double ConfidenceOf(Verdict? v, EvidenceGrade? g) => (v, g) switch
    {
        (Verdict.NeedsHuman or Verdict.NotReviewed or null, _) => 0.5,
        (_, EvidenceGrade.A) => 0.95,
        (_, EvidenceGrade.B) => 0.85,
        _ => 0.65,
    };

    public static ItemResult FromRule(CriterionDefinition def, RuleOutcome o, ReviewContext ctx)
    {
        var verdict = o.Verdict ?? Verdict.NeedsHuman;
        var reason = o.Verdict is null ? $"{o.Reason}. Luật chưa kết luận được; cần AI hoặc người kiểm tra" : o.Reason;
        return new ItemResult
        {
            CriterionCode = def.Code,
            Verdict = verdict,
            Source = ResultSource.Rule,
            Confidence = o.Confidence ?? ConfidenceOf(verdict, o.Grade),
            Evidence = o.Evidence.Take(20).Select(e => e with { Quote = Masker.Mask(e.Quote) }).ToList(),
            Reason = Clip(reason, 4000),
            FixSuggestion = o.Fix,
            RedLight = verdict == Verdict.Fail && def.Severity == Severity.Major,
            AgentVersion = ctx.AgentVersion,
            CriteriaSetVersion = ctx.Criteria.Version,
            EvidenceGrade = o.Grade,
            MissingInputs = o.Missing,
        };
    }

    public static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>Hợp đồng A2A (result.schema.json) yêu cầu items[].evidence không rỗng; một số luật kết luận
    /// (vd đếm đủ mục biểu mẫu, không áp dụng, lỗi luật) vốn không có trích dẫn cụ thể nên gắn tạm 1 căn cứ
    /// tổng quát từ chính lý do kết luận, đánh dấu citationValid=false vì không phải trích nguyên văn.</summary>
    public static ItemResult EnsureEvidence(ItemResult item) => item.Evidence.Count > 0 ? item : item with
    {
        Evidence = [new Evidence(WholeDocument, Clip(item.Reason, 500), false, Inputs.Srs)],
    };

    private const string WholeDocument = "Toàn tài liệu";

    /// <summary>Căn cứ do <see cref="EnsureEvidence"/> điền từ lý do, không phải trích dẫn sai. eval/run_eval.py nhận diện cùng cách.</summary>
    public static bool IsReasonOnly(ItemResult item, Evidence e) =>
        !e.CitationValid && e.Location == WholeDocument && e.Quote == Clip(item.Reason, 500);

    /// <summary>Hợp đồng A2A: verdict = needs_human phải kèm needsHumanDetail (câu hỏi cho người duyệt).
    /// Luật và AI chỉ trả lý do, nên dựng câu hỏi từ tên tiêu chí, trích dẫn và lý do.</summary>
    public static ItemResult EnsureHumanDetail(CriterionDefinition def, ItemResult item) =>
        item.Verdict != Verdict.NeedsHuman || item.NeedsHumanDetail is not null ? item : item with
        {
            NeedsHumanDetail = new NeedsHumanDetail(
                Clip($"Chốt kết luận tiêu chí {def.Code} ({def.Title}): Đạt / Không đạt / N/A", 1000),
                Clip(item.Evidence.Count > 0
                    ? string.Join("; ", item.Evidence.Select(e => $"{e.Location}: {e.Quote}"))
                    : "Không có trích dẫn cụ thể", 2000),
                Clip(item.Reason, 1000),
                // hợp đồng bắt buộc suggestion
                Clip(def.Guidance.Length > 0 ? def.Guidance : $"Đối chiếu tài liệu với yêu cầu của tiêu chí {def.Code} rồi chốt kết luận", 1000)),
        };

    /// <summary>Hợp đồng A2A: verdict = fail phải kèm fixSuggestion.</summary>
    public static ItemResult EnsureFixSuggestion(CriterionDefinition def, ItemResult item) =>
        item.Verdict != Verdict.Fail || !string.IsNullOrWhiteSpace(item.FixSuggestion) ? item : item with
        {
            FixSuggestion = Clip(def.Guidance.Length > 0 ? $"Sửa theo yêu cầu tiêu chí {def.Code}: {def.Guidance}" : $"Sửa theo yêu cầu tiêu chí {def.Code} ({def.Title})", 4000),
        };

    /// <summary>Đưa một ItemResult về đúng các luật của a2a.schema.json#ItemResult trước khi trả nền tảng.</summary>
    public static ItemResult Conform(CriterionDefinition def, ItemResult item) =>
        EnsureFixSuggestion(def, EnsureHumanDetail(def, EnsureEvidence(item)));
}
