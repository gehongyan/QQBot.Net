using System.Diagnostics;

namespace QQBot;

/// <summary>
///     表示一张可发送到 QQ 群聊或单聊的图文卡片。
/// </summary>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public sealed record MessageCard
{
    /// <summary>
    ///     获取卡片的标题。
    /// </summary>
    public string Title { get; }

    /// <summary>
    ///     获取卡片的描述。
    /// </summary>
    public string Description { get; }

    /// <summary>
    ///     获取点击卡片时打开的 HTTPS 链接。
    /// </summary>
    public string Url { get; }

    /// <summary>
    ///     获取卡片图片的 HTTPS 链接。
    /// </summary>
    public string ImageUrl { get; }

    internal MessageCard(string title, string description, string url, string imageUrl)
    {
        Title = ValidateLength(title, 50, nameof(title));
        Description = ValidateLength(description, 200, nameof(description));
        Url = ValidateUrl(url, nameof(url));
        ImageUrl = ValidateUrl(imageUrl, nameof(imageUrl));
    }

    private static string ValidateLength(string value, int maximum, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        int length = value.EnumerateRunes().Take(maximum + 1).Count();
        if (length == 0 || length > maximum)
            throw new ArgumentException($"The value must contain between 1 and {maximum} characters.", paramName);

        return value;
    }

    private static string ValidateUrl(string value, string paramName)
    {
        ValidateLength(value, 1024, paramName);
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host) || !uri.IsWellFormedOriginalString())
            throw new ArgumentException("The value must be a well-formed absolute HTTPS URL.", paramName);

        return value;
    }

    private string DebuggerDisplay => Title;
}
