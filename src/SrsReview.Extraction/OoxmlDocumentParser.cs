using SrsReview.Application;
using SrsReview.Domain.Documents;
using SrsReview.Extraction.Ooxml;

namespace SrsReview.Extraction;

/// <summary>Cổng <see cref="IDocumentParser"/> hiện thực bằng Open XML SDK.</summary>
public sealed class OoxmlDocumentParser : IDocumentParser
{
    private readonly DocxReader _reader = new();

    public DocModel Parse(byte[] data, string fileName) => _reader.Read(data, fileName);
}
