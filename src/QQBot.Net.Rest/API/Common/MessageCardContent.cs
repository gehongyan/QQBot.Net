using System.Text.Json.Serialization;

namespace QQBot.API;

internal sealed class MessageCardContent
{
    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("description")]
    public required string Description { get; init; }

    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("pic_url")]
    public required string ImageUrl { get; init; }
}
