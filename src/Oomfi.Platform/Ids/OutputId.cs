namespace Oomfi;

/// <summary>Strong identity for one generated preview/output image.</summary>
public readonly record struct OutputId(string Value)
{
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public override string ToString() => Value;

    public static OutputId New() => new(Guid.NewGuid().ToString("N")[..10]);
    public static OutputId From(string value) => new(value);
    public static OutputId? FromNullable(string? value) => string.IsNullOrEmpty(value) ? null : new(value);

    public static implicit operator string(OutputId id) => id.Value;
    public static explicit operator OutputId(string value) => From(value);
}
