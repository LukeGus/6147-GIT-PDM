using System.Text.Json;
using System.Text.Json.Nodes;
using Frc6147.Pdm.Core.Vault;
using Pdm.Portal.Data;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Workflow;

internal static class ReleaseCard
{
    internal static void Check(JsonDocument? rules, FileVersion version, string kind, string revision)
    {
        if (rules == null || !rules.RootElement.TryGetProperty("properties", out var fields)) return;
        var applicable = fields.EnumerateArray()
            .Where(p => p.GetProperty("appliesTo").EnumerateArray().Any(k => k.GetString() == kind)).ToList();
        if (applicable.Count == 0) return;
        if (version.Meta == null || version.MetaError != null)
            throw new PortalProblem(409, "Check in a valid data card before releasing.");
        var meta = MetaInfo.Parse(JsonNode.Parse(version.Meta.RootElement.GetRawText())!);
        var file = meta.Properties;
        var configurations = meta.Configurations
            .Select(c => new KeyValuePair<string, IDictionary<string, string>>(c.Name, c.Properties)).ToArray();
        var problems = new List<string>();
        foreach (var field in applicable.Where(p => p.GetProperty("requiredAtCheckIn").GetBoolean() ||
                                                   p.GetProperty("requiredAtRelease").GetBoolean()))
        {
            var name = field.GetProperty("name").GetString()!;
            if (field.GetProperty("level").GetString() == "configuration")
            {
                foreach (var config in ReleaseRequirements.WithFileFallback(file, configurations))
                {
                    if (ReleaseRequirements.Value(config.Value, name) != null || ReleaseRequirements.Value(file, name) != null) continue;
                    problems.Add(config.Key.Length == 0 ? $"Fill in {name}." : $"Fill in {name} for configuration {config.Key}.");
                }
            }
            else if (name == "Revision")
            {
                if (ReleaseRequirements.Value(file, name) != revision)
                    problems.Add("Release from the 6147 tab to set the drawing and model revision.");
            }
            else if (ReleaseRequirements.Value(file, name) == null)
            {
                problems.Add($"Fill in {name}.");
            }
        }
        problems.AddRange(ReleaseRequirements.Missing(applicable
            .Where(p => p.TryGetProperty("requiredForReleaseProcess", out _))
            .Select(p => (p.GetProperty("name").GetString()!, p.GetProperty("requiredForReleaseProcess").GetString()!,
                p.GetProperty("level").GetString() == "configuration")), file, configurations));
        if (problems.Count > 0) throw new PortalProblem(409, string.Join("\n", problems));
    }
}
