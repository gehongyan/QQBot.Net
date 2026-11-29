using System.Buffers;
using System.Net.Mime;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using QQBot.API.Rest;

namespace QQBot.Rest;

internal static class ImageAssetHelper
{
    private static readonly TimeSpan DefaultTimeToLive = TimeSpan.FromDays(90);
    private const int MaximumSize = 10 * 1024 * 1024;

    public static async Task<ImageAsset> UploadAsync(BaseQQBotClient client, Stream stream, string fileName,
        RequestOptions? options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        string contentType = GetContentType(fileName);
        options = RequestOptions.CreateOrClone(options);
        CancellationToken token = options.CancellationToken;
        token.ThrowIfCancellationRequested();

        ReadOnlyMemory<byte> image = await ReadImageAsync(stream, token).ConfigureAwait(false);
        PrepareImageAssetResponse upload = await PrepareAsync(client, image, fileName, contentType, options)
            .ConfigureAwait(false);
        string md5 = await client.ApiClient
            .UploadImageAssetContentAsync(upload.PresignedUrl, image, contentType, options).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await CompleteAsync(client, upload.UploadId, md5, fileName, options).ConfigureAwait(false);
    }

    public static async IAsyncEnumerable<IReadOnlyCollection<ImageAsset>> GetAssetsAsync(
        BaseQQBotClient client, RequestOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        options = RequestOptions.CreateOrClone(options);
        options.CancellationToken = cancellationToken;

        string? cursor = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetImageAssetsResponse page = await client.ApiClient.GetImageAssetsAsync(cursor, options)
                .ConfigureAwait(false);
            ImageAsset[] images = page.Images.Select(image => new ImageAsset(
                client, image.ImageId, image.Url, image.FileName, image.PreviewUrl, DefaultTimeToLive,
                image.CreatedAt, image.ExpiresAt, areTimestampsEstimated: false)).ToArray();
            yield return images;
            cursor = page.NextCursor;
        } while (!string.IsNullOrEmpty(cursor));
    }

    private static string GetContentType(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => MediaTypeNames.Image.Png,
            ".jpg" or ".jpeg" => MediaTypeNames.Image.Jpeg,
            ".gif" => MediaTypeNames.Image.Gif,
            ".webp" => MediaTypeNames.Image.Webp,
            _ => throw new ArgumentException("Unsupported image file extension.", nameof(fileName))
        };
    }

    private static async Task<ReadOnlyMemory<byte>> ReadImageAsync(Stream stream, CancellationToken token)
    {
        int capacity = 4096;
        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > MaximumSize)
                throw new ArgumentException("The image exceeds the 10 MB limit.", nameof(stream));

            // Leave room to check for EOF without growing a full buffer.
            capacity = (int)Math.Max(remaining, 0) + 1;
        }

        ArrayBufferWriter<byte> image = new(capacity);
        while (true)
        {
            Memory<byte> destination = image.GetMemory();
            int limit = MaximumSize - image.WrittenCount + 1;
            int count = await stream.ReadAsync(destination[..Math.Min(destination.Length, limit)], token)
                .ConfigureAwait(false);
            if (count == 0)
                break;
            if (count == limit)
                throw new ArgumentException("The image exceeds the 10 MB limit.", nameof(stream));

            image.Advance(count);
        }

        if (image.WrittenCount == 0)
            throw new ArgumentException("The image is empty.", nameof(stream));

        return image.WrittenMemory;
    }

    private static async Task<PrepareImageAssetResponse> PrepareAsync(BaseQQBotClient client,
        ReadOnlyMemory<byte> image, string fileName, string contentType, RequestOptions options)
    {
        PrepareImageAssetParams prepare = new()
        {
            FileName = fileName,
            FileSize = image.Length,
            ContentType = contentType,
            Md5 = Convert.ToHexString(MD5.HashData(image.Span)).ToLowerInvariant(),
            Sha1 = Convert.ToHexString(SHA1.HashData(image.Span)).ToLowerInvariant()
        };
        PrepareImageAssetResponse upload = await client.ApiClient.PrepareImageAssetAsync(prepare, options)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(upload.UploadId) || upload.PresignedUrl is not { IsAbsoluteUri: true }
            || upload.PresignedUrl.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("The image upload response is missing a valid upload ID or HTTPS URL.");

        return upload;
    }

    private static async Task<ImageAsset> CompleteAsync(BaseQQBotClient client, string uploadId, string md5,
        string fileName, RequestOptions options)
    {
        CompleteImageAssetParams complete = new() { UploadId = uploadId, Md5 = md5 };
        CompleteImageAssetResponse result = await client.ApiClient.CompleteImageAssetAsync(complete, options)
            .ConfigureAwait(false);
        DateTimeOffset completedAt = DateTimeOffset.UtcNow;
        TimeSpan timeToLive = TimeSpan.FromSeconds(result.Ttl);
        ImageAsset asset = new(client, result.ImageId, result.Url, fileName, result.PreviewUrl,
            timeToLive, completedAt, completedAt + timeToLive, areTimestampsEstimated: true);
        return asset;
    }
}
