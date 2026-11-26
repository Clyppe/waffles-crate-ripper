using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;
using Object = UnityEngine.Object;

namespace Waffles.CrateRipper
{
    public sealed class MapGeometryFinding
    {
        public string assetPath;
        public string hierarchyPath;
        public string meshPath;
        public string code;
        public string detail;
    }

    public sealed class MapGeometryRecoveryReport
    {
        public int inspectedAssets, inspectedRenderers, inspectedMeshes, repairedBounds;
        public int missingMeshes, nonFiniteMeshes, invalidIndexMeshes, unresolvedStaticBatches;
        public int unreadableMeshes, protectedSkinnedMeshes, skippedExternalMeshes;
        public bool canceled;
        public List<string> warnings = new List<string>();
        public List<string> repairedAssets = new List<string>();
        public List<MapGeometryFinding> findings = new List<MapGeometryFinding>();
    }

    // Diagnose geometry, without guessing which long vertices are intentional.
    // The sole repair is replacing a non-skinned scoped mesh with an identical
    // clone whose bounds contain its finite vertices. No geometry is edited.
    internal static class MapGeometryRecovery
    {
        private sealed class AssetEntry
        {
            internal string Path;
            internal bool CanRepair = true;
        }
        private sealed class Location
        {
            internal AssetEntry Asset;
            internal string Hierarchy;
        }
        private sealed class MeshEntry
        {
            internal Mesh Mesh;
            internal string Path;
            internal bool Skinned, Batched;
            internal readonly List<Location> Locations = new List<Location>();
        }

