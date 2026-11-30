using System.Text.Json;
using System.Text.RegularExpressions;

namespace Portal.Tools;

/// <summary>
/// Checks tool arguments against the JSON-schema subset Portal Tools allows: type, properties, required,
/// additionalProperties false, enum, minimum/maximum, minLength/maxLength, items/maxItems and format "portal-file".
/// </summary>
public static partial class ArgumentValidator
{
    public const string FileFormat = "portal-file";

    /// <summary>Returns null when the value fits, else a plain reason naming the field.</summary>
    /// <param name="isFileHandle">Decides whether a "portal-file" string is acceptable. Default: an "app/id" handle.</param>
    public static string? Validate(JsonElement schema, JsonElement value, Func<string, bool>? isFileHandle = null)
        => Check(schema, value, "arguments", isFileHandle ?? (s => FileRef.FromHandle(s) is not null), 0);

    /// <summary>Checks a schema itself uses only the allowed subset. Returns null when it is fine.</summary>
    public static string? CheckSchema(JsonElement schema, int depth = 0)
    {
        if (depth > 8) return "nested too deeply";
        if (schema.ValueKind != JsonValueKind.Object) return "a schema must be an object";
        var type = Json.Str(schema, "type");
        if (type is not ("object" or "string" or "integer" or "number" or "boolean" or "array")) return $"type '{type}' is not supported";
        foreach (var p in schema.EnumerateObject())
        {
            if (p.Name is not ("type" or "properties" or "required" or "additionalProperties" or "enum" or "minimum" or "maximum"
                or "minLength" or "maxLength" or "items" or "maxItems" or "format" or "description" or "accept" or "default"))
                return $"keyword '{p.Name}' is not supported";
        }
        if (type == "object")
        {
            if (!schema.TryGetProperty("additionalProperties", out var ap) || ap.ValueKind != JsonValueKind.False)
                return "every object must set additionalProperties to false";
            if (schema.TryGetProperty("properties", out var props))
            {
                if (props.ValueKind != JsonValueKind.Object) return "properties must be an object";
                foreach (var p in props.EnumerateObject())
                {
                    if (CheckSchema(p.Value, depth + 1) is { } why) return $"{p.Name}: {why}";
                }
            }
        }
        if (type == "array")
        {
            if (!schema.TryGetProperty("items", out var items)) return "an array needs items";
            if (CheckSchema(items, depth + 1) is { } why) return $"items: {why}";
        }
        return null;
    }

    private static string? Check(JsonElement schema, JsonElement value, string path, Func<string, bool> isFile, int depth)
    {
        if (depth > 8) return $"{path} is nested too deeply";
        var type = Json.Str(schema, "type");
        switch (type)
        {
            case "object":
                if (value.ValueKind != JsonValueKind.Object) return $"{path} must be an object";
                schema.TryGetProperty("properties", out var props);
                foreach (var p in value.EnumerateObject())
                {
                    if (props.ValueKind != JsonValueKind.Object || !props.TryGetProperty(p.Name, out var sub))
                        return $"{path} has an unknown field '{p.Name}'";
                    if (Check(sub, p.Value, p.Name, isFile, depth + 1) is { } why) return why;
                }
                if (schema.TryGetProperty("required", out var req) && req.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in req.EnumerateArray())
                    {
                        if (r.GetString() is { } name && !value.TryGetProperty(name, out _)) return $"{name} is required";
                    }
                }
                return null;
            case "string":
                if (value.ValueKind != JsonValueKind.String) return $"{path} must be text";
                var s = value.GetString()!;
                if (Int(schema, "minLength") is { } min && s.Length < min) return $"{path} is too short";
                if (Int(schema, "maxLength") is { } max && s.Length > max) return $"{path} is too long";
                if (Json.Str(schema, "format") == FileFormat && !isFile(s)) return $"{path} must be a file from an earlier step or one you picked";
                return CheckEnum(schema, value, path);
            case "integer":
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out _)) return $"{path} must be a whole number";
                return CheckRange(schema, value.GetDouble(), path) ?? CheckEnum(schema, value, path);
            case "number":
                if (value.ValueKind != JsonValueKind.Number) return $"{path} must be a number";
                return CheckRange(schema, value.GetDouble(), path) ?? CheckEnum(schema, value, path);
            case "boolean":
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : $"{path} must be true or false";
            case "array":
                if (value.ValueKind != JsonValueKind.Array) return $"{path} must be a list";
                if (Int(schema, "maxItems") is { } maxItems && value.GetArrayLength() > maxItems) return $"{path} has too many items";
                if (!schema.TryGetProperty("items", out var items)) return null;
                var i = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (Check(items, item, $"{path}[{i++}]", isFile, depth + 1) is { } why) return why;
                }
                return null;
            default:
                return $"{path} has an unsupported schema";
        }
    }

    private static string? CheckRange(JsonElement schema, double v, string path)
    {
        if (schema.TryGetProperty("minimum", out var min) && min.TryGetDouble(out var mn) && v < mn) return $"{path} must be at least {mn}";
        if (schema.TryGetProperty("maximum", out var max) && max.TryGetDouble(out var mx) && v > mx) return $"{path} must be at most {mx}";
        return null;
    }

    private static string? CheckEnum(JsonElement schema, JsonElement value, string path)
    {
        if (!schema.TryGetProperty("enum", out var e) || e.ValueKind != JsonValueKind.Array) return null;
        foreach (var option in e.EnumerateArray())
        {
            if (option.ValueKind == value.ValueKind && option.GetRawText() == value.GetRawText()) return null;
        }
        return $"{path} must be one of the listed choices";
    }

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;

    [GeneratedRegex(@"^[a-z][a-z0-9]*\.[a-z][a-z0-9_]{0,40}\z")]
    internal static partial Regex ToolName();
}

