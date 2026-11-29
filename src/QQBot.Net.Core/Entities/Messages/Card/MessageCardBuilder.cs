namespace QQBot;

/// <summary>
///     用来构建 <see cref="MessageCard"/> 图文卡片。
/// </summary>
public sealed class MessageCardBuilder
{
    /// <summary>
    ///     获取或设置卡片的标题，长度为 1 至 50 个字符。
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    ///     获取或设置卡片的描述，长度为 1 至 200 个字符。
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    ///     获取或设置点击卡片时打开的 HTTPS 链接，最多 1024 个字符。
    /// </summary>
    public string? Url { get; set; }

    /// <summary>
    ///     获取或设置卡片图片的 HTTPS 链接，最多 1024 个字符。
    /// </summary>
    public string? ImageUrl { get; set; }

    /// <summary>
    ///     设置卡片的标题。
    /// </summary>
    /// <param name="title"> 卡片的标题。 </param>
    /// <returns> 当前构建器。 </returns>
    public MessageCardBuilder WithTitle(string title)
    {
        Title = title;
        return this;
    }

    /// <summary>
    ///     设置卡片的描述。
    /// </summary>
    /// <param name="description"> 卡片的描述。 </param>
    /// <returns> 当前构建器。 </returns>
    public MessageCardBuilder WithDescription(string description)
    {
        Description = description;
        return this;
    }

    /// <summary>
    ///     设置点击卡片时打开的 HTTPS 链接。
    /// </summary>
    /// <param name="url"> 卡片的链接。 </param>
    /// <returns> 当前构建器。 </returns>
    public MessageCardBuilder WithUrl(string url)
    {
        Url = url;
        return this;
    }

    /// <summary>
    ///     设置卡片图片的 HTTPS 链接。
    /// </summary>
    /// <param name="imageUrl"> 图片的链接。 </param>
    /// <returns> 当前构建器。 </returns>
    public MessageCardBuilder WithImageUrl(string imageUrl)
    {
        ImageUrl = imageUrl;
        return this;
    }

    /// <summary>
    ///     构建并验证一张图文卡片。
    /// </summary>
    /// <returns> 构建完成的图文卡片。 </returns>
    /// <exception cref="InvalidOperationException"> 尚未设置所有必填属性。 </exception>
    /// <exception cref="ArgumentException"> 文本长度或链接不符合要求。 </exception>
    public MessageCard Build() => new(
        Title ?? throw new InvalidOperationException("A title is required."),
        Description ?? throw new InvalidOperationException("A description is required."),
        Url ?? throw new InvalidOperationException("A URL is required."),
        ImageUrl ?? throw new InvalidOperationException("An image URL is required."));
}