        public static MapGeometryRecoveryReport RepairFolder(string outputFolder,
            CancellationToken cancellation = default(CancellationToken))
        {
            string folder = (outputFolder ?? "").Replace('\\', '/').TrimEnd('/');
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal) || folder.Split('/').Any(p => p == "." || p == ".." || p.Length == 0))
                throw new ArgumentException("Select a recovered folder inside Assets.");
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            var report = new MapGeometryRecoveryReport();
            var assets = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                .Select(p => new AssetEntry { Path = p.Replace('\\', '/') }).OrderBy(a => a.Path, StringComparer.Ordinal).ToArray();
            var meshes = new Dictionary<Mesh, MeshEntry>();
            var replacements = new Dictionary<Mesh, Mesh>();
            Scene originalActive = SceneManager.GetActiveScene();
            try
            {
                foreach (var asset in assets)
                {
                    cancellation.ThrowIfCancellationRequested();
                    report.inspectedAssets++;
                    Visit(asset, false, report, roots => Scan(roots, asset, meshes, report, cancellation));
                }
                // Discover all skinned references before considering a shared
                // source, even when a later prefab is the one using its bones.
                foreach (var entry in meshes.Values)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Inspect(entry, folder, replacements, report);
                }
                if (replacements.Count != 0)
                {
                    foreach (var asset in assets.Where(a => a.CanRepair))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        Visit(asset, true, report, roots => Replace(roots, replacements, cancellation));
                    }
                    AssetDatabase.SaveAssets();
                }
            }
            catch (OperationCanceledException) { report.canceled = true; throw; }
            finally
            {
                if (originalActive.IsValid() && originalActive.isLoaded && SceneManager.GetActiveScene() != originalActive)
                    SceneManager.SetActiveScene(originalActive);
                File.WriteAllText(folder + "/map-geometry-repair-report.json", JsonConvert.SerializeObject(report, Formatting.Indented) + "\n");
                AssetDatabase.Refresh();
            }
            return report;
        }

        private static void Visit(AssetEntry asset, bool repair, MapGeometryRecoveryReport report,
            Func<GameObject[], bool> visit)
        {
            try
            {
                if (asset.Path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    if (!repair)
                    {
                        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(asset.Path);
                        if (prefab == null) throw new InvalidDataException("Unity could not load this prefab.");
                        visit(new[] { prefab });
                        return;
                    }
                    var root = PrefabUtility.LoadPrefabContents(asset.Path);
                    try
                    {
                        if (visit(new[] { root }))
                        {
                            PrefabUtility.SaveAsPrefabAsset(root, asset.Path, out bool success);
                            if (!success) throw new IOException("Unity could not save repaired mesh references.");
                            Add(report.repairedAssets, asset.Path);
                        }
                    }
                    finally { PrefabUtility.UnloadPrefabContents(root); }
                    return;
                }
                var scene = SceneManager.GetSceneByPath(asset.Path);
                bool opened = !scene.IsValid() || !scene.isLoaded;
                if (!opened && scene.isDirty)
                {
                    asset.CanRepair = false;
                    Add(report.warnings, asset.Path + ": unsaved scene was audited but its mesh references were not changed.");
                    if (repair) return;
                }
                if (opened) scene = EditorSceneManager.OpenScene(asset.Path, OpenSceneMode.Additive);
                try
                {
                    bool changed = visit(scene.GetRootGameObjects());
                    if (repair && changed)
                    {
                        EditorSceneManager.MarkSceneDirty(scene);
                        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Unity could not save repaired mesh references.");
                        Add(report.repairedAssets, asset.Path);
                    }
                }
                finally { if (opened && scene.IsValid()) EditorSceneManager.CloseScene(scene, true); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { Add(report.warnings, asset.Path + ": " + error.GetBaseException().Message); }
        }

        private static bool Scan(GameObject[] roots, AssetEntry asset, Dictionary<Mesh, MeshEntry> meshes,
            MapGeometryRecoveryReport report, CancellationToken cancellation)
        {
            foreach (var renderer in roots.SelectMany(root => root.GetComponentsInChildren<Renderer>(true)))
            {
                cancellation.ThrowIfCancellationRequested();
                var skinned = renderer as SkinnedMeshRenderer;
                var standard = renderer as MeshRenderer;
                if (standard == null && skinned == null) continue;
                report.inspectedRenderers++;
                string hierarchy = Hierarchy(renderer.transform);
                var location = new Location { Asset = asset, Hierarchy = hierarchy };
                try
                {
                    Mesh mesh = skinned != null ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh == null)
                    {
                        report.missingMeshes++;
                        Finding(report, location, "", "missing-mesh", "Renderer has no shared mesh; vertices cannot be reconstructed from a collider.");
                        continue;
                    }
                    MeshEntry entry;
                    if (!meshes.TryGetValue(mesh, out entry))
                    {
                        entry = new MeshEntry { Mesh = mesh, Path = AssetDatabase.GetAssetPath(mesh).Replace('\\', '/') };
                        meshes.Add(mesh, entry);
                    }
                    entry.Skinned |= skinned != null;
                    entry.Locations.Add(location);
                    if (standard == null) continue;
                    var serialized = new SerializedObject(standard);
                    var info = serialized.FindProperty("m_StaticBatchInfo");
                    int first = info?.FindPropertyRelative("firstSubMesh")?.intValue ?? 0;
                    int count = info?.FindPropertyRelative("subMeshCount")?.intValue ?? 0;
                    if (count != 0 || first != 0)
                    {
                        entry.Batched = true;
                        report.unresolvedStaticBatches++;
                        bool valid = first >= 0 && count > 0 && (long)first + count <= mesh.subMeshCount;
                        Finding(report, location, entry.Path, valid ? "static-batch-not-separated" : "invalid-static-batch-range",
                            "firstSubMesh=" + first + ", subMeshCount=" + count + ", meshSubMeshes=" + mesh.subMeshCount +
                            ". Bounds-only repair was skipped; compiled draw ranges need their original static-batch recovery.");
                    }
                }
                catch (Exception error) { Finding(report, location, "", "renderer-read-failed", error.GetBaseException().Message); }
            }
            return false;
        }

        private static void Inspect(MeshEntry entry, string folder, Dictionary<Mesh, Mesh> replacements,
            MapGeometryRecoveryReport report)
        {
            Mesh mesh = entry.Mesh;
            if (mesh == null) return;
            report.inspectedMeshes++;
            try
            {
                var vertices = mesh.vertices;
                if (vertices.Length == 0 || vertices.Length != mesh.vertexCount)
                {
                    MeshFinding(report, entry, "empty-or-truncated-vertices", "Declared vertex count " + mesh.vertexCount + "; accessible vertices " + vertices.Length + ".");
                    return;
                }
                int nonFinite = vertices.Count(p => !Finite(p));
                if (nonFinite != 0)
                {
                    report.nonFiniteMeshes++;
                    MeshFinding(report, entry, "non-finite-vertices", nonFinite + " vertices contain NaN/Infinity. Original mesh data retained; source export is required to repair positions.");
                    return;
                }
                bool invalid = false;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    var indices = mesh.GetIndices(sub, true); // Apply native baseVertex exactly once.
                    int outside = indices.Count(index => index < 0 || index >= vertices.Length);
                    var topology = mesh.GetTopology(sub);
                    int primitive = topology == MeshTopology.Triangles ? 3 : topology == MeshTopology.Quads ? 4 : topology == MeshTopology.Lines ? 2 : 1;
                    if (outside != 0 || indices.Length % primitive != 0)
                    {
                        invalid = true;
                        MeshFinding(report, entry, "invalid-indices", "Submesh " + sub + " (" + topology + "): " + outside +
                            " out-of-range indices; index count " + indices.Length + ", vertex count " + vertices.Length + ". Original topology retained.");
                    }
                }
                if (invalid) { report.invalidIndexMeshes++; return; }
                Vector3 min = vertices[0], max = vertices[0];
                foreach (var point in vertices) { min = Vector3.Min(min, point); max = Vector3.Max(max, point); }
                Bounds old = mesh.bounds;
                if (!MapGeometryBoundsPolicy.NeedsRepair(old.center.x, old.center.y, old.center.z,
                    old.extents.x, old.extents.y, old.extents.z, min.x, min.y, min.z, max.x, max.y, max.z)) return;
                if (entry.Skinned || mesh.bindposes.Length != 0 || mesh.HasVertexAttribute(VertexAttribute.BlendWeight) || mesh.HasVertexAttribute(VertexAttribute.BlendIndices))
                {
                    report.protectedSkinnedMeshes++;
                    MeshFinding(report, entry, "skinned-bounds-protected", "Geometry exceeds the stored bounds, but this mesh uses skinning. Its bind poses, bones and authored animation bounds were not changed.");
                    return;
                }
                if (entry.Batched) return;
                string prefix = folder.TrimEnd('/') + "/";
                if (entry.Path.Length == 0 || !entry.Path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    report.skippedExternalMeshes++;
                    MeshFinding(report, entry, "external-mesh-protected", "Geometry exceeds stored bounds, but its mesh is outside this recovered folder. External project assets were not changed.");
                    return;
                }
                if (!entry.Locations.Any(location => location.Asset.CanRepair)) return;
                var corrected = new Bounds();
                // SetMinMax's float sum/difference can overflow even for finite
                // vertices. Compute midpoint/half-span in double precision.
                corrected.center = new Vector3(MapGeometryBoundsPolicy.Midpoint(min.x, max.x),
                    MapGeometryBoundsPolicy.Midpoint(min.y, max.y), MapGeometryBoundsPolicy.Midpoint(min.z, max.z));
                corrected.extents = new Vector3(MapGeometryBoundsPolicy.EnclosingExtent(min.x, max.x, corrected.center.x),
                    MapGeometryBoundsPolicy.EnclosingExtent(min.y, max.y, corrected.center.y),
                    MapGeometryBoundsPolicy.EnclosingExtent(min.z, max.z, corrected.center.z));
                if (!Finite(corrected.center) || !Finite(corrected.extents))
                {
                    MeshFinding(report, entry, "bounds-overflow", "Finite coordinates cannot be represented by finite Unity bounds. Original data retained.");
                    return;
                }
                var clone = Object.Instantiate(mesh);
                try
                {
                    clone.name = mesh.name + " (bounds recovered)";
                    clone.bounds = corrected;
                    string meshFolder = folder + "/_RecoveredBoundsMeshes";
                    if (!AssetDatabase.IsValidFolder(meshFolder)) AssetDatabase.CreateFolder(folder, "_RecoveredBoundsMeshes");
                    string path = AssetDatabase.GenerateUniqueAssetPath(meshFolder + "/Mesh.asset");
                    AssetDatabase.CreateAsset(clone, path);
                    replacements.Add(mesh, clone);
                    report.repairedBounds++;
                    Add(report.repairedAssets, path);
                    MeshFinding(report, entry, "bounds-recovered", "Created " + path + ". Only bounds changed; all vertices, indices, UVs, other channels and object transforms are preserved.");
                }
                catch { if (clone != null && !AssetDatabase.Contains(clone)) Object.DestroyImmediate(clone); throw; }
            }
            catch (Exception error)
            {
                report.unreadableMeshes++;
                MeshFinding(report, entry, "mesh-read-failed", error.GetBaseException().Message + " Original mesh retained.");
            }
        }

        private static bool Replace(GameObject[] roots, Dictionary<Mesh, Mesh> replacements, CancellationToken cancellation)
        {
            bool changed = false;
            foreach (var filter in roots.SelectMany(root => root.GetComponentsInChildren<MeshFilter>(true)))
            {
                cancellation.ThrowIfCancellationRequested();
                Mesh clone;
                Mesh source = filter.sharedMesh;
                if (source == null || !replacements.TryGetValue(source, out clone)) continue;
                filter.sharedMesh = clone;
                EditorUtility.SetDirty(filter);
                foreach (var collider in filter.GetComponents<MeshCollider>())
                {
                    if (collider.sharedMesh != source) continue;
                    collider.sharedMesh = clone;
                    EditorUtility.SetDirty(collider);
                }
                changed = true;
            }
            return changed;
        }

        private static bool Finite(Vector3 value)
        { return MapGeometryBoundsPolicy.Finite(value.x) && MapGeometryBoundsPolicy.Finite(value.y) && MapGeometryBoundsPolicy.Finite(value.z); }
        private static string Hierarchy(Transform transform)
        {
            var parts = new List<string>();
            for (var current = transform; current != null; current = current.parent)
                parts.Add(current.name.Replace("/", "\\/") + "[" + current.GetSiblingIndex() + "]");
            parts.Reverse();
            return string.Join("/", parts);
        }
        private static void MeshFinding(MapGeometryRecoveryReport report, MeshEntry entry, string code, string detail)
        { foreach (var location in entry.Locations) Finding(report, location, entry.Path, code, detail); }
        private static void Finding(MapGeometryRecoveryReport report, Location location, string mesh, string code, string detail)
        {
            report.findings.Add(new MapGeometryFinding { assetPath = location.Asset.Path, hierarchyPath = location.Hierarchy,
                meshPath = mesh, code = code, detail = detail });
            if (code != "bounds-recovered") Add(report.warnings, location.Asset.Path + " :: " + location.Hierarchy + " :: " + detail);
        }
        private static void Add(List<string> list, string value) { if (!list.Contains(value)) list.Add(value); }
    }
}
