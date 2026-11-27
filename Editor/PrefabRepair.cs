using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;

namespace Waffles.CrateRipper
{
    [Serializable]
    public sealed class PrefabRepairReport
    {
        public string sourcePrefab;
        public string outputFolder;
        public string prefabPath;
        public string dependencySource;
        public PrefabDependencyRecoveryReport dependencyRecovery;
        public RecoveryReport recovery;
        public List<string> warnings = new List<string>();
    }

    /// <summary>Editor-thread entry point. Originals are read; only new copies are repaired.</summary>
    public static class PrefabRepair
    {
        public const string OutputRoot = "Assets/FIXED PREFABS";
        public const string DependencySourcePreference = "Waffles.CrateRipper.PrefabDependencyAssets";
        private static readonly HashSet<string> NativeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".asset", ".prefab", ".mat", ".anim", ".controller", ".overridecontroller", ".playable",
            ".physicmaterial", ".physicsmaterial2d", ".terrainlayer", ".rendertexture", ".cubemap", ".mesh", ".lighting"
        };

        public static bool IsPrefab(GameObject prefab)
        {
            var path = prefab == null ? "" : AssetDatabase.GetAssetPath(prefab);
            return path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                (path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal));
        }

        private sealed class Plan
        {
            internal string Source, Stage, Job, Destination, ExternalAssets;
            internal List<string> Dependencies;
            internal HashSet<string> OwnedShaderGuids;
            internal Dictionary<string, ScriptBinding> Scripts;
            internal Dictionary<string, ShaderBinding> Shaders;
            internal PrefabDependencyRecoveryReport ExternalRecovery;
        }

        public static PrefabRepairReport Fix(GameObject prefab, CancellationToken cancellation = default(CancellationToken), string externalAssetsRoot = null)
        {
            var plan = Prepare(prefab, cancellation, externalAssetsRoot);
            return Finish(plan, Recover(plan, cancellation), cancellation);
        }

        public static async Task<PrefabRepairReport> FixAsync(GameObject prefab, CancellationToken cancellation = default(CancellationToken), string externalAssetsRoot = null)
        {
            var plan = Prepare(prefab, cancellation, externalAssetsRoot);
            var recovered = await Task.Run(() => Recover(plan, cancellation), cancellation);
            return Finish(plan, recovered, cancellation);
        }

        private static Plan Prepare(GameObject prefab, CancellationToken cancellation, string externalAssetsRoot)
        {
            if (!IsPrefab(prefab)) throw new ArgumentException("Choose a saved .prefab asset from the Project window.");
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode before fixing a prefab.");
            cancellation.ThrowIfCancellationRequested();
            var source = AssetDatabase.GetAssetPath(prefab);
            var dependencies = AssetDatabase.GetDependencies(source, true).ToList();
            var job = Path.GetFullPath(Path.Combine("Library", "CrateRipper", "PrefabFix-" + Guid.NewGuid().ToString("N")));
            var stage = UnityBindings.StageProjectCrate(new CrateEntry { LocalPrefabPath = source }, job);
            GatherShaderIncludes(stage, dependencies, cancellation);
            NormalizeBinaryCopies(stage, dependencies, cancellation);
            var destination = NewDestination(Path.GetFileNameWithoutExtension(source));

            // A working project shader belongs to the gathered asset set. Reusing
            // that same GUID would leave the fixed material dependent on its source.
            var ownedShaderGuids = new HashSet<string>(dependencies.Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) &&
                    (p.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase)))
                .Select(AssetDatabase.AssetPathToGUID), StringComparer.OrdinalIgnoreCase);
            var shaders = UnityBindings.Shaders().Where(pair => !ownedShaderGuids.Contains(pair.Value.Guid))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            return new Plan { Source = source, Stage = stage, Job = job, Destination = destination, Dependencies = dependencies,
                OwnedShaderGuids = ownedShaderGuids, Scripts = UnityBindings.Scripts(), Shaders = shaders,
                ExternalAssets = externalAssetsRoot ?? EditorPrefs.GetString(DependencySourcePreference, "") };
        }

        private static RecoveryReport Recover(Plan plan, CancellationToken cancellation)
        {
            PrefabDependencyRecoveryReport external = null;
            if (!string.IsNullOrWhiteSpace(plan.ExternalAssets))
            {
                external = PrefabDependencyRecovery.Recover(plan.Stage, plan.ExternalAssets, cancellation);
                plan.ExternalRecovery = external;
                plan.Dependencies.AddRange(external.copiedPaths);
            }
            var recovery = RecoveryPipeline.Import(plan.Stage, plan.Destination, plan.Source, true, plan.Scripts, plan.Shaders, cancellation);
            if (external != null) recovery.warnings.AddRange(external.warnings);
            RewriteShaderIncludes(plan.Destination, plan.Dependencies);
            RewriteGraphReferences(plan.Stage, plan.Destination, plan.Dependencies);
            return recovery;
        }

        private static PrefabRepairReport Finish(Plan plan, RecoveryReport recovery, CancellationToken cancellation)
        {
            var destination = plan.Destination;
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            cancellation.ThrowIfCancellationRequested();
            recovery.recoveredMaterials = MaterialShaderRecovery.RepairFolder(destination, plan.OwnedShaderGuids);
            var result = new PrefabRepairReport {
                sourcePrefab = plan.Source, outputFolder = destination, prefabPath = destination + "/" + plan.Source,
                dependencySource = plan.ExternalAssets, dependencyRecovery = plan.ExternalRecovery, recovery = recovery
            };
            foreach (var path in recovery.prefabs)
            {
                var copy = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (copy == null) { result.warnings.Add("Unity could not load " + path); continue; }
                var missing = copy.GetComponentsInChildren<Transform>(true).Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
                if (missing > 0) result.warnings.Add(path + ": " + missing + " components still need their original script or SDK installed.");
            }
            result.warnings.AddRange(recovery.missingScripts);
            result.warnings.AddRange(recovery.missingAssetReferences);
            if (plan.ExternalRecovery != null) result.warnings.AddRange(plan.ExternalRecovery.warnings);
            if (recovery.quarantinedFiles.Count > 0)
                result.warnings.Add("Some unreadable assets were retained in _QuarantinedAssets; see recovery-report.json.");
            if (AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath) != null)
            {
                foreach (var path in AssetDatabase.GetDependencies(result.prefabPath, true))
                {
                    if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith(destination + "/", StringComparison.Ordinal)) continue;
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    if (extension == ".cs" || extension == ".dll" || extension == ".asmdef" || extension == ".asmref") continue;
                    result.warnings.Add("External asset still required: " + path + ". Its source is unavailable or this reference needs manual repair.");
                }
            }
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { destination }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material != null && (material.shader == null || ShaderUtil.ShaderHasError(material.shader)))
                    result.warnings.Add("Material shader still needs repair: " + path + ". See shader-repair-report.txt.");
            }
            CleanupCompletedJob(plan.Job, result.warnings);
            WriteReports(result);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            return result;
        }

        private static void CleanupCompletedJob(string job, List<string> warnings)
        {
            try
            {
                var root = Path.GetFullPath(Path.Combine("Library", "CrateRipper")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var target = Path.GetFullPath(job);
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                    !Regex.IsMatch(Path.GetFileName(target), @"^PrefabFix-[0-9a-f]{32}$"))
                    throw new IOException("Unexpected prefab staging path.");
                // Refuse links before deleting this operation's generated tree.
                foreach (var directory in Directory.EnumerateDirectories(target, "*", SearchOption.AllDirectories).Concat(new[] { target }))
                    if ((new DirectoryInfo(directory).Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Prefab staging contains a linked directory.");
                Directory.Delete(target, true);
            }
            catch (Exception error) { warnings.Add("Temporary asset copies remain in " + job + ": " + error.Message); }
        }

        private static string NewDestination(string name)
        {
            name = SourceCatalog.FolderName(name);
            var path = OutputRoot + "/" + name;
            for (int suffix = 2; Directory.Exists(path) || File.Exists(path) || File.Exists(path + ".meta"); suffix++)
                path = OutputRoot + "/" + name + " (" + suffix + ")";
            return path;
        }

        private static void NormalizeBinaryCopies(string stage, IEnumerable<string> dependencies, CancellationToken token)
        {
            // Binary Unity objects cannot have GUIDs safely patched as raw bytes.
            // Ask Unity to serialize private copies as text; original assets and
            // project serialization settings are never changed.
            var binary = dependencies.Where(p => NativeExtensions.Contains(Path.GetExtension(p)) &&
                File.Exists(Path.Combine(stage, p)) && !IsYaml(Path.Combine(stage, p))).ToArray();
            if (binary.Length == 0) return;
            var temporary = "Assets/__WafflesPrefabFix_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(temporary));
            try
            {
                foreach (var path in binary)
                {
                    token.ThrowIfCancellationRequested();
                    var copy = temporary + "/" + Guid.NewGuid().ToString("N") + Path.GetExtension(path);
                    var originalIds = LocalObjectIds(path);
                    if (originalIds.Count == 0) throw new IOException("Unity cannot read " + path + ". Restore its missing script or asset before fixing this prefab.");
                    if (!AssetDatabase.CopyAsset(path, copy)) throw new IOException("Could not stage a private copy of " + path);
                    AssetDatabase.ForceReserializeAssets(new[] { copy }, ForceReserializeAssetsOptions.ReserializeAssets);
                    if (!IsYaml(copy)) throw new IOException("Unity could not convert the private copy to text: " + path +
                        ". Project serialization mode: " + EditorSettings.serializationMode + ". Original assets and project settings are unchanged.");
                    if (!originalIds.SetEquals(LocalObjectIds(copy)))
                        throw new IOException("Unity changed subasset identities while serializing " + path + ". The original is untouched; no fixed prefab was imported.");
                    File.Copy(copy, Path.Combine(stage, path), true);
                }
            }
            finally
            {
                // This exact generated path is owned by this operation only.
                AssetDatabase.DeleteAsset(temporary);
            }
        }

        private static HashSet<string> LocalObjectIds(string path)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                if (asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string _, out long id))
                    result.Add(id + ":" + asset.GetType().FullName);
            return result;
        }

        private static bool IsYaml(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                var header = new byte[8];
                int count = stream.Read(header, 0, header.Length);
                return Encoding.UTF8.GetString(header, 0, count).TrimStart('\uFEFF').StartsWith("%YAML", StringComparison.Ordinal);
            }
        }

        private static void RewriteShaderIncludes(string destination, IEnumerable<string> dependencies)
        {
            var paths = new HashSet<string>(dependencies, StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
            {
                var extension = Path.GetExtension(file).ToLowerInvariant();
                if (extension != ".shader" && extension != ".hlsl" && extension != ".cginc" && extension != ".compute") continue;
                var text = File.ReadAllText(file);
                var updated = Regex.Replace(text, @"(?m)(^[ \t]*#[ \t]*(?:include|include_with_pragmas)[ \t]*"")([^""\r\n]+)("")", match =>
                    paths.Contains(match.Groups[2].Value) ? match.Groups[1].Value + destination + "/" + match.Groups[2].Value + match.Groups[3].Value : match.Value);
                if (updated != text) File.WriteAllText(file, updated, new UTF8Encoding(false));
            }
        }

        private static void GatherShaderIncludes(string stage, List<string> dependencies, CancellationToken token)
        {
            var seen = new HashSet<string>(dependencies, StringComparer.Ordinal);
            var queue = new Queue<string>(dependencies);
            var project = Path.GetFullPath(Directory.GetParent(Application.dataPath).FullName).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            while (queue.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var path = queue.Dequeue();
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension != ".shader" && extension != ".hlsl" && extension != ".cginc" && extension != ".compute") continue;
                var source = UnityBindings.PhysicalAssetPath(path);
                if (!File.Exists(source)) continue;
                foreach (Match match in Regex.Matches(File.ReadAllText(source), @"(?m)^[ \t]*#[ \t]*(?:include|include_with_pragmas)[ \t]*""([^""\r\n]+)"""))
                {
                    var include = match.Groups[1].Value.Replace('\\', '/');
                    string assetPath;
                    if (include.StartsWith("Assets/", StringComparison.Ordinal) || include.StartsWith("Packages/", StringComparison.Ordinal)) assetPath = include;
                    else
                    {
                        // Normalize relative traversal against the logical asset
                        // path, so package includes keep their package identity.
                        var logical = Path.GetFullPath(Path.Combine(project, Path.GetDirectoryName(path), include));
                        if (!logical.StartsWith(project, StringComparison.OrdinalIgnoreCase)) continue;
                        assetPath = logical.Substring(project.Length).Replace('\\', '/');
                    }
                    if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal) && !assetPath.StartsWith("Packages/", StringComparison.Ordinal)) continue;
                    var physical = UnityBindings.PhysicalAssetPath(assetPath);
                    // Unity's built-in includes (e.g. UnityCG.cginc) are supplied
                    // by the Editor and are not project assets to copy.
                    if (!File.Exists(physical) || !seen.Add(assetPath)) continue;
                    var target = Path.Combine(stage, assetPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(physical, target, false);
                    if (File.Exists(physical + ".meta")) File.Copy(physical + ".meta", target + ".meta", false);
                    dependencies.Add(assetPath);
                    queue.Enqueue(assetPath);
                }
            }
        }

        private static void RewriteGraphReferences(string stage, string destination, IEnumerable<string> dependencies)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in dependencies)
            {
                var before = Path.Combine(stage, path + ".meta");
                var after = Path.Combine(destination, path + ".meta");
                if (!File.Exists(before) || !File.Exists(after)) continue;
                var oldGuid = Regex.Match(File.ReadAllText(before), @"(?m)^guid:[ \t]*([0-9a-fA-F]{32})\b");
                var newGuid = Regex.Match(File.ReadAllText(after), @"(?m)^guid:[ \t]*([0-9a-fA-F]{32})\b");
                if (oldGuid.Success && newGuid.Success) map[oldGuid.Groups[1].Value] = newGuid.Groups[1].Value;
            }
            foreach (var path in dependencies.Where(p => p.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase) ||
                p.EndsWith(".shadersubgraph", StringComparison.OrdinalIgnoreCase)))
            {
                var target = Path.Combine(destination, path);
                if (!File.Exists(target)) continue;
                var text = File.ReadAllText(target);
                // Shader Graph stores object references in JSON, including escaped
                // embedded JSON strings. Match GUID tokens from this exact staged
                // asset set; graph-node identities are otherwise left alone.
                var updated = Regex.Replace(text, @"\b[0-9a-fA-F]{32}\b", match =>
                    map.TryGetValue(match.Value, out var guid) ? guid : match.Value);
                if (updated != text) File.WriteAllText(target, updated, new UTF8Encoding(false));
            }
        }

        private static void WriteReports(PrefabRepairReport result)
        {
            File.WriteAllText(Path.Combine(result.outputFolder, "prefab-fix-report.json"), JsonConvert.SerializeObject(result, Formatting.Indented) + "\n");
            File.WriteAllText(Path.Combine(result.outputFolder, "recovery-report.json"), JsonConvert.SerializeObject(result.recovery, Formatting.Indented) + "\n");
            File.WriteAllText(Path.Combine(result.outputFolder, "FIXED-PREFAB.txt"),
                "Fixed prefab: " + result.prefabPath + "\nOriginal (unchanged): " + result.sourcePrefab +
                "\n\nReferenced assets are gathered below this folder with fresh GUIDs. Installed script/SDK references remain installed dependencies; their recovered source is retained as inert text. " +
                "Missing scripts can be reconnected only when their identity and a matching installed type are available. This tool cannot recreate absent code or assets.\n\n" +
                (result.warnings.Count == 0 ? "Every copied prefab loaded without missing script components. Test runtime behavior before packing.\n" : string.Join("\n", result.warnings) + "\n"));
        }

        [MenuItem("Assets/Waffles/Fix Prefab and Gather Assets", true)]
        private static bool CanFixSelected() { return IsPrefab(Selection.activeObject as GameObject); }

        [MenuItem("Assets/Waffles/Fix Prefab and Gather Assets")]
        private static async void FixSelected()
        {
            try
            {
                var result = await FixAsync(Selection.activeObject as GameObject);
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
                EditorGUIUtility.PingObject(Selection.activeObject);
                Debug.Log("Waffles Crate Ripper: fixed prefab and gathered assets in " + result.outputFolder + ". See prefab-fix-report.json.");
            }
            catch (Exception error) { Debug.LogException(error); }
        }
    }
}
