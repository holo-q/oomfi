namespace Oomfi.Platform;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    Converters = [typeof(ComfyValueJsonConverter)])]
[JsonSerializable(typeof(ComfyValue))]
[JsonSerializable(typeof(ComfyPromptNode))]
[JsonSerializable(typeof(ComfyPromptDocument))]
// Wave 2 extends: ExecutingMessage, ProgressMessage, QueueTuple, etc.
public partial class OomfiPlatformJson : JsonSerializerContext;
