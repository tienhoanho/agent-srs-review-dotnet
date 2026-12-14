using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SrsReview.Application;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace SrsReview.Infrastructure;

/// <summary>Nạp cấu hình YAML (tiêu chí, biểu mẫu, card) qua JsonNode: chuỗi có ngoặc giữ nguyên là chuỗi ("1.0").</summary>
public static class YamlConfig
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static JsonNode? Read(string path) => Parse(File.ReadAllText(path));

    public static JsonNode? Parse(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return stream.Documents.Count == 0 ? null : Convert(stream.Documents[0].RootNode);
    }

    private static JsonNode? Convert(YamlNode node) => node switch
    {
        YamlMappingNode m => new JsonObject(m.Children.Select(kv =>
            KeyValuePair.Create(((YamlScalarNode)kv.Key).Value ?? "", Convert(kv.Value)))),
        YamlSequenceNode s => new JsonArray(s.Children.Select(Convert).ToArray()),
        YamlScalarNode sc => Scalar(sc),
        _ => null,
    };

    private static JsonNode? Scalar(YamlScalarNode s)
    {
        var v = s.Value ?? "";
        if (s.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded)
        {
            return JsonValue.Create(v);
        }

        return v switch
        {
            "" or "~" or "null" => null,
            "true" => JsonValue.Create(true),
            "false" => JsonValue.Create(false),
            _ when long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => JsonValue.Create(i),
            _ when double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && v.Contains('.') && !v.EndsWith('.') => JsonValue.Create(d),
            _ => JsonValue.Create(v),
        };
    }

    public static CriteriaSet LoadCriteria(string path) =>
        Read(path).Deserialize<CriteriaSet>(Options) ?? throw new InvalidDataException($"{path}: rỗng");

    public static TemplateProfile LoadTemplate(string path)
    {
        var node = Read(path) as JsonObject ?? throw new InvalidDataException($"{path}: rỗng");
        return new TemplateProfile(node["headings"].Deserialize<List<TemplateHeading>>(Options) ?? []);
    }
}
