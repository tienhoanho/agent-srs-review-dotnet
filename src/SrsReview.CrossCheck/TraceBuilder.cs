using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.CrossCheck;

/// <summary>
/// Bước 6: ghép yêu cầu URD với SRS. Mã xuất hiện nguyên văn trong SRS → hạng A;
/// không có mã thì so tên (≥ ngưỡng nhận → hạng B, vùng giữa → chờ người xác nhận).
/// </summary>
public sealed class TraceBuilder(RuleSettings settings) : ITraceBuilder
{
    public TraceMatrix Build(DocModel urd, DocModel srs)
    {
        var urdReqs = RequirementExtractor.FromTables(urd);
        var srsTables = RequirementExtractor.FromTables(srs);
        var srsFunctions = RequirementExtractor.SrsFunctions(srs);
        var srsReqs = srsFunctions.Concat(srsTables.Where(t => srsFunctions.All(f => f.Code != t.Code || t.Code.Length == 0))).ToList();

        // mã → khối đầu tiên của SRS nhắc tới mã
        var mentions = new Dictionary<string, int>();
        foreach (var b in srs.Blocks)
        {
            var text = b switch
            {
                Paragraph p => p.DisplayText,
                Table t => string.Join(" ", t.Grid.SelectMany(r => r).Select(c => c.Replace(" / ", ""))),
                _ => "",
            };
            foreach (var code in Codes.Find(text))
            {
                mentions.TryAdd(code, b.Index);
            }
        }

        var links = new List<TraceLink>();
        var pending = new List<TraceLink>();
        foreach (var u in urdReqs)
        {
            if (u.Code.Length > 0 && mentions.TryGetValue(u.Code, out var at))
            {
                var target = Enclosing(srs, srsReqs, at, u.Code) ?? new RequirementRef(u.Code, u.Name, srs.Locate(at), u.Kind, at);
                links.Add(new TraceLink(u, target, MatchMethod.ExactCode, 1.0));
                continue;
            }

            var pool = srsReqs.Where(s => s.Kind == u.Kind || u.Kind == RequirementKind.Goal).ToList();
            var best = pool.Select(s => (S: s, Score: Similarity.Name(u.Name, s.Name)))
                .OrderByDescending(x => x.Score).FirstOrDefault();
            if (best.S is null || u.Name.Length == 0)
            {
                continue;
            }

            if (best.Score >= settings.NameMatchAccept)
            {
                links.Add(new TraceLink(u, best.S, MatchMethod.Name, Math.Round(best.Score, 3)));
            }
            else if (best.Score >= settings.NameMatchReview)
            {
                pending.Add(new TraceLink(u, best.S, MatchMethod.Name, Math.Round(best.Score, 3)));
            }
        }

        return new TraceMatrix { UrdRequirements = urdReqs, SrsRequirements = srsReqs, Links = links, Pending = pending };
    }

    /// <summary>Yêu cầu SRS bao khối: đơn vị chức năng chứa khối, hoặc dòng bảng tại đúng khối.</summary>
    private static RequirementRef? Enclosing(DocModel srs, IReadOnlyList<RequirementRef> reqs, int block, string code)
    {
        var row = reqs.FirstOrDefault(r => r.BlockIndex == block && r.Code == code)
                  ?? reqs.FirstOrDefault(r => r.BlockIndex == block && r.Kind != RequirementKind.Functional);
        if (row is not null)
        {
            return row;
        }

        return reqs.Where(r => r.Kind == RequirementKind.Functional)
            .Select(r => (R: r, S: srs.Sections.FirstOrDefault(s => s.HeadingBlock == r.BlockIndex)))
            .Where(x => x.S is not null && x.S.HeadingBlock <= block && block < x.S.EndBlock)
            .OrderByDescending(x => x.S!.Level)
            .Select(x => x.R)
            .FirstOrDefault();
    }
}
