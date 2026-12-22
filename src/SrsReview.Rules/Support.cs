using System.Security.Cryptography;
using System.Text;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Rules;

/// <summary>Đánh dấu assembly chứa các luật để registry quét.</summary>
public static class RulesAssembly
{
    public static System.Reflection.Assembly Value => typeof(RulesAssembly).Assembly;
}

/// <summary>Tiện ích dựng bằng chứng và phát hiện cho các luật.</summary>
internal static class Ev
{
    public static Evidence At(DocModel doc, int block, string quote, string docRef = Inputs.Srs) =>
        Evidence.At(docRef, doc.Locate(block), TextNorm.Clean(quote));

    public static Evidence At(string location, string quote, string docRef = Inputs.Srs) =>
        Evidence.At(docRef, location, TextNorm.Clean(quote));

    public static Finding Finding(
        string code,
        string title,
        Evidence where,
        FindingLevel level = FindingLevel.Minor,
        DeviationType? deviation = null,
        FixLocation fix = FixLocation.CurrentDocument,
        string? action = null,
        EvidenceGrade grade = EvidenceGrade.B,
        Evidence? second = null)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{code}|{title}|{where.Location}"));
        Direction? direction = deviation is DeviationType.MissingInLaterDocument or DeviationType.ExtraInLaterDocument or DeviationType.ValueMismatch
            ? Domain.Direction.DocToDoc : null;
        var first = new FindingEvidence(where.Location, Masker.Mask(where.Quote), where.CitationValid, where.DocRef);
        var other = second is null ? null : new FindingEvidence(second.Location, Masker.Mask(second.Quote), second.CitationValid, second.DocRef);
        return new Finding
        {
            Fingerprint = $"{code}-{Convert.ToHexString(hash)[..12].ToLowerInvariant()}",
            Title = ResultAssembler.Clip(title, 300),
            Level = level,
            Evidence = first,
            SecondEvidence = other,
            Citations = other is null ? [Citation.Of(first, grade)] : [Citation.Of(first, grade), Citation.Of(other, grade)],
            ItemCode = code,
            DeviationType = deviation,
            FixLocation = fix,
            // Chỉ phát hiện ghép cặp hai tài liệu (direction) mang trạng thái ghép: có vị trí ở cả hai phía là cặp đã
            // ghép (matched, đủ 2 citations), chỉ một phía là không ghép được. Lỗi trong một tài liệu không có cặp.
            MatchStatus = direction is null ? null : other is null ? MatchStatus.NotMatched : MatchStatus.Matched,
            PairedBy = direction is null ? null : PairedBy.Rule,
            Action = action,
            Confidence = ResultAssembler.ConfidenceOf(Verdict.Fail, grade),
            EvidenceGrade = grade,
            Direction = direction,
        };
    }

    public static string List(IEnumerable<string> items, int max = 10)
    {
        var all = items.ToList();
        var head = string.Join("; ", all.Take(max));
        return all.Count > max ? $"{head}; … (+{all.Count - max})" : head;
    }

    public static string Clip(string s, int max = 6000) => ResultAssembler.Clip(s, max);

    public static RuleOutcome NeedUrd(string what) =>
        RuleOutcome.Missing1(Inputs.Urd, "Tài liệu URD", $"Cần URD để {what}");
}
