// Project-wide global usings for Oomfi. After the gui-is-app
// consolidation (phase 2) this file absorbs the global usings that
// previously lived in Oomfi.Gui + Oomfi.Session — the app IS the gui,
// so all window/panel/session code compiles under these namespaces.
global using System;
global using System.Collections.Generic;
global using System.Collections.Immutable;
global using System.IO;
global using System.Linq;
global using System.Numerics;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Threading;
global using System.Threading.Tasks;

global using ImGuiNET;

global using Vibekit.Core;
// Hot-reload callback contract (ReloadResult, ReloadMode) lives in the
// pure Vibekit.DevHost library. Core still owns the AppKit-coupled
// HotReloadBridge, but oomfi only names the app-facing reload contract.
global using Vibekit.DevHost;
// Chrome namespace owns the Notifier + INotifier contract that AppNet,
// AppDndHandlers, OomfiApp, WorkflowSessionOps etc. inject. Single source
// of truth — the pair of Oomfi-local INotifier stubs that predated this
// import have been deleted.
global using Vibekit.Core.Chrome;
global using Vibekit.Nodes;
global using Vibekit.Tracing;
// Absorbed from the dissolved Oomfi.Prefs GlobalUsings — Prefs tabs use
// IPrefTab from Vibekit.Platform.Preferences and PrefsRegistry from
// Vibekit.Platform.Storage.
global using Vibekit.Platform.Preferences;
global using Vibekit.Platform.Storage;

// Platform SPI — NodeRegistry, WorkflowGraph, Comfy DTOs, render delegate.
global using Oomfi.Platform;

// Oomfi windows inherit Platform.Windows.BaseWindow directly. The
// short `BaseWindow` alias preserves the Python reading experience
// (`class Foo : BaseWindow`) without the extra per-project shim. Ctor
// pattern: `: base(app, "Title")` where app is an IAppContext.
global using BaseWindow = Vibekit.Platform.Windows.BaseWindow;

// Prefs-tab helpers (EditorTab._commit_logged_pref_edit) pass the
// row_*-returned result around under the oomfi-local name ``PrefEditResult``.
// Python has no distinct type — it's the same EditResult returned by the
// vibekit row widgets. Alias keeps EditorTab.cs readable without inventing
// a parallel record; if a true oomfi-specific variant is ever needed, the
// alias gets replaced by a real class and call sites stay stable.
global using PrefEditResult = Vibekit.Platform.Preferences.EditResult;

// Math aliases matching the vibekit convention.
global using Vec2 = System.Numerics.Vector2;
global using Vec3 = System.Numerics.Vector3;
global using Vec4 = System.Numerics.Vector4;
global using Mat4 = System.Numerics.Matrix4x4;
