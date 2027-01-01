using System.Text.Json;

namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>What a client reads from one searchset bundle.</summary>
internal sealed record BundlePage(IReadOnlyList<(string Id, string Mode)> Entries, string? Next, string? Related)
{
    public static BundlePage Parse(ReadOnlyMemory<byte> json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        List<(string, string)> entries = [];
        if (root.TryGetProperty("entry", out JsonElement entryArray))
        {
            foreach (JsonElement entry in entryArray.EnumerateArray())
            {
                JsonElement resource = entry.GetProperty("resource");
                string id = resource.TryGetProperty("id", out JsonElement value) ? value.GetString()! : resource.GetRawText();
                entries.Add((id, entry.GetProperty("search").GetProperty("mode").GetString()!));
            }
        }

        var links = root.GetProperty("link").EnumerateArray()
            .ToDictionary(l => l.GetProperty("relation").GetString()!, l => l.GetProperty("url").GetString()!);
        return new BundlePage(entries, links.GetValueOrDefault("next"), links.GetValueOrDefault("related"));
    }

    public override string ToString()
        => $"[{string.Join(", ", Entries.Select(e => $"{e.Id} ({e.Mode})"))}]{(Related is null ? string.Empty : " +related")}{(Next is null ? string.Empty : " +next")}";
}
