using System.Diagnostics;
using System.Text.Json.Serialization;

namespace QQBot.API.Rest;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
internal class CompleteImageAssetResponse
{
    [JsonPropertyName("image_id")]
    public required string ImageId { get; init; }

    [JsonPropertyName("url")]
    public required Uri Url { get; init; }

    [JsonPropertyName("ttl")]
    public required uint Ttl { get; init; }

    [JsonPropertyName("preview_url")]
    public required Uri PreviewUrl { get; init; }

    private string DebuggerDisplay => $"{ImageId} ({Ttl}s)";
}
