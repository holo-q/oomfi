namespace Oomfi;

/// <summary>
/// ComfyUI server preferences.
///
/// Only needs the <see cref="ServerConfig"/> section — no app reference
/// required. Port of Python
/// <c>oomfi.prefs.tabs.server_tab.ServerTab</c>.
/// </summary>
public sealed class ServerTab : IPrefTab
{
    public string TabId    => "server";
    public string TabIcon  => "server";
    public string TabLabel => "Server";

    private readonly ServerConfig _server;

    public ServerTab(ServerConfig server)
    {
        _server = server;
    }

    public IReadOnlyList<PrefTabGroup> PrefGroups() =>
    [
        new PrefTabGroup(PrefTabGroupKind.Extension, Gui),
    ];

    public void Gui()
    {
        var prefs    = _server;
        var defaults = new ServerConfig();

        // TODO[integration]: see PerformanceTab — same pref_editor helpers.
        if (PrefEditor.BeginTable("server", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Connection");

            PrefEditor.CommitPrefEdit(
                PrefEditor.RowText("Address",
                    prefs.Address, defaults.Address, "srv_addr",
                    tip: "ComfyUI server address (host:port)"),
                prefs, nameof(prefs.Address));
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowCheckbox("Auto Connect",
                    prefs.AutoConnect, defaults.AutoConnect, "srv_auto",
                    tip: "Connect on startup"),
                prefs, nameof(prefs.AutoConnect));

            PrefEditor.EndTable();
        }
    }
}
