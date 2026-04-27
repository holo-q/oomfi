namespace Oomfi.Platform.Ids;

/// <summary>Strong identity for one generated image artifact.</summary>
public readonly record struct ArtifactId(string Value)
{
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public override string ToString() => Value;

    public static ArtifactId New() => new(Guid.NewGuid().ToString("N")[..10]);
    public static ArtifactId From(string value) => new(value);
    public static ArtifactId? FromNullable(string? value) => string.IsNullOrEmpty(value) ? null : new(value);

    public static implicit operator string(ArtifactId id) => id.Value;
    public static explicit operator ArtifactId(string value) => From(value);
}
