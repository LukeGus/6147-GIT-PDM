using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Json.Schema;

namespace Pdm.Portal.Indexing;

// Checks meta files with the schema from the same commit (cached by the schema's blob id).
public sealed class MetaValidator
{
    private readonly ConcurrentDictionary<string, JsonSchema> _schemas = new();

    public JsonSchema? Schema(string blobOid, byte[] data)
    {
        return _schemas.GetOrAdd(blobOid, _ =>
        {
            var opts = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
            return JsonSchema.FromText(Encoding.UTF8.GetString(data), opts);
        });
    }

    // Returns null when the file is good, else a short reason.
    public static string? Check(JsonSchema? schema, JsonElement meta, string cadPath)
    {
        if (schema != null)
        {
            var r = schema.Evaluate(meta, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!r.IsValid)
            {
                var first = r.Details?.Where(d => d.Errors is { Count: > 0 })
                    .Select(d => $"{d.InstanceLocation}: {d.Errors!.Values.First()}").FirstOrDefault();
                return "does not match the meta schema" + (first == null ? "" : $" ({first})");
            }
        }
        if (meta.TryGetProperty("path", out var p) && p.GetString() != cadPath)
            return $"says path {p.GetString()} but sits at {cadPath}";
        if (meta.TryGetProperty("kind", out var k) && VaultPaths.KindFromPath(cadPath) is var kind && kind != "other" && k.GetString() != kind)
            return $"says kind {k.GetString()} but the file is a {kind}";
        return null;
    }
}
