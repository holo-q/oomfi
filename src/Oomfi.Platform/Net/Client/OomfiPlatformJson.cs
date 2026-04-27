using Oomfi.Platform.Graph;
using Oomfi.Platform.Net.Http.Results;
using Oomfi.Platform.Net.Http.Schema;
using Oomfi.Platform.Net.Http.State;
using Oomfi.Platform.Net.Ws.Messages;

namespace Oomfi.Platform.Net.Client;

// IncludeFields=true lets the source generator pick up public fields alongside
// properties, which is necessary now that QueueItem/HistoryEntry/NodeInputDef
// use the lowerCamelCase-field convention. SnakeCaseLower still converts the
// C# identifier, so `promptId` and `PromptId` both serialize as `prompt_id`:
// wire shape is unchanged.
[JsonSourceGenerationOptions(
     PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
     DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
     IncludeFields = true,
     Converters = [typeof(ComfyValueJsonConverter)]),
 JsonSerializable(typeof(ComfyValue)),
 JsonSerializable(typeof(ComfyPromptNode)),
 JsonSerializable(typeof(ComfyPromptDocument)),
 JsonSerializable(typeof(ComfyQueueResponse)),
 JsonSerializable(typeof(QueueStatus)),
 JsonSerializable(typeof(QueueItem)),
 JsonSerializable(typeof(ComfyObjectInfoResponse)),
 JsonSerializable(typeof(ComfyHistoryResponse)),
 JsonSerializable(typeof(HistoryEntry)),
 JsonSerializable(typeof(HistoryStatus)),
 JsonSerializable(typeof(ComfyPromptStatusResponse)),
 JsonSerializable(typeof(ComfyExecInfo)),
 JsonSerializable(typeof(ComfyUploadImageResponse)),
 JsonSerializable(typeof(SystemStats)),
 JsonSerializable(typeof(DeviceInfo)),
 JsonSerializable(typeof(ComfyWsMessage)),
 JsonSerializable(typeof(ExecutingMessage)),
 JsonSerializable(typeof(ProgressMessage)),
 JsonSerializable(typeof(ExecutedMessage)),
 JsonSerializable(typeof(StatusMessage)),
 JsonSerializable(typeof(ExecutionStartMessage)),
 JsonSerializable(typeof(ExecutionErrorMessage)),
 JsonSerializable(typeof(ExecutionCachedMessage)),
 JsonSerializable(typeof(ExecutionSuccessMessage)),
 JsonSerializable(typeof(ExecutionInterruptedMessage)),
 JsonSerializable(typeof(UnknownWsMessage))]
public partial class OomfiPlatformJson : JsonSerializerContext;
