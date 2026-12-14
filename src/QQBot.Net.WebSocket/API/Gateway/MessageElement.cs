using System.Text.Json.Serialization;

namespace QQBot.API.Gateway;

internal class MessageElement
{
    [JsonPropertyName("msg_idx")]
    public string? MessageIndex { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("attachments")]
    public Attachment[]? Attachments { get; init; }
}