/// <summary>Reads and checks a manifest. A manifest with any bad tool is refused as a whole.</summary>
public static class ManifestParser
{
    public static ToolManifest Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw Bad("the manifest is not an object");
        var app = Json.Str(root, "app") ?? throw Bad("app is missing");
        if (!System.Text.RegularExpressions.Regex.IsMatch(app, @"^[a-z][a-z0-9]{0,20}\z")) throw Bad("app id is not valid");
        var protocol = root.TryGetProperty("protocol", out var pv) && pv.TryGetInt32(out var p) ? p : 1;
        if (!root.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) throw Bad("tools is missing");
        if (tools.GetArrayLength() > PortalTools.MaxTools) throw Bad("too many tools");
        var list = new List<ToolDescriptor>();
        foreach (var t in tools.EnumerateArray())
        {
            var name = Json.Str(t, "name") ?? throw Bad("a tool has no name");
            if (!ArgumentValidator.ToolName().IsMatch(name) || !name.StartsWith(app + ".", StringComparison.Ordinal))
                throw Bad($"tool name '{name}' is not valid");
            if (list.Any(x => x.Name == name)) throw Bad($"tool '{name}' is listed twice");
            var effect = SideEffects.Parse(Json.Str(t, "side_effect")) ?? throw Bad($"{name}: side_effect is missing");
            if (!t.TryGetProperty("parameters", out var schema)) throw Bad($"{name}: parameters are missing");
            if (Json.Str(schema, "type") != "object") throw Bad($"{name}: parameters must be an object schema");
            if (ArgumentValidator.CheckSchema(schema) is { } why) throw Bad($"{name}: {why}");
            List<string>? outputs = null;
            if (t.TryGetProperty("outputs", out var o) && o.ValueKind == JsonValueKind.Array)
                outputs = [.. o.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)];
            var available = !t.TryGetProperty("available", out var av) || av.ValueKind != JsonValueKind.False;
            long? maxImport = t.TryGetProperty("max_import_bytes", out var mi) && mi.TryGetInt64(out var miv) && miv > 0 ? miv : null;
            list.Add(new ToolDescriptor(name, Json.Str(t, "title") ?? name, Json.Str(t, "description") ?? "", effect, schema.Clone(),
                Json.Bool(t, "long_running"), outputs, available, maxImport));
        }
        return new ToolManifest(app, Json.Str(root, "app_name") ?? app, Json.Str(root, "app_version") ?? "", protocol, list);
    }

    public static System.Text.Json.Nodes.JsonObject ToJson(ToolManifest m)
    {
        var tools = new System.Text.Json.Nodes.JsonArray();
        foreach (var t in m.Tools)
        {
            var o = new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = t.Name,
                ["title"] = t.Title,
                ["description"] = t.Description,
                ["side_effect"] = t.SideEffect.ToWire(),
                ["long_running"] = t.LongRunning,
                ["available"] = t.Available,
                ["parameters"] = System.Text.Json.Nodes.JsonNode.Parse(t.Parameters.GetRawText()),
            };
            if (t.MaxImportBytes is { } max) o["max_import_bytes"] = max;
            if (t.Outputs is not null) o["outputs"] = new System.Text.Json.Nodes.JsonArray([.. t.Outputs.Select(x => (System.Text.Json.Nodes.JsonNode?)x)]);
            tools.Add(o);
        }
        return new System.Text.Json.Nodes.JsonObject
        {
            ["schema"] = 1,
            ["app"] = m.App,
            ["app_name"] = m.AppName,
            ["app_version"] = m.AppVersion,
            ["protocol"] = m.Protocol,
            ["tools"] = tools,
        };
    }

    private static ToolProtocolException Bad(string why) => new(ToolErrorCodes.BadRequest, "The tool list is not valid: " + why);
}
