using System.Diagnostics;
using System.Text.Json.Serialization;

namespace QQBot.API.Rest;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
internal class PrepareImageAssetParams
{
    [JsonPropertyName("file_name")]
    public required string FileName { get; init; }

    [JsonPropertyName("file_size")]
    public required int FileSize { get; init; }

    [JsonPropertyName("content_type")]
    public required string ContentType { get; init; }

    [JsonPropertyName("md5")]
    public required string Md5 { get; init; }

    [JsonPropertyName("sha1")]
    public required string Sha1 { get; init; }

    private string DebuggerDisplay => $"{FileName} ({ContentType}, {FileSize} bytes)";
}
