#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Frc6147.Pdm.Core.Vault
{
    internal static class ReleaseRequirements
    {
        internal static IEnumerable<string> Missing(
            IEnumerable<(string Name, string Process, bool Configuration)> fields,
            IDictionary<string, string> file,
            IEnumerable<KeyValuePair<string, IDictionary<string, string>>>? configurations)
        {
            foreach (var config in WithFileFallback(file, configurations))
            {
                var process = Value(config.Value, "Process") ?? Value(file, "Process");
                foreach (var field in fields)
                {
                    if (!string.Equals(field.Process, process, StringComparison.OrdinalIgnoreCase)) continue;
                    var value = (field.Configuration ? Value(config.Value, field.Name) : null) ?? Value(file, field.Name);
                    if (value != null) continue;
                    var location = config.Key.Length == 0 ? "" : " for configuration " + config.Key;
                    yield return "Fill in " + field.Name + location + " when Process is " + process + ".";
                }
            }
        }

        internal static IEnumerable<KeyValuePair<string, IDictionary<string, string>>> WithFileFallback(
            IDictionary<string, string> file, IEnumerable<KeyValuePair<string, IDictionary<string, string>>>? configurations) =>
            (configurations ?? Enumerable.Empty<KeyValuePair<string, IDictionary<string, string>>>())
                .DefaultIfEmpty(new KeyValuePair<string, IDictionary<string, string>>("", file));

        internal static string? Value(IDictionary<string, string> properties, string name) =>
            properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
    }
}
