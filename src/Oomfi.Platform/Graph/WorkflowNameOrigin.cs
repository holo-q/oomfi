namespace Oomfi.Platform;

/// <summary>
/// Whether the tab label is still system-managed or has been claimed by an
/// explicit source such as file open/restore.
///
/// <para>Mirrors Python <c>StrEnum</c>: serialized values are the exact
/// lowercase strings so session payloads survive a round-trip unchanged.</para>
/// </summary>
public enum WorkflowNameOrigin
{
    Default,
    Auto,
    Explicit,
}

/// <summary>
/// String payload for <see cref="WorkflowNameOrigin"/> that matches the
/// Python <c>StrEnum</c> values verbatim. Keeping the mapping explicit
/// avoids surprises if <see cref="System.Enum.ToString"/> changes or a
/// serializer uses a different convention.
/// </summary>
public static class WorkflowNameOrigins
{
    public const string DefaultValue  = "default";
    public const string AutoValue     = "auto";
    public const string ExplicitValue = "explicit";

    public static string ToSerial(this WorkflowNameOrigin origin) => origin switch
    {
        WorkflowNameOrigin.Default  => DefaultValue,
        WorkflowNameOrigin.Auto     => AutoValue,
        WorkflowNameOrigin.Explicit => ExplicitValue,
        _                           => ExplicitValue,
    };

    public static WorkflowNameOrigin FromSerial(string? raw) => raw switch
    {
        DefaultValue  => WorkflowNameOrigin.Default,
        AutoValue     => WorkflowNameOrigin.Auto,
        ExplicitValue => WorkflowNameOrigin.Explicit,
        _             => WorkflowNameOrigin.Explicit,
    };
}
