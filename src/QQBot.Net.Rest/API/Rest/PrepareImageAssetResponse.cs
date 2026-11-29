using System.Diagnostics;
using System.Text.Json.Serialization;

namespace QQBot.API.Rest;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
internal class PrepareImageAssetResponse
{
    [JsonPropertyName("upload_id")]
    public required string UploadId { get; init; }

    [JsonPropertyName("presigned_url")]
    public required Uri PresignedUrl { get; init; }

    [JsonPropertyName("expires_in")]
    public required uint ExpiresIn { get; init; }

    private string DebuggerDisplay => $"{UploadId} ({ExpiresIn}s)";
}
