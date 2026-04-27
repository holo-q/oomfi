namespace Oomfi.Platform.Ids;

/// <summary>Strong identity for an oomfi workflow/tab.</summary>
public readonly record struct WorkflowId(string Value)
{
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public override string ToString() => Value;

    public static WorkflowId From(string value) => new(value);
    public static WorkflowId? FromNullable(string? value) => string.IsNullOrEmpty(value) ? null : new(value);

    public static implicit operator string(WorkflowId id) => id.Value;
    public static explicit operator WorkflowId(string value) => From(value);
}
