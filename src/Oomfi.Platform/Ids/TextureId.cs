namespace Oomfi;

/// <summary>Strong identity for an uploaded renderer texture.</summary>
public readonly record struct TextureId(int Value)
{
    public bool   IsNone => Value == 0;
    public IntPtr Ptr    => new(Value);

    public override string ToString() => Value.ToString();

    public static TextureId None => new(0);
    public static TextureId From(int value) => new(value);

    public static implicit operator int(TextureId id) => id.Value;
    public static explicit operator TextureId(int value) => From(value);
}
