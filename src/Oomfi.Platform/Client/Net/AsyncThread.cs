namespace Oomfi.Platform;

/// <summary>
/// Fire-and-forget async runner. Python counterpart:
/// <c>imgui_vibekit.utilities.async_thread.run()</c> which hands an awaitable
/// to a dedicated background event loop.
///
/// In the C# port this collapses to <see cref="Task.Run(Func{Task})"/>: the
/// runtime already owns a managed thread pool, and we don't need a separate
/// asyncio loop. Kept as a named facade so call sites still read
/// <c>AsyncThread.Run(async () =&gt; ...)</c>, preserving the intent that the
/// operation is detached from the caller's synchronization context.
///
/// TODO[integration]: if a sibling worker ports
/// <c>imgui_vibekit.utilities.async_thread</c> with additional semantics
/// (e.g. single-threaded dispatcher, tracing wrapper), reroute this through
/// that canonical implementation.
/// </summary>
public static class AsyncThread
{
    private static readonly TraceLogger _trace = TraceLogger.Get("async_thread");

    public static void Run(Func<Task> work)
    {
        _ = Task.Run(async () =>
        {
            try { await work(); }
            catch (Exception e) { _trace.TraceErr("async_thread.unhandled", e.Message); }
        });
    }
}
