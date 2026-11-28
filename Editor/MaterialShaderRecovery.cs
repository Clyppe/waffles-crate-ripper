using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;
using UnityEditor;
using UnityEngine;

namespace Waffles.CrateRipper
{
    internal static class MaterialShaderRecovery
    {
        private const string LitMas = "SLZ/LitMAS/LitMAS Standard";
        private const string OriginalTag = "WafflesOriginalShader";
        private static readonly string[] CompatibleNames = {
            "SLZ/LitMAS/LitMAS MonoSH", "Shader Graphs/BakeryURPMonoSHSpecGraphMAS"
        };

        internal static void AddCompatibleBindings(Dictionary<string, ShaderBinding> bindings)
        {
            if (!bindings.TryGetValue(LitMas, out var standard)) return;
            foreach (var name in CompatibleNames)
                if (!bindings.ContainsKey(name)) bindings[name] = new ShaderBinding {
                    Name = name, ReplacementName = LitMas, Guid = standard.Guid, FileId = standard.FileId, PropertyTypes = standard.PropertyTypes
                };
        }

        [MenuItem("Tools/Waffles/Repair Recovered Shaders")]
        private static void RepairDefaultFolder()
        {
            var repaired = RepairFolder("Assets/Ripped Crates");
            Debug.Log("Waffles Crate Ripper: reconnected " + repaired + " recovered material shaders. See Assets/Ripped Crates/shader-repair-report.txt.");
        }

        private sealed class TextureValue
        {
            internal Texture Texture;
            internal Vector2 Scale = Vector2.one;
            internal Vector2 Offset = Vector2.zero;
        }

        private sealed class Snapshot
        {
            internal readonly Dictionary<string, TextureValue> Textures = new Dictionary<string, TextureValue>(StringComparer.Ordinal);
            internal readonly Dictionary<string, float> Floats = new Dictionary<string, float>(StringComparer.Ordinal);
            internal readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>(StringComparer.Ordinal);
            internal IEnumerable<string> Names => Textures.Keys.Concat(Floats.Keys).Concat(Colors.Keys);
            internal float Number(string key, float fallback) => Floats.TryGetValue(key, out var value) ? value : fallback;
            internal Color Tint(bool transparent)
            {
                var color = Colors.TryGetValue("_BaseColor", out var baseColor) ? baseColor :
                    Colors.TryGetValue("_Color", out var oldColor) ? oldColor : Color.white;
                // Some opaque ShaderGraph properties have an unused alpha=0.
                // Their original graph never interpreted that as transparency.
                if (!transparent) color.a = 1;
                return color;
            }
        }

        // Exact-name reconnection and conservative visual approximations share
        // this entry point. It never edits renderers, geometry or object activity.
        internal static int RepairFolder(string assetFolder, IEnumerable<string> excludedShaderGuids = null)
        { return RepairFolderWithInputs(assetFolder, excludedShaderGuids, null); }

