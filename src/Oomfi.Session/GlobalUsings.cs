// Project-wide global usings for Oomfi.Session. Session persistence depends
// heavily on collection types, System.IO for disk round-trips, System.Text.Json
// for on-disk payloads, and Vibekit.Tracing for structured transition logs.
global using System;
global using System.Collections.Generic;
global using System.Collections.Immutable;
global using System.IO;
global using System.Linq;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Threading;
global using System.Threading.Tasks;
global using Vibekit.Tracing;
global using Vibekit.Nodes;
// Session reaches WorkflowGraph, NodeRegistry, and Comfy DTOs through the
// consolidated Oomfi.Platform SPI (Phase 1 of gui-is-app refactor).
global using Oomfi.Platform;
