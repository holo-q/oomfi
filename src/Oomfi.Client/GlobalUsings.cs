// Project-wide global usings for Oomfi.Client. Matches the conventions from
// /home/nuck/holoq/repo-kit/CONVENTIONS.md: keep TraceLogger reachable
// everywhere in the assembly so subsystems can just write
// `static readonly TraceLogger _trace = TraceLogger.Get("comfy.client");`
// without a per-file using.
global using System;
global using System.Collections.Generic;
global using System.Collections.Immutable;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using Vibekit.Tracing;
