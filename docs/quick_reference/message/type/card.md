---
uid: Guides.QuickReference.Message.Type.Card
title: 图文卡片
---

# 图文卡片

图文卡片可以发送到 QQ 群聊和单聊，不支持频道子频道或频道私信。
它不使用 Ark 模板，也不能和普通文本、Markdown 或其他消息内容合并在同一次发送中。

使用 <xref:QQBot.MessageCardBuilder> 构造卡片。标题需 1–50 个字符，描述需 1–200 个字符；
点击链接和图片链接必须是绝对 HTTPS 链接，且各不超过 1024 个字符。

```csharp
MessageCard card = new MessageCardBuilder()
    .WithTitle("本周活动")
    .WithDescription("点击查看时间和报名方式")
    .WithUrl("https://example.com/events")
    .WithImageUrl("https://example.com/events/banner.png")
    .Build();

// groupChannel 是 IGroupChannel，userChannel 是 IUserChannel。
await groupChannel.SendMessageAsync(card: card);
await userChannel.SendMessageAsync(card: card);

// 被动回复收到的群聊或单聊消息。
IUserMessage sent = await message.ReplyAsync(card: card);
```

群聊和单聊的交互事件可调用 `SocketInteraction.SendMessageAsync(card: card)` 发送被动回复，
或调用 `RespondAsync(card: card)` 在发送后确认交互。单聊互动召回可以使用
`IUserChannel.SendWakeupMessageAsync(card: card)`，仍受平台权限和额度限制。

返回的消息包含消息 ID、发送时间，以及平台提供时可用于后续消息的引用。

详见 QQ 机器人官方文档的[群聊发送]和[单聊发送]。

[群聊发送]: https://bot.q.qq.com/wiki/develop/api-v2/autogen/api/v2_groups_group_openid_messages.post.html
[单聊发送]: https://bot.q.qq.com/wiki/develop/api-v2/autogen/api/v2_users_user_openid_messages.post.html
