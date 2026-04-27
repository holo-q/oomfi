namespace Oomfi.Platform.Ids;

/// <summary>Strong identity for a ComfyUI prompt/run.</summary>
public readonly record struct PromptId(string Value)
{
    /// <summary>Sentinel for outputs not yet bound to a prompt run.</summary>
    public static readonly PromptId Empty = new(string.Empty);

    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public override string ToString() => Value;

    public static PromptId From(string value) => new(value);
    public static PromptId? FromNullable(string? value) => string.IsNullOrEmpty(value) ? null : new(value);

    public static implicit operator string(PromptId id) => id.Value;
    public static explicit operator PromptId(string value) => From(value);
}
