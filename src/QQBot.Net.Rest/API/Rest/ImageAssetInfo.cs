using System.Diagnostics;
using System.Text.Json.Serialization;
using QQBot.Net.Converters;

namespace QQBot.API.Rest;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
internal class ImageAssetInfo
{
    [JsonPropertyName("image_id")]
    public required string ImageId { get; init; }

    [JsonPropertyName("url")]
    public required Uri Url { get; init; }

    [JsonPropertyName("file_name")]
    public required string FileName { get; init; }

    [JsonPropertyName("preview_url")]
    public required Uri PreviewUrl { get; init; }

    [JsonPropertyName("created_at")]
    [DateTimeOffsetTimestampJsonConverter(Unit = DateTimeOffsetTimestampJsonConverter.Format.Seconds)]
    public required DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("expires_at")]
    [DateTimeOffsetTimestampJsonConverter(Unit = DateTimeOffsetTimestampJsonConverter.Format.Seconds)]
    public required DateTimeOffset ExpiresAt { get; init; }

    private string DebuggerDisplay => $"{FileName} ({ImageId})";
}
