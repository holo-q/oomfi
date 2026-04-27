namespace Oomfi.Platform.Ids;

/// <summary>Strong identity for a workflow node.</summary>
public readonly record struct NodeId(string Value)
{
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public override string ToString() => Value;

    public static NodeId From(string value) => new(value);
    public static NodeId? FromNullable(string? value) => string.IsNullOrEmpty(value) ? null : new(value);

    public static implicit operator string(NodeId id) => id.Value;
    public static explicit operator NodeId(string value) => From(value);
}
