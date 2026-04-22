// Project-wide usings for Oomfi.Gui. Port of the implicit imports that each
// Python module in oomfi/windows/, oomfi/widgets/, oomfi/gui/ pulls in.
global using System;
global using System.Collections.Generic;
global using System.Collections.Immutable;
global using System.Linq;
global using System.Numerics;
global using System.Threading;
global using System.Threading.Tasks;

global using ImGuiNET;

global using Vibekit.Core;
global using Vibekit.Nodes;
global using Vibekit.Tracing;

// Alias the Oomfi-local shim as `BaseWindow` so the port reads like the
// Python code: `class Foo : BaseWindow`. See OmfiBaseWindow.cs for the
// rationale and the integration TODO that retires this shim.
global using BaseWindow = Oomfi.Gui.OmfiBaseWindow;

// Oomfi.Client + Oomfi.Graph collapsed into Oomfi.Platform during the
// gui-is-app consolidation. Phase 2 will fold this whole project into
// Oomfi.App and retire this GlobalUsings file.
global using Oomfi.Platform;

// Math aliases matching the vibekit convention.
global using Vec2 = System.Numerics.Vector2;
global using Vec3 = System.Numerics.Vector3;
global using Vec4 = System.Numerics.Vector4;
global using Mat4 = System.Numerics.Matrix4x4;
