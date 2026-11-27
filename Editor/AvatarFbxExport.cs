using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Formats.Fbx.Exporter;
using UnityEngine;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;

namespace Waffles.CrateRipper
{
    public sealed class AvatarFbxExportReport
    {
        public string outputFolder;
        public bool canceled;
        public List<AvatarFbxSource> sources = new List<AvatarFbxSource>();
        public List<string> exportedFiles = new List<string>();
        public List<string> warnings = new List<string>();
    }

    // Export copies only. The recovered prefab and its SDK components remain
    // the authoritative Unity version; an FBX stores a generic editable rig.
    internal static class AvatarFbxExport
    {
        internal static AvatarFbxExportReport ExportFolder(string outputFolder, IEnumerable<AvatarFbxSource> sources,
            CancellationToken cancellation = default(CancellationToken))
        {
            string folder = (outputFolder ?? "").Replace('\\', '/').TrimEnd('/');
            if (!AssetDatabase.IsValidFolder(folder)) throw new ArgumentException("Choose an existing recovered folder inside Assets.");
            var report = new AvatarFbxExportReport { outputFolder = folder };
            report.sources = AvatarFbxSourceIdentity.Deduplicate(sources);
            string fbxFolder = folder + "/FBX";
            var occupied = Directory.Exists(fbxFolder)
                ? Directory.EnumerateFiles(fbxFolder, "*", SearchOption.TopDirectoryOnly).ToArray() : new string[0];
            var jobs = AvatarFbxPlanning.Plan(report.sources, folder, occupied, report.warnings);
            try
            {
                for (int i = 0; i < jobs.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var job = jobs[i];
                    if (!Application.isBatchMode && EditorUtility.DisplayCancelableProgressBar("Export avatar FBX rigs",
                        job.PrefabAssetPath, (float)i / Math.Max(1, jobs.Count))) throw new OperationCanceledException();
                    try
                    {
                        ExportOne(job, report, cancellation);
                        report.exportedFiles.Add(job.OutputFbxPath);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error)
                    {
                        report.warnings.Add(job.PrefabAssetPath + ": FBX export failed: " + error.GetBaseException().Message +
                            ". The recovered Unity prefab was retained.");
                    }
                }
            }
            catch (OperationCanceledException) { report.canceled = true; throw; }
            finally
            {
                if (!Application.isBatchMode) EditorUtility.ClearProgressBar();
                File.WriteAllText(folder + "/avatar-fbx-report.json", JsonConvert.SerializeObject(report, Formatting.Indented) + "\n");
                AssetDatabase.Refresh();
            }
            return report;
        }

