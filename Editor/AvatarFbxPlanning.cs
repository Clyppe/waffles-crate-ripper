using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Waffles.CrateRipper
{
    [Serializable]
    public sealed class AvatarFbxSource
    {
        public string Name;
        public string RelativePrefab;
    }

    public sealed class AvatarFbxJob
    {
        public string PrefabAssetPath;
        public string OutputFbxPath;
    }

    // This planner accepts only roots already identified as avatar crates (or
    // explicitly chosen by the user). It never scans dependency prefabs, opens
    // Unity objects, touches files, or infers avatars from a character-like name.
    internal static class AvatarFbxPlanning
    {
        public static List<AvatarFbxJob> Plan(IEnumerable<AvatarFbxSource> roots,
            string outputFolder, IEnumerable<string> occupiedFbxOrMetaPaths, List<string> warnings)
        {
            if (warnings == null) throw new ArgumentNullException(nameof(warnings));
            var folder = (outputFolder ?? "").Replace('\\', '/').TrimEnd('/');
            if (!(folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal)) || !SafeRelativePath(folder))
                throw new ArgumentException("Avatar FBX output must be a scoped folder inside Assets.", nameof(outputFolder));
            string fbxFolder = folder + "/FBX";
            var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in occupiedFbxOrMetaPaths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrEmpty(existing)) continue;
                var path = existing.Replace('\\', '/');
                if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) path = path.Substring(0, path.Length - 5);
                if (!path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) continue;
                // A caller may supply filenames from its target directory, or
                // complete Unity/OS paths. All comparisons use the same lexical
                // absolute form; no existing file needs to be opened.
                if (path.IndexOf('/') < 0 && path.IndexOf(':') < 0) path = fbxFolder + "/" + path;
                try { occupied.Add(CanonicalFilePath(path)); }
                catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException)
                { warnings.Add("Ignored an invalid occupied FBX path: " + existing); }
            }

            var candidates = new List<AvatarFbxSource>();
            foreach (var root in roots ?? Enumerable.Empty<AvatarFbxSource>())
            {
                if (root == null)
                {
                    warnings.Add("Avatar FBX export skipped a missing avatar root descriptor.");
                    continue;
                }
                var path = (root.RelativePrefab ?? "").Replace('\\', '/');
                if (!SafeRelativePath(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("Avatar FBX export skipped an unsafe or non-prefab root: " + (root.RelativePrefab ?? "(missing path)"));
                    continue;
                }
                candidates.Add(new AvatarFbxSource { Name = root.Name, RelativePrefab = path });
            }

            var jobs = new List<AvatarFbxJob>();
            var seen = new Dictionary<string, AvatarFbxSource>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in candidates.OrderBy(r => r.RelativePrefab, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.RelativePrefab, StringComparer.Ordinal)
                .ThenBy(r => r.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Name ?? "", StringComparer.Ordinal))
            {
                if (seen.TryGetValue(root.RelativePrefab, out var prior))
                {
                    if (!string.Equals(prior.Name ?? "", root.Name ?? "", StringComparison.OrdinalIgnoreCase))
                        warnings.Add("Avatar FBX aliases share " + prior.RelativePrefab + ": kept title '" +
                            (prior.Name ?? "") + "'; also referenced as '" + (root.Name ?? "") + "'. Exported once.");
                    continue;
                }
                seen.Add(root.RelativePrefab, root);
                string name = SourceCatalog.FolderName(root.Name);
                string output = fbxFolder + "/" + name + ".fbx";
                int suffix = 2;
                while (!occupied.Add(CanonicalFilePath(output)))
                    output = fbxFolder + "/" + name + " (" + suffix++ + ").fbx";
                jobs.Add(new AvatarFbxJob {
                    // ProjectSource exports keep their Assets/ or Packages/
                    // prefix. It is part of the recovered relative tree.
                    PrefabAssetPath = folder + "/" + root.RelativePrefab,
                    OutputFbxPath = output
                });
            }
            return jobs;
        }

        private static string CanonicalFilePath(string path)
        { return Path.GetFullPath(path).Replace('\\', '/'); }

        private static bool SafeRelativePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith("/", StringComparison.Ordinal) ||
                path.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|', '\0' }) >= 0 || path.Any(c => c < 32) || Path.IsPathRooted(path)) return false;
            return path.Split('/').All(part => part.Length != 0 && part != "." && part != ".." &&
                !part.EndsWith(".", StringComparison.Ordinal) && !part.EndsWith(" ", StringComparison.Ordinal));
        }
    }
}
