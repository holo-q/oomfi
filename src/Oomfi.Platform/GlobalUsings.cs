// Project-wide global usings for Oomfi.Platform. Union of the former
// Oomfi.Client / Oomfi.Graph / Oomfi.Gui GlobalUsings — the three projects
// have now been folded into a single embeddable SPI assembly, so the unions
// of their collection/IO/JSON/ImGui/Vibekit imports all live here.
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
// Chrome (toast-style notifier + its INotifier seam) is the cross-project
// contract QueueController / ModelCatalog / WorkflowSessionOps depend on.
// Previously we kept two placeholder INotifier copies here and in Oomfi/;
// both folded into Vibekit.Core.Chrome.INotifier now.
global using Vibekit.Core.Chrome;
global using Vibekit.Nodes;
global using Vibekit.Tracing;

// Math aliases matching the vibekit convention.
global using Vec2 = System.Numerics.Vector2;
global using Vec3 = System.Numerics.Vector3;
global using Vec4 = System.Numerics.Vector4;
global using Mat4 = System.Numerics.Matrix4x4;
