using System.Diagnostics;
using System.Text.Json;
using SrsReview.Domain.Documents;
using SrsReview.Extraction;

// Xem kết quả bước 2 của một tệp .docx:
//   dotnet run --project src/SrsReview.ExtractCli -- <tệp.docx> [--json] [--headings] [--tables]
if (args.Length == 0)
{
    Console.Error.WriteLine("Cách dùng: srs-extract <tệp.docx> [--json] [--headings] [--tables]");
    return 2;
}

var path = args[0];
var sw = Stopwatch.StartNew();
var doc = new OoxmlDocumentParser().Parse(File.ReadAllBytes(path), Path.GetFileName(path));
sw.Stop();
var peakMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1 << 20);

if (args.Contains("--json"))
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        doc.FileName,
        Sections = doc.Sections.Select(s => new { s.Number, s.Title, s.Level, Source = s.Source.ToString(), s.HeadingBlock }),
        Tables = doc.Tables.Select(t => new { t.Index, Header = t.Header, Rows = t.Grid.Count }),
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    return 0;
}

var paras = doc.Paragraphs.ToList();
Console.WriteLine($"Tệp: {doc.FileName}");
Console.WriteLine($"Thời gian tách: {sw.ElapsedMilliseconds} ms, bộ nhớ đỉnh: {peakMb} MB");
Console.WriteLine($"Khối: {doc.Blocks.Count} (đoạn {paras.Count}, bảng {doc.Tables.Count()}), hình: {doc.DrawingCount}");
Console.WriteLine($"Mục: {doc.Sections.Count} (style {doc.Sections.Count(s => s.Source == HeadingSource.Style)}, "
                  + $"outline {doc.Sections.Count(s => s.Source == HeadingSource.Outline)}, gõ sai style {doc.Sections.Count(s => s.Source == HeadingSource.Pseudo)})");
Console.WriteLine($"Đoạn mục lục: {paras.Count(p => p.InToc)}; SEQ: {paras.Sum(p => p.Fields.Count(f => f.Kind == "SEQ"))}; "
                  + $"tracked: +{doc.TrackedInsertions} / -{doc.TrackedDeletions}");
if (args.Contains("--headings"))
{
    foreach (var s in doc.Sections)
    {
        Console.WriteLine($"{new string(' ', (s.Level - 1) * 2)}{s.Label}{(s.Source == HeadingSource.Pseudo ? "   [sai style]" : "")}");
    }
}

if (args.Contains("--tables"))
{
    foreach (var t in doc.Tables)
    {
        Console.WriteLine($"#{t.Index} [{doc.Locate(t.Index)}] {string.Join(" | ", t.Header)}");
    }
}

return 0;
