using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;

namespace Waffles.CrateRipper
{
    [Serializable]
    public sealed class PrefabDependencyRecoveryReport
    {
        public int indexedAssets;
        public int copiedAssets;
        public List<string> copiedPaths = new List<string>();
        public List<string> missingGuids = new List<string>();
        public List<string> warnings = new List<string>();
    }

    /// <summary>Gathers only exact missing references from a supplied complete export into a private staging folder.</summary>
    public static class PrefabDependencyRecovery
    {
        private static readonly Regex OwnGuid = new Regex(@"(?m)^guid[ \t]*:[ \t]*([0-9a-fA-F]{32})\b", RegexOptions.Compiled);
        private static readonly Regex YamlGuid = new Regex(@"\bguid[ \t]*:[ \t]*([0-9a-fA-F]{32})\b", RegexOptions.Compiled);
        private static readonly Regex JsonGuid = new Regex(@"""guid""\s*:\s*""([0-9a-fA-F]{32})""", RegexOptions.Compiled);
        private static readonly Regex Include = new Regex(@"(?m)^[ \t]*#[ \t]*include(?:_with_pragmas)?[ \t]*""([^""\r\n]+)""", RegexOptions.Compiled);
        private static readonly HashSet<string> ShaderExtensions = new HashSet<string>(new[] { ".shader", ".hlsl", ".cginc", ".compute", ".glsl" }, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> JsonExtensions = new HashSet<string>(new[] { ".shadergraph", ".shadersubgraph", ".gltf" }, StringComparer.OrdinalIgnoreCase);
        private static readonly string[] SidecarExtensions = { ".resS", ".resource", ".resources", ".streamingResource", ".bin" };

        private sealed class Entry
        {
            internal string source;
            internal string relative;
            internal string guid;
            internal bool folder;
            internal bool external;
        }

        public static PrefabDependencyRecoveryReport Recover(string stageRoot, string externalAssetsRoot,
            CancellationToken cancellation = default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            stageRoot = Root(stageRoot, "A private prefab staging folder is required.");
            externalAssetsRoot = Root(externalAssetsRoot, "Choose the complete exported Assets folder.");
            if (!string.Equals(Path.GetFileName(externalAssetsRoot), "Assets", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(externalAssetsRoot, "Assets")))
                externalAssetsRoot = Root(Path.Combine(externalAssetsRoot, "Assets"), "Choose the complete exported Assets folder.");
            if (Inside(stageRoot, externalAssetsRoot) || Inside(externalAssetsRoot, stageRoot))
                throw new ArgumentException("The dependency export and private staging folder must be separate, non-overlapping folders.");
            var report = new PrefabDependencyRecoveryReport();
            var staged = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var stagedGuids = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in WalkFiles(stageRoot, false, report, cancellation))
            {
                cancellation.ThrowIfCancellationRequested();
                if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                var entry = new Entry { source = path, relative = Relative(stageRoot, path) };
                entry.guid = MetadataGuid(path + ".meta");
                staged.Add(entry.relative, entry);
                AddStagedGuid(stagedGuids, entry);
            }
            // Unity folders can also be referenced by GUID. Keep their metadata,
            // while never treating a folder as an instruction to copy its contents.
            foreach (var meta in WalkFiles(stageRoot, false, report, cancellation, "*.meta"))
            {
                var folder = meta.Substring(0, meta.Length - 5);
                if (!Directory.Exists(folder)) continue;
                var entry = new Entry { source = folder, relative = Relative(stageRoot, folder), guid = MetadataGuid(meta), folder = true };
                staged[entry.relative] = entry;
                AddStagedGuid(stagedGuids, entry);
            }

            var index = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
            bool indexed = false;
            Action ensureIndex = () =>
            {
                if (indexed) return;
                var gate = new object();
                // Enumerate only metadata, rather than stat-ing every texture,
                // mesh and audio payload in a full game export. Four readers
                // bound memory and open handles while overlapping small reads.
                Parallel.ForEach(WalkFiles(externalAssetsRoot, true, report, cancellation, "*.meta"),
                    new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellation }, meta =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var path = meta.Substring(0, meta.Length - 5);
                        FileAttributes attributes;
                        try { attributes = File.GetAttributes(path); }
                        catch (FileNotFoundException) { return; }
                        catch (DirectoryNotFoundException) { return; }
                        if ((attributes & FileAttributes.ReparsePoint) != 0) return;
                        var guid = MetadataGuid(meta, true);
                        if (string.IsNullOrEmpty(guid)) return;
                        var entry = new Entry { source = path, relative = "Assets/" + Relative(externalAssetsRoot, path), guid = guid,
                            folder = (attributes & FileAttributes.Directory) != 0, external = true };
                        lock (gate)
                        {
                            List<Entry> candidates;
                            if (!index.TryGetValue(guid, out candidates)) index[guid] = candidates = new List<Entry>();
                            candidates.Add(entry);
                            report.indexedAssets++;
                        }
                    });
                indexed = true;
            };

