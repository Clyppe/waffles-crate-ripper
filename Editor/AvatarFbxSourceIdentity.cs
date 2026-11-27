using System;
using System.Collections.Generic;
using System.Linq;

namespace Waffles.CrateRipper
{
    // Persist one identity per prefab, rather than copying discovery aliases
    // back into the next report. The caller supplies metadata groups from the
    // most specific saved report first, followed by SDK-name fallbacks.
    internal static class AvatarFbxSourceIdentity
    {
        internal static List<AvatarFbxSource> Deduplicate(IEnumerable<AvatarFbxSource> sources)
        {
            return (sources ?? Enumerable.Empty<AvatarFbxSource>()).Where(source => source != null)
                .Select(source => new AvatarFbxSource {
                    Name = source.Name,
                    RelativePrefab = (source.RelativePrefab ?? "").Replace('\\', '/')
                })
                .GroupBy(source => source.RelativePrefab, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderBy(NamePriority)
                    .ThenBy(source => source.Name ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(source => source.Name ?? "", StringComparer.Ordinal)
                    .ThenBy(source => source.RelativePrefab, StringComparer.Ordinal).First())
                .OrderBy(source => source.RelativePrefab, StringComparer.OrdinalIgnoreCase)
                .ThenBy(source => source.RelativePrefab, StringComparer.Ordinal).ToList();
        }

        internal static List<AvatarFbxSource> MergePreferred(IEnumerable<IEnumerable<AvatarFbxSource>> groups)
        {
            var selected = new Dictionary<string, AvatarFbxSource>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups ?? Enumerable.Empty<IEnumerable<AvatarFbxSource>>())
                foreach (var source in Deduplicate(group))
                    if (!selected.ContainsKey(source.RelativePrefab)) selected.Add(source.RelativePrefab, source);
            return Deduplicate(selected.Values);
        }

        private static int NamePriority(AvatarFbxSource source)
        {
            if (string.IsNullOrWhiteSpace(source.Name)) return 2;
            // A legacy aggregate report can contain both the crate title and
            // the SDK-discovered internal prefab filename. Prefer the title.
            // Use string operations so malformed metadata is still left for
            // the planner's path validation, without throwing during discovery.
            string file = source.RelativePrefab.Substring(source.RelativePrefab.LastIndexOf('/') + 1);
            if (file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) file = file.Substring(0, file.Length - 7);
            return string.Equals(source.Name, file, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }
    }
}
