// Project-wide imports for Oomfi.Prefs. See CONVENTIONS.md — these mirror
// the Vibekit project convention of global usings + file-scoped namespaces.
global using System;
global using System.Collections.Generic;
global using System.Linq;
global using ImGuiNET;
// Vibekit.Abstractions was dissolved — its types were absorbed by Vibekit.Core
// (interfaces) and Vibekit.Platform (ThemePrefs). Core covers everything this
// project consumed from the old Abstractions namespace.
global using Vibekit.Core;
global using Vibekit.Platform.Preferences;
global using Vibekit.Platform.Storage;
global using Vibekit.Tracing;