            var queue = new Queue<Entry>(staged.Values.OrderBy(e => e.relative, StringComparer.Ordinal));
            var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plan = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            Action<Entry> add = entry =>
            {
                Entry old;
                if (stagedGuids.TryGetValue(entry.guid ?? "", out old))
                {
                    if (!string.Equals(old.relative, entry.relative, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Duplicate dependency GUID " + entry.guid + ": " + old.relative + " and " + entry.relative);
                    queue.Enqueue(old);
                    return;
                }
                List<Entry> guidCandidates;
                if (!string.IsNullOrEmpty(entry.guid)) ensureIndex();
                if (!string.IsNullOrEmpty(entry.guid) && index.TryGetValue(entry.guid, out guidCandidates) && guidCandidates.Count != 1)
                    throw new InvalidDataException("Ambiguous exported GUID " + entry.guid + ": " + string.Join(", ", guidCandidates.Select(e => e.relative)));
                if (staged.TryGetValue(entry.relative, out old))
                    throw new InvalidDataException("Dependency path collision at " + entry.relative + ". The existing staged asset has a different GUID; no name-based substitution was made.");
                if (plan.TryGetValue(entry.relative, out old))
                {
                    if (!string.Equals(old.source, entry.source, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Two dependency assets require the same staged path: " + entry.relative);
                    return;
                }
                AssertSafeParents(externalAssetsRoot, entry.source);
                plan.Add(entry.relative, entry);
                if (!string.IsNullOrEmpty(entry.guid)) stagedGuids.Add(entry.guid, entry);
                queue.Enqueue(entry);
            };

            while (queue.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var entry = queue.Dequeue();
                if (!scanned.Add(entry.relative)) continue;
                if (entry.external)
                {
                    // Folder import settings are dependencies of the selected
                    // files, and their own metadata may have object references.
                    var parent = Slash(Path.GetDirectoryName(entry.relative));
                    while (parent.StartsWith("Assets/", StringComparison.Ordinal))
                    {
                        var source = PathInside(externalAssetsRoot, parent.Substring("Assets/".Length));
                        if (File.Exists(source + ".meta") && !staged.ContainsKey(parent) && !plan.ContainsKey(parent))
                            add(new Entry { source = source, relative = parent, guid = MetadataGuid(source + ".meta"), folder = true, external = true });
                        parent = Slash(Path.GetDirectoryName(parent));
                    }
                }
                var text = entry.folder ? null : ReadDependencyText(entry.source);
                var metadata = File.Exists(entry.source + ".meta") ? File.ReadAllText(entry.source + ".meta") : null;
                foreach (var guid in References(text).Concat(References(metadata)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (Builtin(guid) || stagedGuids.ContainsKey(guid)) continue;
                    ensureIndex();
                    List<Entry> candidates;
                    if (!index.TryGetValue(guid, out candidates)) { missing.Add(guid); continue; }
                    if (candidates.Count != 1)
                        throw new InvalidDataException("Ambiguous exported GUID " + guid + ": " + string.Join(", ", candidates.Select(e => e.relative)) + ". Remove the duplicate GUIDs from the source export before recovery.");
                    add(candidates[0]);
                    missing.Remove(guid);
                }
                if (entry.folder) continue;
                foreach (var extension in SidecarExtensions)
                    AddPath(entry, entry.relative + extension, stageRoot, externalAssetsRoot, staged, plan, queue, add, report, false);
                var assetExtension = Path.GetExtension(entry.relative);
                if (text != null && ShaderExtensions.Contains(assetExtension))
                    foreach (Match match in Include.Matches(text))
                        AddLinkedPath(entry, match.Groups[1].Value, stageRoot, externalAssetsRoot, staged, plan, queue, add, report, false);
                if (text != null && assetExtension.Equals(".gltf", StringComparison.OrdinalIgnoreCase))
                    foreach (Match match in Regex.Matches(text, @"""uri""\s*:\s*""([^""]+)"""))
                        AddLinkedPath(entry, match.Groups[1].Value, stageRoot, externalAssetsRoot, staged, plan, queue, add, report, true);
                foreach (var contents in new[] { text, metadata }.Where(v => v != null))
                    foreach (var linked in StreamingPaths(contents))
                        AddLinkedPath(entry, linked, stageRoot, externalAssetsRoot, staged, plan, queue, add, report, true);
            }

            CopyPlan(stageRoot, plan.Values, report, cancellation);
            report.missingGuids.AddRange(missing.OrderBy(g => g, StringComparer.Ordinal));
            report.warnings.Sort(StringComparer.Ordinal);
            return report;
        }

        private static void AddLinkedPath(Entry owner, string linked, string stageRoot, string externalRoot,
            Dictionary<string, Entry> staged, Dictionary<string, Entry> plan, Queue<Entry> queue, Action<Entry> add,
            PrefabDependencyRecoveryReport report, bool warnMissing)
        {
            linked = (linked ?? "").Trim().Trim('"', '\'').Replace('\\', '/');
            if (linked.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
            var archive = linked.StartsWith("archive:/", StringComparison.OrdinalIgnoreCase);
            if (archive) linked = linked.Substring("archive:/".Length).TrimStart('/');
            if (linked.Length == 0 || linked.Contains(":") || linked.StartsWith("/", StringComparison.Ordinal)) return;
            string relative;
            if (linked.StartsWith("Assets/", StringComparison.Ordinal) || linked.StartsWith("Packages/", StringComparison.Ordinal)) relative = linked;
            else if (archive) relative = "Assets/" + linked;
            else
            {
                var logical = Path.GetFullPath(Path.Combine(stageRoot, Path.GetDirectoryName(owner.relative) ?? "", linked));
                if (!Inside(stageRoot, logical)) return;
                relative = Relative(stageRoot, logical);
            }
            if (AddPath(owner, relative, stageRoot, externalRoot, staged, plan, queue, add, report, false)) return;
            // An explicitly export-root-relative path is also exact. Do not search
            // other folders for a matching basename or a similarly named file.
            if (!archive && !linked.StartsWith("Assets/", StringComparison.Ordinal) &&
                !linked.StartsWith("Packages/", StringComparison.Ordinal) && linked.Contains("/") &&
                AddPath(owner, "Assets/" + linked, stageRoot, externalRoot, staged, plan, queue, add, report, false)) return;
            if (warnMissing) AddWarning(report, "Missing linked resource " + linked + " — " + owner.relative);
        }

        private static bool AddPath(Entry owner, string relative, string stageRoot, string externalRoot,
            Dictionary<string, Entry> staged, Dictionary<string, Entry> plan, Queue<Entry> queue, Action<Entry> add,
            PrefabDependencyRecoveryReport report, bool unused)
        {
            Entry existing;
            if (staged.TryGetValue(relative, out existing)) { queue.Enqueue(existing); return true; }
            if (plan.ContainsKey(relative)) return true;
            if (!relative.StartsWith("Assets/", StringComparison.Ordinal)) return false;
            var source = PathInside(externalRoot, relative.Substring("Assets/".Length));
            if (!File.Exists(source)) return false;
            if (IsLink(source)) throw new IOException("Linked dependency files are not followed: " + relative);
            add(new Entry { source = source, relative = relative, guid = MetadataGuid(source + ".meta"), external = true });
            return true;
        }

        private static void CopyPlan(string stageRoot, IEnumerable<Entry> entries, PrefabDependencyRecoveryReport report, CancellationToken token)
        {
            var ordered = entries.OrderBy(e => e.relative, StringComparer.Ordinal).ToArray();
            foreach (var entry in ordered)
            {
                var destination = PathInside(stageRoot, entry.relative);
                AssertSafeParents(stageRoot, destination);
                if ((!entry.folder && (File.Exists(destination) || Directory.Exists(destination))) || File.Exists(destination + ".meta"))
                    throw new IOException("Staged dependency destination already exists: " + entry.relative);
            }
            var copiedFiles = new List<string>();
            try
            {
                foreach (var entry in ordered)
                {
                    token.ThrowIfCancellationRequested();
                    var destination = PathInside(stageRoot, entry.relative);
                    Directory.CreateDirectory(entry.folder ? destination : Path.GetDirectoryName(destination));
                    if (!entry.folder) { File.Copy(entry.source, destination, false); copiedFiles.Add(destination); }
                    if (File.Exists(entry.source + ".meta")) { File.Copy(entry.source + ".meta", destination + ".meta", false); copiedFiles.Add(destination + ".meta"); }
                    if (!entry.folder) { report.copiedAssets++; report.copiedPaths.Add(entry.relative); }
                }
            }
            catch
            {
                foreach (var path in copiedFiles.AsEnumerable().Reverse()) if (File.Exists(path)) File.Delete(path);
                throw;
            }
        }

        private static IEnumerable<string> References(string value)
        {
            if (value == null) yield break;
            foreach (Match match in YamlGuid.Matches(value)) yield return match.Groups[1].Value.ToLowerInvariant();
            // Shader Graph embeds JSON object references in escaped JSON strings.
            for (int i = 0; i < 3; i++) value = value.Replace("\\\"", "\"");
            foreach (Match match in JsonGuid.Matches(value)) yield return match.Groups[1].Value.ToLowerInvariant();
        }

        private static IEnumerable<string> StreamingPaths(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var header = Regex.Match(lines[i], @"^([ \t]*)(?:m_StreamData|m_StreamingInfo|_streamingInfo|streamingInfo|StreamingInfo|m_Resource|m_StreamingResource|m_StreamingData)[ \t]*:[ \t]*(.*)$");
                if (!header.Success) continue;
                var contents = new StringBuilder(header.Groups[2].Value);
                for (int j = i + 1; j < lines.Length; j++)
                {
                    var indent = lines[j].TakeWhile(char.IsWhiteSpace).Count();
                    if (!string.IsNullOrWhiteSpace(lines[j]) && indent <= header.Groups[1].Value.Length) break;
                    contents.Append('\n').Append(lines[j]);
                }
                foreach (Match match in Regex.Matches(contents.ToString(), @"\b(?:path|m_Path|m_Source|source|m_ResourcePath)[ \t]*:[ \t]*(""(?:[^""\\]|\\.)*""|'(?:[^']|'')*'|[^,}\r\n]*)"))
                {
                    var linked = match.Groups[1].Value.Trim().Trim('"', '\'');
                    if (SidecarExtensions.Contains(Path.GetExtension(linked), StringComparer.OrdinalIgnoreCase)) yield return linked;
                }
            }
        }

        private static string ReadDependencyText(string path)
        {
            var extension = Path.GetExtension(path);
            if (ShaderExtensions.Contains(extension) || JsonExtensions.Contains(extension)) return File.ReadAllText(path);
            using (var stream = File.OpenRead(path))
            {
                var header = new byte[128];
                int count = stream.Read(header, 0, header.Length);
                var text = Encoding.UTF8.GetString(header, 0, count).TrimStart('\ufeff', ' ', '\t', '\r', '\n');
                if (!text.StartsWith("%YAML", StringComparison.Ordinal) && !text.StartsWith("--- !u!", StringComparison.Ordinal)) return null;
            }
            return File.ReadAllText(path);
        }

        private static string MetadataGuid(string meta, bool knownRegularFile = false)
        {
            if (!knownRegularFile)
            {
                if (!File.Exists(meta)) return null;
                if (IsLink(meta)) throw new IOException("Linked metadata files are not followed: " + meta);
            }
            using (var reader = new StreamReader(File.OpenRead(meta), Encoding.UTF8, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var match = OwnGuid.Match(line);
                    if (match.Success) return match.Groups[1].Value.ToLowerInvariant();
                }
            }
            return null;
        }

        private static void AddStagedGuid(Dictionary<string, Entry> index, Entry entry)
        {
            if (string.IsNullOrEmpty(entry.guid)) return;
            Entry old;
            if (index.TryGetValue(entry.guid, out old) && old.relative != entry.relative)
                throw new InvalidDataException("Duplicate staged GUID " + entry.guid + ": " + old.relative + " and " + entry.relative);
            index[entry.guid] = entry;
        }

        private static IEnumerable<string> WalkFiles(string root, bool skipLinkedDirectories, PrefabDependencyRecoveryReport report, CancellationToken token, string pattern = "*")
        {
            var queue = new Queue<string>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var directory = queue.Dequeue();
                if (IsLink(directory))
                {
                    if (!skipLinkedDirectories) throw new IOException("The private staging folder contains a linked directory: " + directory);
                    AddWarning(report, "Skipped linked export directory: " + directory);
                    continue;
                }
                foreach (var file in Directory.EnumerateFiles(directory, pattern))
                {
                    token.ThrowIfCancellationRequested();
                    if (IsLink(file)) { AddWarning(report, "Skipped linked asset file: " + file); continue; }
                    yield return file;
                }
                foreach (var child in Directory.EnumerateDirectories(directory)) queue.Enqueue(child);
            }
        }

        private static string Root(string path, string message)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException(message);
            var root = Path.GetFullPath(LongPathIO.Logical(path)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            if (IsLink(root)) throw new IOException("Choose a real folder, not a linked directory: " + root);
            return root;
        }

        private static bool Builtin(string guid) { return guid.StartsWith("0000000000000000", StringComparison.Ordinal); }
        private static string Slash(string path) { return (path ?? "").Replace('\\', '/'); }
        private static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        private static bool Inside(string root, string path)
        {
            return string.Equals(root, path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        private static string Relative(string root, string path)
        {
            if (!Inside(root, path) || string.Equals(root, path, StringComparison.OrdinalIgnoreCase)) throw new IOException("Asset path is outside its source folder: " + path);
            return Slash(path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        private static string PathInside(string root, string relative)
        {
            if (Path.IsPathRooted(relative)) throw new IOException("A dependency path must be relative.");
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (!Inside(root, full) || string.Equals(root, full, StringComparison.OrdinalIgnoreCase)) throw new IOException("A dependency path escapes its source folder: " + relative);
            return full;
        }
        private static void AssertSafeParents(string root, string path)
        {
            if (!Inside(root, path)) throw new IOException("Dependency escaped its source folder.");
            for (var current = path; current != null && Inside(root, current); current = Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && IsLink(current)) throw new IOException("Linked dependency paths are not followed: " + current);
        }
        private static void AddWarning(PrefabDependencyRecoveryReport report, string warning)
        {
            if (!report.warnings.Contains(warning)) report.warnings.Add(warning);
        }
    }
}
