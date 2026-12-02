using System.Text.Json.Nodes;
using CursorAssistant.Core.Actions;

namespace CursorAssistant.Models;

/// <summary>
/// Translates catalog tools to provider definitions. Provider APIs only allow
/// <c>[A-Za-z0-9_-]</c> in tool names, so <c>browser.open_url</c> travels as <c>browser_open_url</c>
/// and is mapped back before the request reaches the permission controller.
/// </summary>
public sealed class ToolNameMap
{
    private readonly Dictionary<string, string> _wireToCatalog = new(StringComparer.Ordinal);

    public ToolNameMap(IEnumerable<ToolDescriptor> tools)
    {
        foreach (ToolDescriptor tool in tools)
        {
            _wireToCatalog[ToWire(tool.Name)] = tool.Name;
        }
    }

    public static string ToWire(string catalogName) => catalogName.Replace('.', '_');

    /// <summary>Maps a wire name back; unknown names pass through unchanged and are refused downstream.</summary>
    public string ToCatalog(string wireName) => _wireToCatalog.TryGetValue(wireName, out string? name) ? name : wireName;
}

public static class ToolSchemas
{
    /// <summary>A JSON Schema object for the tool's arguments. All catalog arguments are strings.</summary>
    public static JsonObject Parameters(ToolDescriptor tool)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (ArgumentSpec argument in tool.Arguments)
        {
            properties[argument.Name] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = argument.Description,
            };
            if (argument.Required)
            {
                required.Add(argument.Name);
            }
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false,
        };
    }
}
