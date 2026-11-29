using System.Text.Json.Serialization;

namespace QQBot.API;

internal sealed class MessageCard
{
    [JsonPropertyName("type")]
    public string Type => "tuwen";

    [JsonPropertyName("content")]
    public required MessageCardContent Content { get; init; }
}