        private static void ExportOne(AvatarFbxJob job, AvatarFbxExportReport report, CancellationToken cancellation)
        {
            if (File.Exists(job.OutputFbxPath) || File.Exists(job.OutputFbxPath + ".meta"))
                throw new IOException("The FBX target appeared after planning; existing files were not overwritten.");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(job.PrefabAssetPath);
            if (prefab == null || !job.PrefabAssetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The avatar's exact recovered prefab could not be loaded.");
            // Keep the native exporter's temporary path short even when the
            // recovered prefab and model folder have very long names.
            string temporary = Path.Combine(Path.GetTempPath(), "WafflesAvatarFbx-" + Guid.NewGuid().ToString("N"));
            string temporaryFbx = Path.Combine(temporary, "Avatar.fbx");
            try
            {
                using (var copy = AvatarFbxRigCopy.Create(prefab))
                {
                    report.warnings.AddRange(copy.Warnings.Select(w => job.PrefabAssetPath + ": " + w));
                    Directory.CreateDirectory(temporary);
                    var options = new ExportModelOptions {
                        ExportFormat = ExportFormat.Binary,
                        ModelAnimIncludeOption = Include.Model,
                        LODExportType = LODExportType.All,
                        ObjectPosition = ObjectPosition.WorldAbsolute,
                        AnimateSkinnedMesh = false,
                        ExportUnrendered = true,
                        PreserveImportSettings = false,
                        KeepInstances = false,
                        EmbedTextures = false,
                        UseMayaCompatibleNames = false
                    };
                    cancellation.ThrowIfCancellationRequested();
                    string result = ModelExporter.ExportObject(temporaryFbx, copy.Root, options);
                    if (string.IsNullOrEmpty(result) || !File.Exists(temporaryFbx) || new FileInfo(temporaryFbx).Length < 64)
                        throw new IOException("Unity's FBX exporter returned no model file.");
                    cancellation.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(Path.GetDirectoryName(job.OutputFbxPath));
                    if (File.Exists(job.OutputFbxPath) || File.Exists(job.OutputFbxPath + ".meta"))
                        throw new IOException("The FBX target now exists; it was not overwritten.");
                    File.Copy(temporaryFbx, job.OutputFbxPath, false);
                    AssetDatabase.ImportAsset(job.OutputFbxPath, ImportAssetOptions.ForceSynchronousImport);
                    var importer = AssetImporter.GetAtPath(job.OutputFbxPath) as ModelImporter;
                    if (importer == null) throw new IOException("Unity could not import the exported FBX.");
                    importer.animationType = ModelImporterAnimationType.Generic;
                    importer.importAnimation = false;
                    importer.importBlendShapes = true;
                    importer.optimizeGameObjects = false;
                    importer.preserveHierarchy = true;
                    importer.skinWeights = ModelImporterSkinWeights.Custom;
                    importer.maxBonesPerVertex = 255;
                    importer.minBoneWeight = 0;
                    importer.meshCompression = ModelImporterMeshCompression.Off;
                    importer.optimizeMeshPolygons = false;
                    importer.optimizeMeshVertices = false;
                    importer.isReadable = true;
                    importer.importCameras = false;
                    importer.importLights = false;
                    importer.materialImportMode = ModelImporterMaterialImportMode.None;
                    importer.SaveAndReimport();
                    var model = AssetDatabase.LoadAssetAtPath<GameObject>(job.OutputFbxPath);
                    if (model == null || !model.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                        .Any(s => s.sharedMesh != null && s.bones.Length > 0 && s.sharedMesh.bindposes.Length > 0))
                        throw new InvalidDataException("The FBX was written but its reimport has no skinned skeleton. Inspect avatar-fbx-report.json.");
                }
            }
            finally
            {
                if (File.Exists(temporaryFbx)) File.Delete(temporaryFbx);
                // Never recursively remove an exporter-created directory.
                // Unexpected sidecars are retained for diagnosis instead.
                try { if (Directory.Exists(temporary)) Directory.Delete(temporary, false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static List<AvatarFbxSource> DiscoverFolder(string outputFolder)
        {
            string folder = (outputFolder ?? "").Replace('\\', '/').TrimEnd('/');
            if (!(folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal)) || !AssetDatabase.IsValidFolder(folder))
                throw new ArgumentException("Choose an existing recovered folder inside Assets.");
            var groups = new List<IEnumerable<AvatarFbxSource>>();
            // Saved crate identities also support SDK-missing recovered prefabs.
            // A specific avatar's report retains its crate title; an aggregate
            // parent report may contain old SDK filename aliases. Read the
            // specific reports first and never append SDK aliases to them.
            foreach (var file in Directory.EnumerateFiles(folder, "avatar-fbx-report.json", SearchOption.AllDirectories)
                .Select(path => path.Replace('\\', '/'))
                .OrderByDescending(path => path.Count(character => character == '/'))
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.Ordinal))
            {
                try
                {
                    var prior = JsonConvert.DeserializeObject<AvatarFbxExportReport>(File.ReadAllText(file));
                    var identities = new List<AvatarFbxSource>();
                    foreach (var source in prior?.sources ?? new List<AvatarFbxSource>())
                    {
                        if (source == null) continue;
                        string path = ((prior.outputFolder ?? "") + "/" + source.RelativePrefab).Replace('\\', '/');
                        if (path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && AssetDatabase.LoadAssetAtPath<GameObject>(path) != null)
                            identities.Add(new AvatarFbxSource { Name = source.Name, RelativePrefab = path.Substring(folder.Length + 1) });
                    }
                    groups.Add(identities);
                }
                catch (Exception error) { Debug.LogWarning("Crate Ripper could not read " + file + ": " + error.Message); }
            }
            var fallbacks = new List<AvatarFbxSource>();
            foreach (var path in AssetDatabase.FindAssets("t:Prefab", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ThenBy(path => path, StringComparer.Ordinal))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null || !prefab.GetComponents<Component>().Any(IsAvatarComponent)) continue;
                fallbacks.Add(new AvatarFbxSource { Name = prefab.name, RelativePrefab = path.Substring(folder.Length + 1) });
            }
            groups.Add(fallbacks);
            return AvatarFbxSourceIdentity.MergePreferred(groups);
        }

        private static bool IsAvatarComponent(Component component)
        {
            if (component == null) return false;
            for (var type = component.GetType(); type != null; type = type.BaseType)
                if (type.FullName == "SLZ.VRMK.Avatar" || type.FullName == "SLZ.Marrow.Avatars.Avatar") return true;
            return false;
        }

        [MenuItem("Assets/Waffles/Export selected prefab rig to FBX")]
        private static void ExportSelected()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            string folder = Path.GetDirectoryName(path).Replace('\\', '/');
            var result = ExportFolder(folder, new[] { new AvatarFbxSource {
                Name = Path.GetFileNameWithoutExtension(path), RelativePrefab = Path.GetFileName(path)
            } });
            Debug.Log("Crate Ripper exported " + result.exportedFiles.Count + " FBX rigs. See " + folder + "/avatar-fbx-report.json.");
            foreach (var warning in result.warnings) Debug.LogWarning(warning);
        }

        [MenuItem("Assets/Waffles/Export selected prefab rig to FBX", true)]
        private static bool CanExportSelected()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return path.StartsWith("Assets/", StringComparison.Ordinal) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
        }
    }
}