        internal static int RepairFolderWithInputs(string assetFolder, IEnumerable<string> excludedShaderGuids, string signedInputCache)
        {
            assetFolder = (assetFolder ?? "").Replace('\\', '/').TrimEnd('/');
            if (!AssetDatabase.IsValidFolder(assetFolder) || !assetFolder.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException("Choose an existing recovered asset folder inside Assets.");
            var notes = new List<string>();
            ShaderIncludeRecovery.RepairFolder(assetFolder, notes);
            var bindings = UnityBindings.Shaders();
            var reconstructedTargets = new Dictionary<string, Shader>(StringComparer.Ordinal);
            if (excludedShaderGuids != null)
            {
                var excluded = new HashSet<string>(excludedShaderGuids, StringComparer.OrdinalIgnoreCase);
                foreach (var key in bindings.Where(pair => excluded.Contains(pair.Value.Guid)).Select(pair => pair.Key).ToArray()) bindings.Remove(key);
            }
            int repaired = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { assetFolder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null) continue;
                Material rollback = null;
                try
                {
                var originalShader = material.shader;
                var original = material.GetTag(OriginalTag, false, "");
                if (string.IsNullOrEmpty(original)) original = originalShader == null ? "(missing shader)" : originalShader.name;
                bool unusable = IsUnusable(originalShader);
                // Preserve valid authored shaders, including custom shaders with
                // the same name as an SDK shader. Fallbacks are for damaged exports.
                if (!unusable && (original == originalShader.name || !IsSurfaceFallback(originalShader.name)))
                {
                    // Shader reconnection may already have happened in the pure
                    // import phase. Signed lookup recovery remains independent
                    // of shader replacement and preserves a working authored shader.
                    if (KnownShaderRecovery.IsBottle(originalShader.name))
                    {
                        PreserveOriginal(assetFolder, path, originalShader, original, notes);
                        rollback = new Material(material);
                        Undo.RecordObject(material, "Restore original signed shader lookup");
                        if (SignedShaderInputs.Apply(material, assetFolder, signedInputCache, notes, KnownShaderRecovery.IsReconstructed(originalShader)))
                        {
                            EditorUtility.SetDirty(material); AssetDatabase.SaveAssetIfDirty(material); repaired++;
                            notes.Add(path + ": signed lookup input repaired; existing authored/compatible shader retained. See the original-data or analytic-approximation diagnostic above.");
                        }
                    }
                    continue;
                }
                var snapshot = Capture(material);
                Shader target = null;
                bool reconstructed = false;
                MaterialFallbackKind kind = MaterialFallbackKind.None;
                if (bindings.TryGetValue(original, out var binding))
                {
                    var expected = new Dictionary<string, string>(StringComparer.Ordinal);
                    var sourcePath = originalShader == null || originalShader.name != original ? "" : PhysicalPath(AssetDatabase.GetAssetPath(originalShader));
                    if (sourcePath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) && File.Exists(sourcePath))
                        expected = ShaderSourceRecovery.Properties(File.ReadAllText(sourcePath));
                    var mismatch = string.IsNullOrEmpty(binding.ReplacementName)
                        ? ShaderSourceRecovery.IncompatibleProperties(original, expected, binding.PropertyTypes) : new string[0];
                    if (mismatch.Length == 0) target = BoundShader(binding);
                    else notes.Add("REJECTED " + path + ": same-name shader " + original + " has missing or incompatible properties: " + string.Join(", ", mismatch) + ".");
                    var components = ShaderSourceRecovery.FourComponentDifferences(expected, binding.PropertyTypes);
                    if (mismatch.Length == 0 && components.Length != 0)
                        notes.Add("Color/Vector export metadata differs for " + string.Join(", ", components) + "; original serialized four-component values are preserved without conversion.");
                }
                // A previous surface approximation can reconnect to an original
                // implementation installed later. Preserve it until one exists.
                if (!unusable && (target == null || target == originalShader)) continue;
                if (target == null || target == originalShader)
                {
                    if (!reconstructedTargets.TryGetValue(original, out target))
                    {
                        target = KnownShaderRecovery.Create(original, originalShader, assetFolder, notes);
                        // Cache failure too: an incompatible project must not
                        // create one failing shader asset for every material.
                        reconstructedTargets[original] = target;
                    }
                }
                reconstructed = KnownShaderRecovery.IsReconstructed(target);
                if (target == null || target == originalShader)
                {
                    bool transparent = snapshot.Number("_Surface", 0) > 0 ||
                        (snapshot.Number("_ZWrite", 1) == 0 && snapshot.Number("_BlendDst", snapshot.Number("_DstBlend", 0)) == 10) ||
                        material.GetTag("RenderType", false, "") == "Transparent";
                    kind = MaterialFallbackPolicy.Choose(original, true, snapshot.Names, transparent);
                    if (kind == MaterialFallbackKind.LitMas) target = FindTarget(bindings, LitMas);
                    else if (kind != MaterialFallbackKind.None)
                        target = FindTarget(bindings, "Universal Render Pipeline/Lit (PBR Workflow)", "Universal Render Pipeline/Lit");
                }
                if (target == null || target == originalShader || IsUnusable(target))
                {
                    notes.Add("UNRESOLVED " + path + ": " + original + ". " + ShaderSourceRecovery.Limitation(original, snapshot.Names));
                    continue;
                }
                PreserveOriginal(assetFolder, path, originalShader, original, notes);
                rollback = new Material(material);
                Undo.RecordObject(material, "Reconnect recovered material shader");
                material.shader = target;
                if (kind != MaterialFallbackKind.None) ApplyFallback(material, snapshot, kind);
                else RestoreSerializedInputs(material, rollback);
                if (KnownShaderRecovery.IsBottle(target.name))
                    SignedShaderInputs.Apply(material, assetFolder, signedInputCache, notes, reconstructed);
                if (reconstructed)
                {
                    material.SetOverrideTag(KnownShaderRecovery.RecoveryTag, "Reconstructed DynamicLiquidBottle effect; original editable shader source unavailable");
                }
                if (string.IsNullOrEmpty(material.GetTag(OriginalTag, false, ""))) material.SetOverrideTag(OriginalTag, original);
                EditorUtility.SetDirty(material);
                AssetDatabase.SaveAssetIfDirty(material);
                repaired++;
                notes.Add(path + ": " + original + " -> " + target.name + (reconstructed ? " (RECONSTRUCTED compatible effect, not original shader source)" : kind == MaterialFallbackKind.None
                    ? (!string.IsNullOrEmpty(binding?.ReplacementName) ? " (compatible shader reconnection; saved material inputs preserved)" : " (same-name/property-compatible shader reconnection; saved material inputs preserved)")
                    : " (visual approximation: " + kind + ")"));
                if (kind != MaterialFallbackKind.None)
                    notes.Add("Textures, UV scale/offset, normal and supported PBR inputs were mapped. Custom animation, rain/refraction, vertex deformation and original baked lighting are not reconstructed.");
                else if (binding != null && !string.IsNullOrEmpty(binding.ReplacementName))
                    notes.Add("Compatible LitMAS replacement preserves shared material properties. Original baked MonoSH/Bakery lighting is not reconstructed.");
                }
                catch (Exception exception)
                {
                    if (rollback != null)
                    {
                        EditorUtility.CopySerialized(rollback, material);
                        EditorUtility.SetDirty(material);
                    }
                    notes.Add("FAILED " + path + ": " + exception.Message + ". Original material was retained.");
                }
                finally { if (rollback != null) UnityEngine.Object.DestroyImmediate(rollback); }
            }
            notes.Insert(0, DateTime.UtcNow.ToString("O") + ": repaired " + repaired + " material shaders.");
            var reportPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName, assetFolder, "shader-repair-report.txt");
            if (File.Exists(reportPath)) notes.Insert(0, File.ReadAllText(reportPath));
            File.WriteAllLines(reportPath, notes);
            AssetDatabase.Refresh();
            return repaired;
        }

        internal static bool IsUnusable(Shader shader)
        {
            // isSupported alone depends on the current platform/GPU/pipeline;
            // it is not proof that an author's shader needs replacing.
            if (shader == null || shader.name == "Hidden/InternalErrorShader" || ShaderUtil.ShaderHasError(shader)) return true;
            var path = PhysicalPath(AssetDatabase.GetAssetPath(shader));
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return false;
            var source = File.ReadAllText(path);
            return ShaderSourceRecovery.IsPlaceholder(source) || ShaderSourceRecovery.IsCompiledDump(source);
        }

        private static bool IsSurfaceFallback(string name) => name == LitMas ||
            name == "Universal Render Pipeline/Lit" || name == "Universal Render Pipeline/Lit (PBR Workflow)";

        internal static List<string> UnresolvedMaterials(string assetFolder)
        {
            var result = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { assetFolder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null) continue;
                bool incompatibleRecipe = KnownShaderRecovery.IsReconstructed(material.shader) && !KnownShaderRecovery.ActiveUniversalPipeline();
                if (!IsUnusable(material.shader) && !incompatibleRecipe) continue;
                var name = material.GetTag(OriginalTag, false, "");
                if (string.IsNullOrEmpty(name)) name = material.shader == null ? "(missing shader)" : material.shader.name;
                result.Add("UNRESOLVED material shader " + path + ": " + name + ". " +
                    (incompatibleRecipe ? "The compatible reconstructed effect requires an active Universal Render Pipeline; this project's pipeline is different." : ShaderSourceRecovery.Limitation(name, Capture(material).Names)));
            }
            return result;
        }

        internal static string PhysicalPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return "";
            if (assetPath.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                var prefix = package == null ? "" : "Packages/" + package.name + "/";
                if (package != null && assetPath.StartsWith(prefix, StringComparison.Ordinal))
                    return Path.Combine(package.resolvedPath, assetPath.Substring(prefix.Length));
            }
            return Path.Combine(Directory.GetParent(Application.dataPath).FullName, assetPath);
        }

        private static Shader BoundShader(ShaderBinding binding)
        {
            var path = AssetDatabase.GUIDToAssetPath(binding.Guid);
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                if (asset is Shader shader && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long id) &&
                    id == binding.FileId && string.Equals(guid, binding.Guid, StringComparison.OrdinalIgnoreCase) && !IsUnusable(shader)) return shader;
            return null;
        }

        private static Shader FindTarget(Dictionary<string, ShaderBinding> bindings, params string[] names)
        {
            foreach (var name in names)
                if (bindings.TryGetValue(name, out var binding))
                {
                    var shader = BoundShader(binding);
                    if (shader != null) return shader;
                }
            return null;
        }

        private static Snapshot Capture(Material material)
        {
            var result = new Snapshot();
            // Reading serialized values also recovers orphan properties that the
            // dummy shader omitted from its Properties block.
            var serialized = new SerializedObject(material);
            var textures = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
            if (textures != null) for (int i = 0; i < textures.arraySize; i++)
            {
                var entry = textures.GetArrayElementAtIndex(i);
                var value = entry.FindPropertyRelative("second");
                result.Textures[entry.FindPropertyRelative("first").stringValue] = new TextureValue {
                    Texture = value.FindPropertyRelative("m_Texture").objectReferenceValue as Texture,
                    Scale = value.FindPropertyRelative("m_Scale").vector2Value,
                    Offset = value.FindPropertyRelative("m_Offset").vector2Value
                };
            }
            foreach (var field in new[] { "m_SavedProperties.m_Floats", "m_SavedProperties.m_Ints" })
            {
                var values = serialized.FindProperty(field);
                if (values == null) continue;
                for (int i = 0; i < values.arraySize; i++)
                {
                    var entry = values.GetArrayElementAtIndex(i);
                    var value = entry.FindPropertyRelative("second");
                    result.Floats[entry.FindPropertyRelative("first").stringValue] = field.EndsWith("m_Ints", StringComparison.Ordinal) ? value.intValue : value.floatValue;
                }
            }
            var colors = serialized.FindProperty("m_SavedProperties.m_Colors");
            if (colors != null) for (int i = 0; i < colors.arraySize; i++)
            {
                var entry = colors.GetArrayElementAtIndex(i);
                result.Colors[entry.FindPropertyRelative("first").stringValue] = entry.FindPropertyRelative("second").colorValue;
            }
            return result;
        }

        private static void PreserveOriginal(string folder, string materialPath, Shader shader, string name, List<string> notes)
        {
            var root = Directory.GetParent(Application.dataPath).FullName;
            var directory = Path.Combine(root, folder, "_ShaderRecoveryOriginals");
            Directory.CreateDirectory(directory);
            var guid = AssetDatabase.AssetPathToGUID(materialPath);
            var source = PhysicalPath(materialPath);
            var backup = Path.Combine(directory, guid + ".mat.txt");
            if (!File.Exists(backup)) File.Copy(source, backup, false);
            string shaderGuid = ""; long shaderId = 0;
            if (shader != null) AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out shaderGuid, out shaderId);
            notes.Add("ORIGINAL " + materialPath + ": " + name + " {guid: " + shaderGuid + ", fileID: " + shaderId + "}; original material retained in _ShaderRecoveryOriginals/" + guid + ".mat.txt");
            var shaderSource = shader == null ? "" : PhysicalPath(AssetDatabase.GetAssetPath(shader));
            if (!string.IsNullOrEmpty(shaderSource) && File.Exists(shaderSource))
            {
                var shaderBackup = Path.Combine(directory, shaderGuid + ".shader.txt");
                if (!File.Exists(shaderBackup)) File.Copy(shaderSource, shaderBackup, false);
            }
        }

        private static TextureValue TextureInput(Snapshot source, params string[] names)
        {
            foreach (var name in names)
                if (source.Textures.TryGetValue(name, out var value) && value.Texture != null) return value;
            return null;
        }

        private static void RestoreSerializedInputs(Material material, Material original)
        {
            // Shader assignment can reset render queue or keyword validity.
            // Copy the serialized fields rather than rebuilding known inputs:
            // that also preserves orphan values, ints, vector precision, texture
            // transforms, keyword lists and custom disabled shader passes.
            var from = new SerializedObject(original);
            var to = new SerializedObject(material);
            foreach (var name in new[] { "m_SavedProperties", "m_ValidKeywords", "m_InvalidKeywords", "m_ShaderKeywords",
                "m_CustomRenderQueue", "stringTagMap", "disabledShaderPasses" })
            {
                var input = from.FindProperty(name);
                if (input != null && to.FindProperty(name) != null) to.CopyFromSerializedProperty(input);
            }
            to.ApplyModifiedPropertiesWithoutUndo();
        }

        private static bool MapTexture(Material material, string target, Snapshot source, params string[] names)
        {
            var input = TextureInput(source, names);
            if (input == null || !material.HasProperty(target)) return false;
            material.SetTexture(target, input.Texture);
            material.SetTextureScale(target, input.Scale);
            material.SetTextureOffset(target, input.Offset);
            return true;
        }

        private static void Number(Material material, string name, float value)
        { if (material.HasProperty(name)) material.SetFloat(name, value); }

        private static void ApplyFallback(Material material, Snapshot source, MaterialFallbackKind kind)
        {
            bool glass = kind == MaterialFallbackKind.Glass;
            bool foliage = kind == MaterialFallbackKind.FoliageCutout;
            bool mas = kind == MaterialFallbackKind.LitMas;
            material.shaderKeywords = new string[0];
            MapTexture(material, "_BaseMap", source, "_BaseMap", "_MainTex");
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", source.Tint(glass));
            bool normal = MapTexture(material, "_BumpMap", source, "_NormalMap", "_BumpMap", "_Normal");
            Number(material, "_BumpScale", source.Number("_BumpScale", source.Number("_NormalIntensity", 1)));
            bool metallic = MapTexture(material, "_MetallicGlossMap", source, mas ? "_MAS" : "_MetallicGlossMap");
            bool occlusion = !mas && MapTexture(material, "_OcclusionMap", source, "_OcclusionMap");
            bool emission = MapTexture(material, "_EmissionMap", source, "_EmissionMap") && source.Number("_Emission", 0) > 0;
            if (material.HasProperty("_EmissionColor") && source.Colors.TryGetValue("_EmissionColor", out var emissionColor)) material.SetColor("_EmissionColor", emissionColor);
            Number(material, "_Normals", normal ? 1 : 0);
            Number(material, "_Emission", emission ? 1 : 0);
            Number(material, "_Metallic", source.Number("_Metallic", 0));
            Number(material, "_Smoothness", source.Number("_Smoothness", source.Number("_GlossMapScale", glass ? .9f : .5f)));
            Number(material, "_OcclusionStrength", source.Number("_OcclusionStrength", 1));
            Number(material, "_Cull", foliage ? 0 : source.Number("_Cull", 2));
            Number(material, "_Surface", glass ? 1 : 0);
            Number(material, "_Blend", 0);
            Number(material, "_ZWrite", glass ? 0 : 1);
            Number(material, "_BlendSrc", glass ? 5 : 1);
            Number(material, "_BlendDst", glass ? 10 : 0);
            Number(material, "_SrcBlend", glass ? 5 : 1);
            Number(material, "_DstBlend", glass ? 10 : 0);
            Number(material, "_AlphaClip", foliage ? 1 : 0);
            Number(material, "_Cutoff", source.Number("_Cutoff", source.Number("_AlphaCutoff", .5f)));
            material.SetOverrideTag("RenderType", glass ? "Transparent" : foliage ? "TransparentCutout" : "Opaque");
            material.renderQueue = glass ? 3000 : foliage ? 2450 : -1;
            if (!mas)
            {
                if (normal) material.EnableKeyword("_NORMALMAP");
                if (metallic) material.EnableKeyword("_METALLICSPECGLOSSMAP");
                if (occlusion) material.EnableKeyword("_OCCLUSIONMAP");
                if (emission) material.EnableKeyword("_EMISSION");
                if (foliage) material.EnableKeyword("_ALPHATEST_ON");
                if (glass) material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            material.SetShaderPassEnabled("ShadowCaster", !glass);
            material.SetShaderPassEnabled("DepthOnly", !glass);
        }
    }
}
