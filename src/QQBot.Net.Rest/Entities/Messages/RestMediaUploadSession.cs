namespace QQBot.Rest;

internal sealed class RestMediaUploadSession : IMediaUploadSession
{
    private readonly IMediaUploadChannel _channel;
    private readonly BaseQQBotClient _client;
    private readonly MediaUploadDescriptor _descriptor;
    private readonly Dictionary<int, MediaUploadPart> _partsByIndex;
    private readonly HashSet<int> _confirmedParts = [];
    private readonly Dictionary<int, Task> _confirmingParts = [];
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _completionGate = new(1, 1);

    public string UploadId { get; }
    public long BlockSize { get; }
    public IReadOnlyList<MediaUploadPart> Parts { get; }
    public MediaUploadConfiguration Configuration { get; }

    public RestMediaUploadSession(IMediaUploadChannel channel, BaseQQBotClient client, MediaUploadDescriptor descriptor,
        string uploadId, long blockSize, IReadOnlyList<MediaUploadPart> parts, MediaUploadConfiguration configuration)
    {
        _channel = channel;
        _client = client;
        _descriptor = descriptor;
        UploadId = uploadId;
        BlockSize = blockSize;
        Parts = parts;
        Configuration = configuration;
        _partsByIndex = parts.ToDictionary(x => x.Index);
    }

    public async Task ConfirmPartAsync(MediaUploadPartCompletion completion, RequestOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(completion);
        if (!_partsByIndex.TryGetValue(completion.Index, out MediaUploadPart? part)
            || part.Length != completion.Length)
            throw new ArgumentException("The completion does not match a prepared upload part.", nameof(completion));

        Task confirmationTask;
        TaskCompletionSource? completionSource = null;
        lock (_stateLock)
        {
            if (_confirmedParts.Contains(completion.Index))
                return;
            if (_confirmingParts.TryGetValue(completion.Index, out Task? inProgress))
            {
                confirmationTask = inProgress;
            }
            else
            {
                completionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                confirmationTask = completionSource.Task;
                _confirmingParts.Add(completion.Index, confirmationTask);
            }
        }

        if (completionSource is not null)
        {
            try
            {
                await MediaUploadHelper.ConfirmPartAsync(_channel, _client, UploadId, completion, options)
                    .ConfigureAwait(false);
                lock (_stateLock)
                {
                    _confirmedParts.Add(completion.Index);
                    _confirmingParts.Remove(completion.Index);
                }
                completionSource.TrySetResult();
            }
            catch (Exception exception)
            {
                lock (_stateLock)
                    _confirmingParts.Remove(completion.Index);
                if (exception is OperationCanceledException canceled)
                    completionSource.TrySetCanceled(canceled.CancellationToken);
                else
                    completionSource.TrySetException(exception);
            }
        }

        await confirmationTask.ConfigureAwait(false);
    }

    public async Task<MediaUploadResult> CompleteAsync(MediaUploadCompletionOptions? completionOptions = null,
        RequestOptions? options = null)
    {
        await _completionGate.WaitAsync(options?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                if (_confirmedParts.Count != Parts.Count)
                    throw new InvalidOperationException("All upload parts must be confirmed before completing the upload.");
            }
            return await MediaUploadHelper.CompleteAsync(_channel, _client, _descriptor, UploadId,
                    completionOptions ?? new MediaUploadCompletionOptions(), options)
                .ConfigureAwait(false);
        }
        finally
        {
            _completionGate.Release();
        }
    }
}
