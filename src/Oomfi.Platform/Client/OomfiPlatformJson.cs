namespace Oomfi.Platform;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    Converters = [typeof(ComfyValueJsonConverter)])]
[JsonSerializable(typeof(ComfyValue))]
[JsonSerializable(typeof(ComfyPromptNode))]
[JsonSerializable(typeof(ComfyPromptDocument))]
[JsonSerializable(typeof(ComfyQueueResponse))]
[JsonSerializable(typeof(QueueStatus))]
[JsonSerializable(typeof(QueueItem))]
[JsonSerializable(typeof(ComfyObjectInfoResponse))]
[JsonSerializable(typeof(ComfyHistoryResponse))]
[JsonSerializable(typeof(HistoryEntry))]
[JsonSerializable(typeof(HistoryStatus))]
[JsonSerializable(typeof(ComfyPromptStatusResponse))]
[JsonSerializable(typeof(ComfyExecInfo))]
[JsonSerializable(typeof(ComfyUploadImageResponse))]
[JsonSerializable(typeof(SystemStats))]
[JsonSerializable(typeof(DeviceInfo))]
[JsonSerializable(typeof(ComfyWsMessage))]
[JsonSerializable(typeof(ExecutingMessage))]
[JsonSerializable(typeof(ProgressMessage))]
[JsonSerializable(typeof(ExecutedMessage))]
[JsonSerializable(typeof(StatusMessage))]
[JsonSerializable(typeof(ExecutionStartMessage))]
[JsonSerializable(typeof(ExecutionErrorMessage))]
[JsonSerializable(typeof(ExecutionCachedMessage))]
[JsonSerializable(typeof(ExecutionSuccessMessage))]
[JsonSerializable(typeof(ExecutionInterruptedMessage))]
[JsonSerializable(typeof(UnknownWsMessage))]
public partial class OomfiPlatformJson : JsonSerializerContext;
