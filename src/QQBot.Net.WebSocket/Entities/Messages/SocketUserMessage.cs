using System.Diagnostics;
using QQBot.API;
using QQBot.API.Gateway;
using QQBot.Rest;

namespace QQBot.WebSocket;

/// <summary>
///     表示一个由用户发送的消息。
/// </summary>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public class SocketUserMessage : SocketMessage, IUserMessage
{
    /// <inheritdoc cref="QQBot.IUserMessage.ReplyReference"/>
    public MessageReference? ReplyReference { get; private set; }

    /// <summary>当前消息是否引用了另一条消息，即使原消息内容不可用也为 true。</summary>
    public bool HasQuote { get; private set; }

    /// <summary>被引用消息的索引，与当前消息的 ReplyReference 分开。</summary>
    public string? QuotedMessageIndex { get; private set; }

    /// <summary>被引用消息的正文。纯图片消息可能没有文字。</summary>
    public string? QuotedContent { get; private set; }

    /// <summary>被引用消息的附件，不包含当前消息的附件。</summary>
    public IReadOnlyCollection<Rest.Attachment> QuotedAttachments { get; private set; } = [];

    internal SocketUserMessage(QQBotSocketClient client, string id,
        ISocketMessageChannel channel, SocketUser author, MessageSource source)
        : base(client, id, channel, author, source)
    {
    }

    internal static new SocketUserMessage Create(QQBotSocketClient client, ClientState state,
        ISocketMessageChannel channel, SocketUser author, MessageCreatedEvent model, string dispatch)
    {
        SocketUserMessage entity = new(client, model.Id, channel, author, MessageSource.User);
        entity.Update(state, model);
        if (model.MessageScene?.MessageIndex is { Length: > 0 } replyReferenceId)
            entity.ReplyReference = new MessageReference(replyReferenceId);
        if (model.MessageType == 103 || model.MessageScene?.ReferenceIndex is not null)
            entity.ReadQuote(model);
        return entity;
    }

    private void ReadQuote(MessageCreatedEvent model)
    {
        HasQuote = true;
        string? index = model.MessageScene?.ReferenceIndex;
        var element = index is null ? null : model.MessageElements?.FirstOrDefault(x => x?.MessageIndex == index);
        element ??= model.MessageElements?.FirstOrDefault();
        QuotedMessageIndex = index ?? element?.MessageIndex;
        QuotedContent = element?.Content;
        if (element?.Attachments is { Length: > 0 } files)
            QuotedAttachments = [..files.Where(x => !string.IsNullOrWhiteSpace(x?.Url))
                .Select(SocketMessageHelper.CreateAttachment)];

        // 只使用同一群中实际收到的原消息，缺少索引时不推测引用目标。
        if (Channel is SocketGroupChannel group && QuotedMessageIndex is { Length: > 0 }
            && (string.IsNullOrWhiteSpace(QuotedContent) || QuotedAttachments.Count == 0)
            && group.CachedMessages.OfType<SocketUserMessage>()
                .FirstOrDefault(x => x.ReplyReference?.MessageId == QuotedMessageIndex) is { } original)
        {
            if (string.IsNullOrWhiteSpace(QuotedContent))
                QuotedContent = original.Content;
            if (QuotedAttachments.Count == 0)
                QuotedAttachments = original.Attachments;
        }
    }

    internal static new SocketUserMessage Create(QQBotSocketClient client, ClientState state,
        ISocketMessageChannel channel, SocketUser author, ChannelMessage model, string dispatch)
    {
        SocketUserMessage entity = new(client, model.Id, channel, author, MessageSource.User);
        entity.Update(state, model);
        return entity;
    }

    /// <summary>
    ///     删除此对实体象及其所有子实体对象。
    /// </summary>
    /// <param name="hideTip"> 是否隐藏删除提示，仅在 <see cref="ITextChannel"/> 或 <see cref="IDMChannel"/> 内的消息支持。 </param>
    /// <param name="options"> 发送请求时要使用的选项。 </param>
    public Task DeleteAsync(bool? hideTip = null, RequestOptions? options = null) =>
        MessageHelper.DeleteAsync(this, Client, hideTip, options);

    /// <inheritdoc />
    public async Task PinAsync(RequestOptions? options = null)
    {
        if (Channel is not ITextChannel textChannel)
            throw new NotSupportedException("The message must be in a ITextChannel to pin.");
        await textChannel.PinMessageAsync(Id, options).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UnpinAsync(RequestOptions? options = null)
    {
        if (Channel is not ITextChannel textChannel)
            throw new NotSupportedException("The message must be in a ITextChannel to unpin.");
        await textChannel.UnpinMessageAsync(Id, options).ConfigureAwait(false);
    }

    /// <inheritdoc />
    Task IDeletable.DeleteAsync(RequestOptions? options) => DeleteAsync(null, options);
}
