using System.Diagnostics;
using System.Text.Json.Serialization;

namespace QQBot.API.Rest;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
internal class CompleteImageAssetParams
{
    [JsonPropertyName("upload_id")]
    public required string UploadId { get; init; }

    [JsonPropertyName("md5")]
    public required string Md5 { get; init; }

    private string DebuggerDisplay => UploadId;
}
