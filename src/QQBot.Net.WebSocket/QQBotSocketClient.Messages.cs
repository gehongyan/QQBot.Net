using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using QQBot.API;
using QQBot.API.Gateway;
using QQBot.Rest;

namespace QQBot.WebSocket;

public partial class QQBotSocketClient
{
    #region Gateway

    private async Task HandleGatewayDispatchAsync(int? sequence, string? type, string? eventId, object? payload)
    {
        if (type is null)
        {
            await _gatewayLogger.WarningAsync("Received Dispatch with no type").ConfigureAwait(false);
            return;
        }
        if (payload is null)
        {
            await _gatewayLogger.WarningAsync($"Received Dispatch with no payload ({type})").ConfigureAwait(false);
            return;
        }
        DispatchSequenceReceipt? receipt = sequence.HasValue ? RegisterDispatchSequence(sequence.Value) : null;
        await MessageQueue.EnqueueAsync(sequence ?? _lastSeq ?? 0, type,
            new GatewayDispatchPayload(eventId, payload, receipt)).ConfigureAwait(false);
    }

    private async Task HandleGatewayHeartbeatAsync()
    {
        await _gatewayLogger.DebugAsync("Received Heartbeat").ConfigureAwait(false);
        await ApiClient.SendHeartbeatAsync(_lastSeq).ConfigureAwait(false);
    }

    private async Task HandleGatewayReconnectAsync()
    {
        await _gatewayLogger.DebugAsync("Received Reconnect").ConfigureAwait(false);
        Connection.Error(new ServerReconnectException());
    }

    private void ResetSession()
    {
        _sessionId = null;
        _lastSeq = null;
        _previousSessionUser = null;
        _messageIdCache.Clear();
        lock (_dispatchSequenceLock)
        {
            _dispatchSequenceGeneration++;
            _dispatchSequences.Clear();
            _dispatchReceiptsBySequence.Clear();
            _completedDispatchSequences.Clear();
            _lastProcessedSeq = null;
        }
    }

    private Task HandleGatewayInvalidSessionAsync(object? payload)
    {
        bool canResume = DeserializePayload<bool>(payload);
        if (!canResume)
            ResetSession();

        Connection.Error(new InvalidSessionReconnectException(canResume));
        return Task.CompletedTask;
    }

    private DispatchSequenceReceipt? RegisterDispatchSequence(int sequence)
    {
        lock (_dispatchSequenceLock)
        {
            if (_lastProcessedSeq.HasValue && sequence <= _lastProcessedSeq.Value)
                return null;

            if (_dispatchReceiptsBySequence.TryGetValue(sequence, out DispatchSequenceReceipt? existing))
                return existing;

            DispatchSequenceReceipt receipt = new(_dispatchSequenceGeneration, ++_nextDispatchReceiptId);
            _dispatchSequences.Enqueue((receipt.ReceiptId, sequence));
            _dispatchReceiptsBySequence.Add(sequence, receipt);
            return receipt;
        }
    }

    private int? GetLastProcessedSequence()
    {
        lock (_dispatchSequenceLock)
            return _lastProcessedSeq;
    }

    private void MarkDispatchSequenceProcessed(DispatchSequenceReceipt? receipt)
    {
        if (receipt is null)
            return;

        lock (_dispatchSequenceLock)
        {
            if (receipt.Generation != _dispatchSequenceGeneration)
                return;

            _completedDispatchSequences.Add(receipt.ReceiptId);
            while (_dispatchSequences.TryPeek(out (long ReceiptId, int Sequence) pending)
                   && _completedDispatchSequences.Remove(pending.ReceiptId))
            {
                _dispatchSequences.Dequeue();
                _dispatchReceiptsBySequence.Remove(pending.Sequence);
                _lastProcessedSeq = pending.Sequence;
            }
        }
    }

    private async Task HandleGatewayHelloAsync(object? payload)
    {
        if (DeserializePayload<GatewayHelloPayload>(payload) is not { } gatewayHelloPayload) return;
        await _gatewayLogger.DebugAsync("Received Hello").ConfigureAwait(false);
        try
        {
            _heartbeatInterval = gatewayHelloPayload.HeartbeatInterval;
        }
        catch (Exception ex)
        {
            Connection.CriticalError(new Exception("Processing Hello failed", ex));
            return;
        }
    }

