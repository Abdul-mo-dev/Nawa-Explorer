using System.Text.Json.Nodes;

namespace Nawa.Core.Contracts;

/// <summary>
/// An immutable host boundary, installed by the application owner before services are created.
/// User/model arguments cannot replace it. Native personal desktops use the existing approval
/// workflow; optional multiuser hosts additionally confine operations and tool execution.
/// </summary>
public interface INawaAccessPolicy
{
    JsonObject PrepareOperation(string method, JsonObject arguments);
    JsonObject PrepareAgentInput(JsonObject arguments);
    bool AllowsAgentTool(string tool);
    JsonObject PrepareAgentTool(string tool, JsonObject arguments, string? workspace);
}
