namespace QQBot.API.Gateway;

internal record GatewayDispatchPayload(string? EventId, object Payload, DispatchSequenceReceipt? Receipt);

internal record DispatchSequenceReceipt(long Generation, long ReceiptId);
