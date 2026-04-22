namespace Oomfi.Platform;

// Tiny SPI seam for workflow (de)serialization. Graph load/save shouldn't
// hardcode a concrete ComfyUI registry — an embedder may want to plug a
// custom type catalog, a testing stub, or a frozen snapshot. NodeRegistry
// implements this; WorkflowGraph consumes it. Keeps Graph decoupled from
// Client in principle even though they now share the Oomfi.Platform assembly.
//
// User architectural take: "Graph ser/de shouldn't hardcode ComfyClient;
// NodeRegistry can implement it." — this interface is that seam.
public interface INodeTypeProvider
{
    NodeTypeDef? GetNodeType(string typeId);
    IReadOnlyList<NodeTypeDef> GetAllTypes();
}
