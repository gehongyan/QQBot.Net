using System.Diagnostics;
using System.Text.Json.Serialization;

namespace QQBot.API.Rest;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
internal class GetImageAssetsResponse
{
    [JsonPropertyName("images")]
    public required ImageAssetInfo[] Images { get; init; }

    [JsonPropertyName("next_cursor")]
    public string? NextCursor { get; init; }

    private string DebuggerDisplay => $"{Images.Length} images";
}
