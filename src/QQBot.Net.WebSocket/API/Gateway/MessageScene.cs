using System.Text.Json.Serialization;

namespace QQBot.API.Gateway;

internal class MessageScene
{
    [JsonPropertyName("source")]
    public string? Source { get; init; }

    [JsonPropertyName("ext")]
    public string[]? Extensions { get; init; }

    [JsonIgnore]
    public string? MessageIndex => GetIndex("msg_idx=");

    [JsonIgnore]
    public string? ReferenceIndex => GetIndex("ref_msg_idx=");

    private string? GetIndex(string prefix) => Extensions?
        .FirstOrDefault(x => x is not null && x.Length > prefix.Length && x.StartsWith(prefix, StringComparison.Ordinal))?
        [prefix.Length..];
}
