# oomfi (C#)

ComfyUI frontend built on vibekit. Parity port of the Python oomfi at
`../../repositories/oomfi`. Port mirrors the Python module layout:

| Python | C# |
|---|---|
| `oomfi/app.py` + `app_*.py` partial mixins | `Oomfi.App/OomfiApp.cs` + partial classes |
| `oomfi/client/` | `Oomfi.Client` project |
| `oomfi/graph/` | `Oomfi.Graph` project |
| `oomfi/gui/` | `Oomfi.Gui` project |
| `oomfi/session/` | `Oomfi.Session` project |
| `oomfi/prefs/` | `Oomfi.Prefs` project |
| `oomfi/widgets/` | `Oomfi.Gui/Widgets/` |
| `oomfi/windows/` | `Oomfi.Gui/Windows/` |

## Port strategy

Three layers from `../../repositories/oomfi/AGENTS.md`:

```
vibekit → oomfi → discore
```

Stop at oomfi for now. Discore integration can happen post-parity.

1. `Oomfi.Client` first — pure async HTTP+WS, no GUI. Exercise CSnakes / Python.NET
   if any existing Python ComfyUI SDK is worth wrapping; else direct HTTP.
2. `Oomfi.Graph` second — workflow model, node registry, serialization.
3. `Oomfi.Gui` third — the node editor, properties, gallery, queue.
4. `Oomfi.App` last — composition root.

## Non-trivial ports

- `comfy_widgets.py` — prompt weighting grammar. Port to C# via plain parser.
- `node_render.py` — ComfyNodeRenderDelegate. Map onto Vibekit.Nodes.INodeGraph.
- `app_event_handlers.py` — the partial-class mixin. In C#, `partial class OomfiApp`
  across multiple files replicates the pattern.
- `client/` async websocket — Silk.NET.Input or `System.Net.WebSockets.ClientWebSocket`.
