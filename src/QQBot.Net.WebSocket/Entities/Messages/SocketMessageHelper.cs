using QQBot.Rest;

namespace QQBot.WebSocket;

internal static class SocketMessageHelper
{
    public static Attachment CreateAttachment(API.Gateway.Attachment model) =>
        new(GetAttachmentType(model.ContentType ?? string.Empty), model.Url)
        {
            Content = model.Content,
            Filename = model.Filename,
            Size = model.Size,
            ContentType = model.ContentType,
            Width = model.Width,
            Height = model.Height
        };

    private static AttachmentType GetAttachmentType(string contentType)
    {
        if (contentType.StartsWith("image"))
            return AttachmentType.Image;
        if (contentType.StartsWith("video"))
            return AttachmentType.Video;
        if (contentType.StartsWith("voice"))
            return AttachmentType.Audio;
        return AttachmentType.File;
    }
}
