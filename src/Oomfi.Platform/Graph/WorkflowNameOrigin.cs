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
    Explicit
}

/// <summary>
/// String payload for <see cref="WorkflowNameOrigin"/> that matches the
/// Python <c>StrEnum</c> values verbatim. Keeping the mapping explicit
/// avoids surprises if <see cref="System.Enum.ToString"/> changes or a
/// serializer uses a different convention.
/// </summary>
public static class WorkflowNameOrigins
{
    public const string DEFAULT_VALUE  = "default";
    public const string AUTO_VALUE     = "auto";
    public const string EXPLICIT_VALUE = "explicit";

    public static string ToSerial(this WorkflowNameOrigin origin) => origin switch
    {
        WorkflowNameOrigin.Default  => DEFAULT_VALUE,
        WorkflowNameOrigin.Auto     => AUTO_VALUE,
        WorkflowNameOrigin.Explicit => EXPLICIT_VALUE,
        var _                       => EXPLICIT_VALUE
    };

    public static WorkflowNameOrigin FromSerial(string? raw) => raw switch
    {
        DEFAULT_VALUE  => WorkflowNameOrigin.Default,
        AUTO_VALUE     => WorkflowNameOrigin.Auto,
        EXPLICIT_VALUE => WorkflowNameOrigin.Explicit,
        var _         => WorkflowNameOrigin.Explicit
    };
}
