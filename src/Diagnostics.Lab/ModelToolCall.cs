using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diagnostics.Lab;

record ModelToolCall(string Id,string Name,string Arguments)
{
    public static ModelToolCall[] Read(JsonElement requested,HashSet<string> ids)
    {
        return requested.EnumerateArray().Select(call =>
        {
            if(call.ValueKind!=JsonValueKind.Object || !call.TryGetProperty("id",out var id) ||
                id.ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()) || !ids.Add(id.GetString()!) ||
                !call.TryGetProperty("type",out var type) || type.ValueKind!=JsonValueKind.String || type.GetString()!="function" ||
                !call.TryGetProperty("function",out var function) || function.ValueKind!=JsonValueKind.Object ||
                !function.TryGetProperty("name",out var name) || name.ValueKind!=JsonValueKind.String ||
                !function.TryGetProperty("arguments",out var args) || args.ValueKind!=JsonValueKind.String)
                throw new InvalidDataException("Invalid model tool call.");
            return new ModelToolCall(id.GetString()!,name.GetString()!,args.GetString()!);
        }).ToArray();
    }

    public static JsonObject Message(JsonElement message,JsonElement requested) => new()
    {
        ["role"]="assistant",
        ["content"]=message.TryGetProperty("content",out var content)?content.GetString():null,
        ["tool_calls"]=JsonNode.Parse(requested.GetRawText())
    };
}