    private async Task HandleGatewayHeartbeatAckAsync()
    {
        await _gatewayLogger.DebugAsync("Received HeartbeatAck").ConfigureAwait(false);

        if (_heartbeatTimes.TryDequeue(out long time))
        {
            int latency = (int)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - time);
            int before = Latency;
            Latency = latency;

            await TimedInvokeAsync(_latencyUpdatedEvent, nameof(LatencyUpdated), before, latency).ConfigureAwait(false);
        }
    }

    private async Task HandleGatewayHttpCallbackAckAsync()
    {
        await _gatewayLogger.DebugAsync("Received HttpCallbackAck").ConfigureAwait(false);
    }

    internal async Task FetchRequiredDataAsync()
    {
        // Get current user
        try
        {
            SelfUser selfUser = await ApiClient.GetSelfUserAsync().ConfigureAwait(false);
            SocketSelfUser currentUser = SocketSelfUser.Create(this, State, selfUser);
            Rest.CreateRestSelfUser(selfUser);
            ApiClient.CurrentUserId = currentUser.Id;
            Rest.CurrentUser = RestSelfUser.Create(this, selfUser);
            CurrentUser = currentUser;
            _previousSessionUser = CurrentUser;
        }
        catch (Exception ex)
        {
            Connection.CriticalError(new Exception("Processing SelfUser failed", ex));
            return;
        }

        // Download guild data
        try
        {
            RequestOptions requestOptions = new();
            List<Guild> models = [..await SocketClientHelper.GetGuildsAsync(this, null, requestOptions).FlattenAsync().ConfigureAwait(false)];
            StartupCacheFetchMode = BaseConfig.StartupCacheFetchMode;
            if (StartupCacheFetchMode is StartupCacheFetchMode.Auto)
            {
                if (models.Count >= LargeNumberOfGuildsThreshold)
                    StartupCacheFetchMode = StartupCacheFetchMode.Lazy;
                else if (models.Count >= SmallNumberOfGuildsThreshold)
                    StartupCacheFetchMode = StartupCacheFetchMode.Asynchronous;
                else
                    StartupCacheFetchMode = StartupCacheFetchMode.Synchronous;
            }

            ClientState state = new(models.Count);
            foreach (Guild guild in models)
            {
                SocketGuild socketGuild = AddGuild(guild, state);
                if (StartupCacheFetchMode is StartupCacheFetchMode.Lazy)
                {
                    if (socketGuild.IsAvailable)
                        await GuildAvailableAsync(socketGuild).ConfigureAwait(false);
                    else
                        await GuildUnavailableAsync(socketGuild).ConfigureAwait(false);
                }
            }

            State = state;

            if (StartupCacheFetchMode is StartupCacheFetchMode.Synchronous
                && state.Guilds.Count > LargeNumberOfGuildsThreshold)
            {
                await _gatewayLogger
                    .WarningAsync($"The client is in synchronous startup mode and has joined {state.Guilds.Count} guilds. "
                        + "This may cause the client to take a long time to start up with blocking the gateway, "
                        + "which may result in a timeout or socket disconnection. "
                        + "Consider using asynchronous mode or lazy mode.").ConfigureAwait(false);
            }

            _guildDownloadTask = StartupCacheFetchMode is not StartupCacheFetchMode.Lazy
                ? DownloadGuildDataAsync(state.Guilds, Connection.CancellationToken)
                : Task.CompletedTask;
            _ = Connection.CompleteAsync();

            if (StartupCacheFetchMode is StartupCacheFetchMode.Synchronous)
                await _guildDownloadTask.ConfigureAwait(false);

            await TimedInvokeAsync(_readyEvent, nameof(Ready)).ConfigureAwait(false);
            await _gatewayLogger.InfoAsync("Ready").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Connection.CriticalError(new Exception("Processing Guilds failed", ex));
            return;
        }
    }

    private async Task DownloadGuildDataAsync(IEnumerable<SocketGuild> socketGuilds, CancellationToken cancellationToken)
    {
        try
        {
            await _gatewayLogger.DebugAsync("GuildDownloader Started").ConfigureAwait(false);

            foreach (SocketGuild socketGuild in socketGuilds)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                if (!socketGuild.IsAvailable)
                    await socketGuild.UpdateAsync(new RequestOptions { CancellationToken = cancellationToken }).ConfigureAwait(false);

                if (socketGuild.IsAvailable)
                    await GuildAvailableAsync(socketGuild).ConfigureAwait(false);
                else
                    await GuildUnavailableAsync(socketGuild).ConfigureAwait(false);
            }

            await _gatewayLogger.DebugAsync("GuildDownloader Stopped").ConfigureAwait(false);

            // Download user list if enabled
            if (BaseConfig.StartupCacheFetchData.HasFlag(StartupCacheFetchData.GuildUsers))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        IEnumerable<SocketGuild> availableGuilds = Guilds
                            .Where(x => x.IsAvailable && x.HasAllMembers is not true);
                        await DownloadUsersAsync(availableGuilds, new RequestOptions
                        {
                            CancellationToken = cancellationToken
                        });
                    }
                    catch (Exception ex)
                    {
                        await _gatewayLogger.WarningAsync("Downloading users failed", ex).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            await _gatewayLogger.DebugAsync("GuildDownloader Stopped").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _gatewayLogger.ErrorAsync("GuildDownloader Errored", ex).ConfigureAwait(false);
        }
    }

    private async Task HandleReadyAsync(object? payload)
    {
        if (DeserializePayload<ReadyEvent>(payload) is not { } data) return;
        _sessionId = data.SessionId;
        _heartbeatTask = RunHeartbeatAsync(_heartbeatInterval, Connection.CancellationToken);
        await FetchRequiredDataAsync();
    }

    private async Task HandleResumedAsync()
    {
        _ = Connection.CompleteAsync();
        _heartbeatTask = RunHeartbeatAsync(_heartbeatInterval, Connection.CancellationToken);
        //Notify the client that these guilds are available again
        foreach (SocketGuild guild in State.Guilds)
        {
            if (guild.IsAvailable)
                await GuildAvailableAsync(guild).ConfigureAwait(false);
        }
        // Restore the previous sessions current user
        CurrentUser = _previousSessionUser;
        await _gatewayLogger.InfoAsync("Resumed previous session").ConfigureAwait(false);
    }

    #endregion

    #region Messages

    private async Task HandleUserMessageCreatedAsync(object? payload, string dispatch)
    {
        if (DeserializePayload<MessageCreatedEvent>(payload) is not { } data) return;
        SocketUser author = State.GetOrAddGlobalUser(data.Author.Id,
            _ => SocketGlobalUser.Create(this, State, data.Author));
        SocketUserChannel channel = GetOrCreateUserChannel(State, data.Author.Id, author);
        SocketUserMessage message = SocketUserMessage.Create(this, State, channel, author, data, dispatch);
        SocketChannelHelper.AddMessage(channel, this, message);
        await TimedInvokeAsync(_messageReceivedEvent, nameof(MessageReceived), message).ConfigureAwait(false);
    }

    private async Task HandleGroupMessageCreatedAsync(object? payload, string dispatch)
    {
        if (DeserializePayload<MessageCreatedEvent>(payload) is not { } data) return;
        if ((data.GroupId ?? data.GroupOpenId) is not { } groupId)
        {
            await LogGatewayErrorAsync(dispatch,
                "Received GroupMessageCreated with no GroupId.", payload).ConfigureAwait(false);
            return;
        }
        SocketUser author = State.GetOrAddGlobalUser(data.Author.Id,
            _ => SocketGlobalUser.Create(this, State, data.Author));
        SocketGroupChannel channel = GetOrCreateGroupChannel(State, groupId);
        SocketUserMessage message = SocketUserMessage.Create(this, State, channel, author, data, dispatch);
        SocketChannelHelper.AddMessage(channel, this, message);
        await TimedInvokeAsync(_messageReceivedEvent, nameof(MessageReceived), message).ConfigureAwait(false);
    }

    private async Task HandleDirectMessageCreatedAsync(object? payload, string dispatch)
    {
        if (DeserializePayload<ChannelMessage>(payload) is not { } data) return;
        SocketGuildUser author = State.GetOrAddGuildUser(data.Author.Id,
            _ => SocketGuildUser.Create(this, State, data.Author));
        SocketDMChannel channel = GetOrCreateDMChannel(State, data.GuildId, author);
        SocketUserMessage message = SocketUserMessage.Create(this, State, channel, author, data, dispatch);
        SocketChannelHelper.AddMessage(channel, this, message);
        await TimedInvokeAsync(_messageReceivedEvent, nameof(MessageReceived), message).ConfigureAwait(false);
    }

    private async Task HandleChannelMessageCreatedAsync(object? payload, string dispatch)
    {
        if (DeserializePayload<ChannelMessage>(payload) is not { } data) return;
        if (!_messageIdCache.TryAdd(data.Id)) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(dispatch, data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetTextChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(dispatch, data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketGuildMember author = guild.GetUser(data.Author.Id) ?? guild.AddOrUpdateUser(data.Author, data.Member);
        SocketUserMessage message = SocketUserMessage.Create(this, State, channel, author, data, dispatch);
        SocketChannelHelper.AddMessage(channel, this, message);
        await TimedInvokeAsync(_messageReceivedEvent, nameof(MessageReceived), message).ConfigureAwait(false);
    }

    private async Task HandleChannelMessageDeletedAsync(object? payload, string dispatch)
    {
        if (DeserializePayload<MessageDeletedEvent>(payload) is not { } data) return;
        if (data.Message.GuildId is not { } guildId)
        {
            await LogGatewayErrorAsync(dispatch, "Received channel message delete with no GuildId.", payload).ConfigureAwait(false);
            return;
        }
        if (GetGuild(guildId) is not { } guild)
        {
            await UnknownGuildAsync(dispatch, guildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetTextChannel(data.Message.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(dispatch, data.Message.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        await InvokeMessageDeletedAsync(channel, data, dispatch).ConfigureAwait(false);
    }

    private async Task HandleDirectMessageDeletedAsync(object? payload, string dispatch)
    {
        if (DeserializePayload<MessageDeletedEvent>(payload) is not { } data) return;
        if (data.Message.GuildId is not { } guildId)
        {
            await LogGatewayErrorAsync(dispatch, "Received direct message delete with no GuildId.", payload).ConfigureAwait(false);
            return;
        }
        if (data.Message.Author is not { } authorModel)
        {
            await UnknownUserAsync(dispatch, payload).ConfigureAwait(false);
            return;
        }
        SocketGuildUser recipient = State.GetGuildUser(authorModel.Id)
            ?? State.GetOrAddGuildUser(authorModel.Id, _ => SocketGuildUser.Create(this, State, authorModel));
        SocketDMChannel channel = GetOrCreateDMChannel(State, guildId, recipient);
        await InvokeMessageDeletedAsync(channel, data, dispatch).ConfigureAwait(false);
    }

    private async Task InvokeMessageDeletedAsync(ISocketMessageChannel channel, MessageDeletedEvent data, string dispatch)
    {
        SocketMessage? cachedMessage = channel.GetCachedMessage(data.Message.Id);
        Cacheable<IMessage, string> cacheableMessage = new(cachedMessage, data.Message.Id,
            cachedMessage is not null, () => Task.FromResult<IMessage?>(null));
        await TimedInvokeAsync(_messageDeletedEvent, nameof(MessageDeleted),
            cacheableMessage, channel, data.OpUser.Id).ConfigureAwait(false);
    }

    private async Task HandleMessageAuditPassedAsync(object? payload, string dispatch) =>
        await HandleMessageAuditAsync(payload, dispatch, MessageAuditResult.Passed).ConfigureAwait(false);

    private async Task HandleMessageAuditRejectedAsync(object? payload, string dispatch) =>
        await HandleMessageAuditAsync(payload, dispatch, MessageAuditResult.Rejected).ConfigureAwait(false);

    private async Task HandleMessageAuditAsync(object? payload, string dispatch, MessageAuditResult result)
    {
        if (DeserializePayload<MessageAuditEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(dispatch, data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetTextChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(dispatch, data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketMessageAudit audit = SocketMessageAudit.Create(channel, data, result);
        await TimedInvokeAsync(_messageAuditedEvent, nameof(MessageAudited), audit).ConfigureAwait(false);
    }

    #endregion

    #region Interactions

    private async Task HandleInteractionCreatedAsync(object? payload, string? eventId)
    {
        if (DeserializePayload<InteractionEvent>(payload) is not { } data) return;
        SocketInteraction interaction = SocketInteraction.Create(this, data, eventId);
        if (AutoAcknowledgeInteractions)
            _ = AutoAcknowledgeInteractionAsync(interaction);

        await TimedInvokeAsync(_interactionCreatedEvent, nameof(InteractionCreated), interaction).ConfigureAwait(false);
        if (interaction.Type is InteractionType.MessageButton)
            await TimedInvokeAsync(_buttonExecutedEvent, nameof(ButtonExecuted), interaction).ConfigureAwait(false);
        if (InteractionService is not null)
            await TimeoutWrap(nameof(InteractionService), () => InteractionService.ExecuteAsync(interaction))
                .ConfigureAwait(false);
    }

    private async Task AutoAcknowledgeInteractionAsync(SocketInteraction interaction)
    {
        try
        {
            await Task.Delay(InteractionAutoAcknowledgeDelay, Connection.CancellationToken).ConfigureAwait(false);
            await TryAutoAcknowledgeInteractionAsync(interaction).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TryAutoAcknowledgeInteractionAsync(SocketInteraction interaction)
    {
        try
        {
            await interaction.TryAcknowledgeAsync(InteractionResponseCode.Success).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _gatewayLogger.WarningAsync($"Failed to automatically acknowledge interaction {interaction.Id}", ex)
                .ConfigureAwait(false);
        }
    }

    #endregion

    #region Reactions

    private async Task HandleMessageReactionAddedAsync(object? payload, string dispatch) =>
        await HandleMessageReactionAsync(payload, dispatch, _reactionAddedEvent).ConfigureAwait(false);

    private async Task HandleMessageReactionRemovedAsync(object? payload, string dispatch) =>
        await HandleMessageReactionAsync(payload, dispatch, _reactionRemovedEvent).ConfigureAwait(false);

    private async Task HandleMessageReactionAsync(object? payload, string dispatch,
        AsyncEvent<Func<SocketReaction, Task>> @event)
    {
        if (DeserializePayload<MessageReactionEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(dispatch, data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetTextChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(dispatch, data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketReaction reaction = SocketReaction.Create(channel, data);
        await TimedInvokeAsync(@event, dispatch, reaction).ConfigureAwait(false);
    }

    #endregion

    #region Guilds

    private async Task HandleGuildCreatedAsync(object? payload)
    {
        if (DeserializePayload<GuildEvent>(payload) is not { } data) return;
        SocketGuild guild = AddGuild(data, State);

        Task guildDownloadTask = StartupCacheFetchMode is not StartupCacheFetchMode.Lazy
            ? DownloadGuildDataAsync([guild], Connection.CancellationToken)
            : Task.CompletedTask;
        if (StartupCacheFetchMode is StartupCacheFetchMode.Synchronous)
            await guildDownloadTask.ConfigureAwait(false);

        SocketGuildMember? user = guild.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.OperatorUserId, guild);
        await TimedInvokeAsync(_joinedGuildEvent, nameof(JoinedGuild), guild, cacheableUser).ConfigureAwait(false);
    }

    private async Task HandleGuildUpdatedAsync(object? payload)
    {
        if (DeserializePayload<GuildEvent>(payload) is not { } data) return;
        if (GetGuild(data.Id) is not { } guild)
        {
            await UnknownGuildAsync(nameof(GuildUpdated), data.Id, payload)
                .ConfigureAwait(false);
            return;
        }

        SocketGuild before = guild.Clone();
        guild.Update(State, data);

        SocketGuildMember? user = guild.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.OperatorUserId, guild);
        await TimedInvokeAsync(_guildUpdatedEvent, nameof(GuildUpdated), before, guild, cacheableUser).ConfigureAwait(false);
    }

    private async Task HandleGuildDeletedAsync(object? payload)
    {
        if (DeserializePayload<GuildEvent>(payload) is not { } data) return;
        if (State.RemoveGuild(data.Id) is not { } guild)
        {
            await UnknownGuildAsync(nameof(LeftGuild), data.Id, payload)
                .ConfigureAwait(false);
            return;
        }

        await GuildUnavailableAsync(guild).ConfigureAwait(false);
        SocketGuildMember? user = guild.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.OperatorUserId, guild);
        await TimedInvokeAsync(_leftGuildEvent, nameof(LeftGuild), guild, cacheableUser).ConfigureAwait(false);
    }

    #endregion

    #region Channels

    private async Task HandleChannelCreatedAsync(object? payload)
    {
        if (DeserializePayload<ChannelEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ChannelCreated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }

        SocketGuildChannel channel = guild.AddChannel(State, data);
        await TimedInvokeAsync(_channelCreatedEvent, nameof(ChannelCreated), channel).ConfigureAwait(false);
    }

    private async Task HandleChannelUpdatedAsync(object? payload)
    {
        if (DeserializePayload<ChannelEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ChannelCreated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetChannel(data.Id) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ChannelUpdated), data.Id, payload).ConfigureAwait(false);
            return;
        }

        SocketGuildChannel before = channel.Clone();
        channel.Update(State, data);
        SocketGuildMember? user = channel.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.OperatorUserId, guild);
        await TimedInvokeAsync(_channelUpdatedEvent, nameof(ChannelUpdated), before, channel, cacheableUser).ConfigureAwait(false);
    }

    private async Task HandleChannelDeletedAsync(object? payload)
    {
        if (DeserializePayload<ChannelEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ChannelDestroyed), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.RemoveChannel(State, data.Id) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ChannelDestroyed), data.Id, payload).ConfigureAwait(false);
            return;
        }

        SocketGuildMember? user = channel.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.OperatorUserId, guild);
        await TimedInvokeAsync(_channelDestroyedEvent, nameof(ChannelDestroyed), channel, cacheableUser).ConfigureAwait(false);
    }

    #endregion

    #region Guild Members

    private async Task HandleGuildMemberAddedAsync(object? payload)
    {
        if (DeserializePayload<GuildMemberEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(UserJoined), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (data.User is null)
        {
            await UnknownUserAsync(nameof(UserJoined), payload).ConfigureAwait(false);
            return;
        }

        SocketGuildMember user = guild.AddOrUpdateUser(data.User, data);
        guild.MemberCount++;
        SocketGuildMember? operatorUser = guild.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableOperatorUser = GetCacheableSocketGuildMember(operatorUser, data.OperatorUserId, guild);
        await TimedInvokeAsync(_userJoinedEvent, nameof(UserJoined), user, cacheableOperatorUser).ConfigureAwait(false);
    }

    private async Task HandleGuildMemberRemovedAsync(object? payload)
    {
        if (DeserializePayload<GuildMemberEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(UserLeft), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (data.User is null)
        {
            await UnknownUserAsync(nameof(UserJoined), payload).ConfigureAwait(false);
            return;
        }
        SocketGuildUser user = guild.RemoveUser(data.User.Id)
            ?? State.GetGuildUser(data.User.Id)
            ?? State.GetOrAddGuildUser(data.User.Id, _ => SocketGuildUser.Create(this, State, data.User));
        guild.MemberCount--;

        SocketGuildMember? operatorUser = guild.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableOperatorUser = GetCacheableSocketGuildMember(operatorUser, data.OperatorUserId, guild);
        await TimedInvokeAsync(_userLeftEvent, nameof(UserLeft), guild, user, cacheableOperatorUser).ConfigureAwait(false);
    }

    private async Task HandleGuildMemberUpdatedAsync(object? payload)
    {
        if (DeserializePayload<GuildMemberEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(GuildMemberUpdated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (data.User is null)
        {
            await UnknownUserAsync(nameof(GuildMemberUpdated), payload).ConfigureAwait(false);
            return;
        }

        SocketGuildMember? operatorUser = guild.GetUser(data.OperatorUserId);
        Cacheable<SocketGuildMember, ulong> cacheableOperatorUser = GetCacheableSocketGuildMember(operatorUser, data.OperatorUserId, guild);

        if (guild.GetUser(data.User.Id) is { } user)
        {
            SocketGuildMember before = user.Clone();
            user.Update(State, data.User, data);
            Cacheable<SocketGuildMember, ulong> cacheableBefore = new(before, user.Id, true, () => Task.FromResult<SocketGuildMember?>(null));
            await TimedInvokeAsync(_guildMemberUpdatedEvent, nameof(GuildMemberUpdated), cacheableBefore, user, cacheableOperatorUser).ConfigureAwait(false);
        }
        else
        {
            user = guild.AddOrUpdateUser(data.User, data);
            Cacheable<SocketGuildMember, ulong> cacheableBefore = new(null, user.Id, false, () => Task.FromResult<SocketGuildMember?>(null));
            await TimedInvokeAsync(_guildMemberUpdatedEvent, nameof(GuildMemberUpdated), cacheableBefore, user, cacheableOperatorUser).ConfigureAwait(false);
        }
    }

    #endregion

    #region Voices

    private async Task HandleAudioOrLiveChannelMemberEnterAsync(object? payload)
    {
        if (DeserializePayload<AudioOrLiveChannelMemberEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(UserConnected), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(UserConnected), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketGuildMember? user = guild.GetUser(data.UserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.UserId, guild);
        await TimedInvokeAsync(_userConnectedEvent, nameof(UserConnected), cacheableUser, channel).ConfigureAwait(false);
    }

    private async Task HandleAudioOrLiveChannelMemberExitAsync(object? payload)
    {
        if (DeserializePayload<AudioOrLiveChannelMemberEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(UserDisconnected), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(UserDisconnected), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketGuildMember? user = guild.GetUser(data.UserId);
        Cacheable<SocketGuildMember, ulong> cacheableUser = GetCacheableSocketGuildMember(user, data.UserId, guild);
        await TimedInvokeAsync(_userDisconnectedEvent, nameof(UserDisconnected), cacheableUser, channel).ConfigureAwait(false);
    }

    #endregion

    #region Audio

    private async Task HandleAudioStartedAsync(object? payload, string dispatch) =>
        await HandleAudioActionAsync(payload, dispatch, _audioStartedEvent).ConfigureAwait(false);

    private async Task HandleAudioFinishedAsync(object? payload, string dispatch) =>
        await HandleAudioActionAsync(payload, dispatch, _audioFinishedEvent).ConfigureAwait(false);

    private async Task HandleAudioOnMicAsync(object? payload, string dispatch) =>
        await HandleAudioActionAsync(payload, dispatch, _audioOnMicEvent).ConfigureAwait(false);

    private async Task HandleAudioOffMicAsync(object? payload, string dispatch) =>
        await HandleAudioActionAsync(payload, dispatch, _audioOffMicEvent).ConfigureAwait(false);

    private async Task HandleAudioActionAsync(object? payload, string dispatch,
        AsyncEvent<Func<SocketAudioAction, Task>> @event)
    {
        if (DeserializePayload<AudioActionEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(dispatch, data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetVoiceChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(dispatch, data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketAudioAction audioAction = SocketAudioAction.Create(channel, data);
        await TimedInvokeAsync(@event, dispatch, audioAction).ConfigureAwait(false);
    }

    #endregion

    #region Forums

    private async Task HandleForumThreadCreatedAsync(object? payload)
    {
        if (DeserializePayload<ForumThreadEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumThreadCreated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumThreadCreated), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketThread thread = SocketThread.Create(this, channel, data.AuthorId, data.ThreadInfo);
        await TimedInvokeAsync(_forumThreadCreatedEvent, nameof(ForumThreadCreated), thread).ConfigureAwait(false);
    }

    private async Task HandleForumThreadUpdatedAsync(object? payload)
    {
        if (DeserializePayload<ForumThreadEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumThreadUpdated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumThreadUpdated), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketThread thread = SocketThread.Create(this, channel, data.AuthorId, data.ThreadInfo);
        await TimedInvokeAsync(_forumThreadUpdatedEvent, nameof(ForumThreadUpdated), thread).ConfigureAwait(false);
    }

    private async Task HandleForumThreadDeletedAsync(object? payload)
    {
        if (DeserializePayload<ForumThreadEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumThreadDeleted), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumThreadDeleted), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketThread thread = SocketThread.Create(this, channel, data.AuthorId, data.ThreadInfo);
        await TimedInvokeAsync(_forumThreadDeletedEvent, nameof(ForumThreadDeleted), thread).ConfigureAwait(false);
    }

    private async Task HandleForumPostCreatedAsync(object? payload)
    {
        if (DeserializePayload<ForumPostEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumPostCreated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumPostCreated), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketPost post = SocketPost.Create(this, channel, data.AuthorId, data.PostInfo);
        await TimedInvokeAsync(_forumPostCreatedEvent, nameof(ForumPostCreated), post).ConfigureAwait(false);
    }

    private async Task HandleForumPostDeletedAsync(object? payload)
    {
        if (DeserializePayload<ForumPostEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumPostDeleted), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumPostDeleted), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketPost post = SocketPost.Create(this, channel, data.AuthorId, data.PostInfo);
        await TimedInvokeAsync(_forumPostDeletedEvent, nameof(ForumPostDeleted), post).ConfigureAwait(false);
    }

    private async Task HandleForumReplyCreatedAsync(object? payload)
    {
        if (DeserializePayload<ForumReplyEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumReplyCreated), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumReplyCreated), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketReply reply = SocketReply.Create(this, channel, data.AuthorId, data.ReplyInfo);
        await TimedInvokeAsync(_forumReplyCreatedEvent, nameof(ForumReplyCreated), reply).ConfigureAwait(false);
    }

    private async Task HandleForumReplyDeletedAsync(object? payload)
    {
        if (DeserializePayload<ForumReplyEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumReplyDeleted), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumReplyDeleted), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketReply reply = SocketReply.Create(this, channel, data.AuthorId, data.ReplyInfo);
        await TimedInvokeAsync(_forumReplyDeletedEvent, nameof(ForumReplyDeleted), reply).ConfigureAwait(false);
    }

    private async Task HandleForumPublishAuditResultAsync(object? payload)
    {
        if (DeserializePayload<ForumPublishAuditResultEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(nameof(ForumPublishAudited), data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(ForumPublishAudited), data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketForumAuditResult result = SocketForumAuditResult.Create(channel, data);
        await TimedInvokeAsync(_forumPublishAuditedEvent, nameof(ForumPublishAudited), result).ConfigureAwait(false);
    }

    #endregion

    #region Open Forums

    private async Task HandleOpenForumEventAsync(object? payload, string dispatch,
        AsyncEvent<Func<SocketOpenForumEvent, Task>> @event)
    {
        if (DeserializePayload<OpenForumEvent>(payload) is not { } data) return;
        if (GetGuild(data.GuildId) is not { } guild)
        {
            await UnknownGuildAsync(dispatch, data.GuildId, payload).ConfigureAwait(false);
            return;
        }
        if (guild.GetForumChannel(data.ChannelId) is not { } channel)
        {
            await UnknownChannelAsync(dispatch, data.ChannelId, payload).ConfigureAwait(false);
            return;
        }
        SocketOpenForumEvent openForumEvent = SocketOpenForumEvent.Create(channel, data);
        await TimedInvokeAsync(@event, dispatch, openForumEvent).ConfigureAwait(false);
    }

    private Task HandleOpenForumThreadCreatedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumThreadCreatedEvent);

    private Task HandleOpenForumThreadUpdatedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumThreadUpdatedEvent);

    private Task HandleOpenForumThreadDeletedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumThreadDeletedEvent);

    private Task HandleOpenForumPostCreatedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumPostCreatedEvent);

    private Task HandleOpenForumPostDeletedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumPostDeletedEvent);

    private Task HandleOpenForumReplyCreatedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumReplyCreatedEvent);

    private Task HandleOpenForumReplyDeletedAsync(object? payload, string dispatch) =>
        HandleOpenForumEventAsync(payload, dispatch, _openForumReplyDeletedEvent);

    #endregion

    #region Groups

    private async Task HandleGroupRobotAddedAsync(object? payload)
    {
        if (DeserializePayload<GroupBotEvent>(payload) is not { } data) return;
        if (GetOrCreateGroupChannel(State, data.GroupOpenid) is not { } channel)
        {
            await UnknownChannelAsync(nameof(JoinedGroup), data.GroupOpenid, payload).ConfigureAwait(false);
            return;
        }
        Cacheable<SocketUser, string> user = new(null, data.OpMemberOpenId, false, () => Task.FromResult<SocketUser?>(null));
        await TimedInvokeAsync(_joinedGroupEvent, nameof(JoinedGroup), channel, user).ConfigureAwait(false);
    }

    private async Task HandleGroupRobotRemovedAsync(object? payload)
    {
        if (DeserializePayload<GroupBotEvent>(payload) is not { } data) return;
        if (GetOrCreateGroupChannel(State, data.GroupOpenid) is not { } channel)
        {
            await UnknownChannelAsync(nameof(LeftGroup), data.GroupOpenid, payload).ConfigureAwait(false);
            return;
        }
        Cacheable<SocketUser, string> user = new(null, data.OpMemberOpenId, false, () => Task.FromResult<SocketUser?>(null));
        await TimedInvokeAsync(_leftGroupEvent, nameof(LeftGroup), channel, user).ConfigureAwait(false);
    }

    private async Task HandleGroupJoinRequestAsync(object? payload)
    {
        if (DeserializePayload<GroupJoinRequestEvent>(payload) is not { } data) return;
        SocketGroupChannel channel = GetOrCreateGroupChannel(State, data.GroupOpenid);

        GroupJoinVerifyInfo? verifyInfo = null;
        if (data.VerifyInfo is { } info)
        {
            IReadOnlyCollection<GroupJoinReviewQuestion> questions = info.ReviewQaList is { } list
                ? list.Select(x => new GroupJoinReviewQuestion(x.Question ?? string.Empty, x.Answer ?? string.Empty)).ToArray()
                : [];
            verifyInfo = new GroupJoinVerifyInfo(info.Method, info.VerifyMessage, questions);
        }

        GroupJoinRequest request = new(channel, data.JoinRequestId, data.MemberOpenId,
            data.Username ?? string.Empty, data.UnionOpenId, data.Bot, data.ApplyAt, data.ApplySource,
            data.InvitedBy is { } invitedBy && invitedBy != Guid.Empty ? invitedBy : null,
            data.RiskTips, verifyInfo);

        string? autoApprovedStrategyId = data.AutoApproved?.StrategyId;
        await TimedInvokeAsync(_groupJoinRequestedEvent, nameof(GroupJoinRequested),
            channel, request, autoApprovedStrategyId).ConfigureAwait(false);
    }

    private async Task HandleSubscribeMessageStatusAsync(object? payload)
    {
        if (DeserializePayload<SubscribeMessageStatusEvent>(payload) is not { } data) return;

        ISocketMessageChannel channel = data.GroupOpenid is { } groupId
            ? GetOrCreateGroupChannel(State, groupId)
            : GetOrCreateUserChannel(State, data.Openid ?? Guid.Empty);

        SubscribeMessageTemplateResult[] results = data.Result
            .Select(x => new QQBot.SubscribeMessageTemplateResult(x.TemplateId, x.CustomTemplateId,
                x.Op switch
                {
                    1 => SubscribeMessageAuthorization.Allowed,
                    2 => SubscribeMessageAuthorization.Rejected,
                    _ => throw new ArgumentOutOfRangeException(nameof(payload), x.Op,
                        "Unknown subscribe message authorization operation.")
                },
                x.SubscribeId ?? string.Empty, x.UpdateTs))
            .ToArray();

        await TimedInvokeAsync(_subscribeMessageStatusUpdatedEvent, nameof(SubscribeMessageStatusUpdated),
            channel, results).ConfigureAwait(false);
    }

    private async Task HandleGroupMemberAddedAsync(object? payload)
    {
        if (DeserializePayload<GroupMemberEvent>(payload) is not { } data) return;
        SocketGroupChannel channel = GetOrCreateGroupChannel(State, data.GroupOpenid);

        string? memberId = data.MemberOpenId ?? data.UserOpenId ?? data.UserId;
        if (memberId is null)
        {
            await UnknownUserAsync(nameof(GroupMemberJoined), payload).ConfigureAwait(false);
            return;
        }

        Cacheable<SocketUser, string> member = GetCacheableSocketUser(GetUser(memberId), memberId);
        string? operatorId = data.OpMemberOpenId ?? data.OperatorId;
        Cacheable<SocketUser, string>? operatorUser = operatorId is not null
            ? GetCacheableSocketUser(GetUser(operatorId), operatorId)
            : null;
        await TimedInvokeAsync(_groupMemberJoinedEvent, nameof(GroupMemberJoined), channel, member, operatorUser)
            .ConfigureAwait(false);
    }

    private async Task HandleGroupMemberRemovedAsync(object? payload)
    {
        if (DeserializePayload<GroupMemberEvent>(payload) is not { } data) return;
        SocketGroupChannel channel = GetOrCreateGroupChannel(State, data.GroupOpenid);

        string? memberId = data.MemberOpenId ?? data.UserOpenId ?? data.UserId;
        if (memberId is null)
        {
            await UnknownUserAsync(nameof(GroupMemberLeft), payload).ConfigureAwait(false);
            return;
        }

        Cacheable<SocketUser, string> member = GetCacheableSocketUser(GetUser(memberId), memberId);
        string? operatorId = data.OpMemberOpenId ?? data.OperatorId;
        Cacheable<SocketUser, string>? operatorUser = operatorId is not null
            ? GetCacheableSocketUser(GetUser(operatorId), operatorId)
            : null;
        await TimedInvokeAsync(_groupMemberLeftEvent, nameof(GroupMemberLeft), channel, member, operatorUser)
            .ConfigureAwait(false);
    }

    private async Task HandleGroupMessageRejectedAsync(object? payload)
    {
        if (DeserializePayload<GroupBotEvent>(payload) is not { } data) return;
        if (GetOrCreateGroupChannel(State, data.GroupOpenid) is not { } channel)
        {
            await UnknownChannelAsync(nameof(GroupActiveMessageRejected), data.GroupOpenid, payload).ConfigureAwait(false);
            return;
        }
        Cacheable<SocketUser, string> user = new(null, data.OpMemberOpenId, false, () => Task.FromResult<SocketUser?>(null));
        await TimedInvokeAsync(_groupActiveMessageRejectedEvent, nameof(GroupActiveMessageRejected), channel, user).ConfigureAwait(false);
    }

    private async Task HandleGroupMessageReceivedAsync(object? payload)
    {
        if (DeserializePayload<GroupBotEvent>(payload) is not { } data) return;
        if (GetOrCreateGroupChannel(State, data.GroupOpenid) is not { } channel)
        {
            await UnknownChannelAsync(nameof(GroupActiveMessageAllowed), data.GroupOpenid, payload).ConfigureAwait(false);
            return;
        }
        Cacheable<SocketUser, string> user = new(null, data.OpMemberOpenId, false, () => Task.FromResult<SocketUser?>(null));
        await TimedInvokeAsync(_groupActiveMessageAllowedEvent, nameof(GroupActiveMessageAllowed), channel, user).ConfigureAwait(false);
    }

    #endregion

    #region Users

    private async Task HandleFriendAddedAsync(object? payload)
    {
        if (DeserializePayload<UserBotAddingEvent>(payload) is not { } data) return;
        if (GetOrCreateUserChannel(State, data.OpenId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(UserAdded), data.OpenId, payload).ConfigureAwait(false);
            return;
        }

        UserChannelSource scene = data.Scene ?? UserChannelSource.Default;
        await TimedInvokeAsync(_userAddedEvent, nameof(UserAdded), channel, scene, data.SceneParam).ConfigureAwait(false);
    }

    private async Task HandleFriendRemovedAsync(object? payload)
    {
        if (DeserializePayload<UserBotEvent>(payload) is not { } data) return;
        if (GetOrCreateUserChannel(State, data.OpenId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(UserRemoved), data.OpenId, payload).ConfigureAwait(false);
            return;
        }
        await TimedInvokeAsync(_userRemovedEvent, nameof(UserRemoved), channel).ConfigureAwait(false);
    }

    private async Task HandleUserMessageRejectedAsync(object? payload)
    {
        if (DeserializePayload<UserBotEvent>(payload) is not { } data) return;
        if (GetOrCreateUserChannel(State, data.OpenId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(UserRemoved), data.OpenId, payload).ConfigureAwait(false);
            return;
        }
        await TimedInvokeAsync(_userActiveMessageRejectedEvent, nameof(UserActiveMessageRejected), channel).ConfigureAwait(false);
    }

    private async Task HandleUserMessageReceivedAsync(object? payload)
    {
        if (DeserializePayload<UserBotEvent>(payload) is not { } data) return;
        if (GetOrCreateUserChannel(State, data.OpenId) is not { } channel)
        {
            await UnknownChannelAsync(nameof(UserRemoved), data.OpenId, payload).ConfigureAwait(false);
            return;
        }
        await TimedInvokeAsync(_userActiveMessageAllowedEvent, nameof(UserActiveMessageAllowed), channel).ConfigureAwait(false);
    }

    #endregion

    #region Raising Events

    private async Task GuildAvailableAsync(SocketGuild guild)
    {
        if (guild.IsConnected) return;
        guild.IsConnected = true;
        await TimedInvokeAsync(_guildAvailableEvent, nameof(GuildAvailable), guild).ConfigureAwait(false);
    }

    private async Task GuildUnavailableAsync(SocketGuild guild)
    {
        if (!guild.IsConnected) return;
        guild.IsConnected = false;
        await TimedInvokeAsync(_guildUnavailableEvent, nameof(GuildUnavailable), guild).ConfigureAwait(false);
    }

    private async Task UnknownGuildAsync(string dispatch, ulong guildId, object? payload) =>
        await LogGatewayErrorAsync(dispatch, $"Unknown GuildId: {guildId}.", payload).ConfigureAwait(false);

    private async Task UnknownChannelAsync(string dispatch, ulong channelId, object? payload) =>
        await LogGatewayErrorAsync(dispatch, $"Unknown ChannelId: {channelId}.", payload).ConfigureAwait(false);

    private async Task UnknownChannelAsync(string dispatch, Guid channelId, object? payload) =>
        await LogGatewayErrorAsync(dispatch, $"Unknown Group ChannelId: {channelId.ToIdString()}.", payload).ConfigureAwait(false);

    private async Task UnknownUserAsync(string dispatch, object? payload) =>
        await LogGatewayErrorAsync(dispatch, $"No User in payload.", payload).ConfigureAwait(false);

    private async Task LogGatewayErrorAsync(string dispatch, string message, object? payload) =>
        await _gatewayLogger.WarningAsync($"{message} Event: {dispatch}. Payload: {SerializePayload(payload)}").ConfigureAwait(false);

    #endregion

    #region Cacheables

    private Cacheable<SocketGuildMember, ulong> GetCacheableSocketGuildMember(SocketGuildMember? value,
        ulong id, SocketGuild guild)
    {
        return new Cacheable<SocketGuildMember, ulong>(value, id, value is not null,
            async () =>
            {
                Member model = await ApiClient.GetGuildMemberAsync(guild.Id, id).ConfigureAwait(false);
                if (model.User is null) return null;
                return guild.AddOrUpdateUser(model.User, model);
            });
    }

    private Cacheable<SocketUser, string> GetCacheableSocketUser(SocketUser? value, string id)
    {
        return new Cacheable<SocketUser, string>(value, id, value is not null,
            () => Task.FromResult<SocketUser?>(null));
    }


    #endregion

    #region Helpers

    [return: NotNullIfNotNull(nameof(payload))]
    private T? DeserializePayload<T>(object? payload)
    {
        if (payload is null) return default;
        if (payload is T targetTypedObject) return targetTypedObject;
        if (payload is JsonElement jsonElement)
        {
            if (jsonElement.Deserialize<T>(_serializerOptions) is not { } deserializedFromJsonElement)
                throw new InvalidOperationException($"Failed to deserialize payload to {typeof(T).Name}");
            return deserializedFromJsonElement;
        }
        if (JsonSerializer.Deserialize<T>(SerializePayload(payload), _serializerOptions) is not { } deserializedFromJson)
            throw new InvalidOperationException($"Failed to deserialize payload to {typeof(T).Name}");
        return deserializedFromJson;
    }

    [return: NotNullIfNotNull(nameof(payload))]
    private string? SerializePayload(object? payload) =>
        payload is not null ? JsonSerializer.Serialize(payload, _serializerOptions) : null;

    #endregion
}
