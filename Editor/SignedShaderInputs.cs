using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;
using UnityEditor;
using UnityEngine;

namespace Waffles.CrateRipper
{
    // Captures texture data only. Native bundle Shader objects are never cloned,
    // serialized into project assets, or passed to AssetDatabase.CreateAsset.
    internal static class SignedShaderInputs
    {
        [Serializable] private sealed class Cache { public List<Entry> entries = new List<Entry>(); }
        [Serializable] private sealed class Entry
        {
            public string shaderName, materialName, dataFile;
            public int width, height;
            public float minimum, maximum;
        }

        internal static string Capture(string input, string job, IList<string> notes, CancellationToken cancellation)
        {
            var paths = File.Exists(input) ? new[] { input } : Directory.Exists(input)
                ? Directory.GetFiles(input, "*.bundle", SearchOption.AllDirectories) : new string[0];
            // This recovery recipe is deliberately limited to the known bottle
            // bundle; importing every bundle in a large mod would load gameplay
            // assets unnecessarily. Other layouts use the disclosed analytic path.
            paths = paths.Where(path => Path.GetFileName(path).IndexOf("dynamicliquidbottle", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            if (paths.Length == 0) return "";
            var cache = new Cache();
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            string folder = Path.Combine(job, "SignedShaderInputs");
            Directory.CreateDirectory(folder);
            foreach (var path in paths)
            {
                cancellation.ThrowIfCancellationRequested();
                AssetBundle bundle = null;
                try
                {
                    bundle = AssetBundle.LoadFromFile(path);
                    if (bundle == null) { notes.Add("Signed bottle LUT could not be read from " + path + "; a missing or already-loaded bundle will use the reported analytic fallback."); continue; }
                    // Addressables bundles may expose only a prefab as a main
                    // asset; its embedded Materials do not appear in a typed
                    // LoadAllAssets<Material>() result. Read shared references
                    // from asset prefabs without instantiating any GameObject.
                    var materials = bundle.LoadAllAssets<Material>().Concat(bundle.LoadAllAssets<GameObject>()
                        .SelectMany(prefab => prefab.GetComponentsInChildren<Renderer>(true))
                        .SelectMany(renderer => renderer.sharedMaterials)).Where(material => material != null).Distinct();
                    foreach (var material in materials)
                    {
                        if (material == null || material.shader == null || !KnownShaderRecovery.IsBottle(material.shader.name) || !material.HasProperty("_FillLUT")) continue;
                        var source = material.GetTexture("_FillLUT") as Texture2D;
                        if (!TryRead(source, out var bytes, out int width, out int height, out float minimum, out float maximum))
                        {
                            notes.Add("Original _FillLUT could not be verified for " + material.name + ": " +
                                (source == null ? "texture unavailable" : source.width + "x" + source.height + " " + source.format + ", readable=" + source.isReadable) +
                                "; analytic approximation will be reported if needed.");
                            continue;
                        }
                        string key = material.shader.name + "\n" + material.name;
                        if (ambiguous.Contains(key)) continue;
                        var existing = cache.entries.FirstOrDefault(entry => entry.shaderName == material.shader.name && entry.materialName == material.name);
                        if (existing != null)
                        {
                            if (File.ReadAllBytes(Path.Combine(folder, existing.dataFile)).SequenceEqual(bytes)) continue;
                            cache.entries.Remove(existing); ambiguous.Add(key);
                            notes.Add("Ambiguous original signed LUT for " + material.name + "; differing source tables were not guessed.");
                            continue;
                        }
                        string dataFile = Guid.NewGuid().ToString("N") + ".rfloat";
                        System.IO.File.WriteAllBytes(LongPathIO.ForIO(Path.Combine(folder, dataFile)), bytes);
                        cache.entries.Add(new Entry { shaderName = material.shader.name, materialName = material.name, dataFile = dataFile,
                            width = width, height = height, minimum = minimum, maximum = maximum });
                        notes.Add("Captured original signed _FillLUT for " + material.name + " (" + width + "x" + height + ", " + minimum + " to " + maximum + ") directly from bundle texture data; no shader asset was cloned.");
                    }
                }
                catch (Exception error) when (!(error is OperationCanceledException)) { notes.Add("Original signed bottle LUT capture failed: " + error.Message + ". The shader recipe will report an analytic fallback if needed."); }
                finally { if (bundle != null) bundle.Unload(true); }
            }
            File.WriteAllText(Path.Combine(folder, "inputs.json"), JsonUtility.ToJson(cache, true));
            return folder;
        }

        internal static bool Apply(Material material, string assetFolder, string cacheFolder, IList<string> notes, bool allowAnalyticFallback = true)
        {
            if (!KnownShaderRecovery.IsBottle(material.shader.name)) return false;
            byte[] bytes = null; int width = 0, height = 0; float minimum = 0, maximum = 0;
            try
            {
                if (!string.IsNullOrEmpty(cacheFolder) && File.Exists(Path.Combine(cacheFolder, "inputs.json")))
                {
                    var cache = JsonUtility.FromJson<Cache>(File.ReadAllText(Path.Combine(cacheFolder, "inputs.json")));
                    var entries = cache?.entries?.Where(entry => entry.shaderName == material.shader.name && entry.materialName == material.name).ToArray();
                    if (entries != null && entries.Length == 1)
                    {
                        var entry = entries[0];
                        // Cache filenames are generated locally, but still refuse a
                        // path outside this job if a cache file was changed by hand.
                        if (!string.IsNullOrEmpty(entry.dataFile) && Path.GetFileName(entry.dataFile) == entry.dataFile)
                        {
                            bytes = File.ReadAllBytes(Path.Combine(cacheFolder, entry.dataFile)); width = entry.width; height = entry.height;
                            if (!Valid(bytes, width, height, out minimum, out maximum)) bytes = null;
                        }
                    }
                }
            }
            catch (Exception error) { bytes = null; notes.Add("Signed lookup cache unavailable for " + material.name + ": " + error.Message); }
            if (TryRead(material.GetTexture("_FillLUT") as Texture2D, out var current, out int currentWidth, out int currentHeight, out float currentMinimum, out float currentMaximum) &&
                (bytes == null || current.SequenceEqual(bytes)))
            {
                notes.Add("Retained valid signed _FillLUT on " + material.name + " (" + currentMinimum + " to " + currentMaximum + ").");
                return false;
            }
            if (bytes == null)
            {
                if (!allowAnalyticFallback)
                {
                    notes.Add("UNRESOLVED SIGNED INPUT " + material.name + ": no verified original signed lookup is available. The authored shader and existing texture were retained; its analytic behavior was not assumed.");
                    return false;
                }
                bool changed = material.GetTexture("_FillLUT") != null;
                material.SetTexture("_FillLUT", null);
                notes.Add("ANALYTIC APPROXIMATION " + material.name + ": original signed _FillLUT unavailable or exported texture was unsigned/clamped. Cleared that lookup so the reconstructed shader uses its analytic bottle-volume estimate; original texture/material remain in the recovery backups.");
                return changed;
            }
            var texture = new Texture2D(width, height, TextureFormat.RFloat, false, true) { name = "Original Signed Bottle Fill LUT", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            texture.LoadRawTextureData(bytes); texture.Apply(false, false);
            string folder = assetFolder + "/_RecoveredShaderInputs";
            Directory.CreateDirectory(MaterialShaderRecovery.PhysicalPath(folder));
            AssetDatabase.Refresh();
            string safeName = string.Concat(material.name.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'));
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + (safeName.Length == 0 ? "Bottle" : safeName) + "-FillLUT.asset");
            AssetDatabase.CreateAsset(texture, path);
            material.SetTexture("_FillLUT", texture);
            notes.Add("RESTORED ORIGINAL DATA " + material.name + ": signed RFloat _FillLUT " + width + "x" + height + " (" + minimum + " to " + maximum + ") -> " + path + ". No PNG/color encoding was used.");
            return true;
        }

        internal static bool TryRead(Texture2D source, out byte[] bytes, out int width, out int height, out float minimum, out float maximum)
        {
            bytes = null; width = source == null ? 0 : source.width; height = source == null ? 0 : source.height; minimum = maximum = 0;
            if (source == null || width != 257 || height != 129) return false;
            try
            {
                if (source.isReadable && (source.format == TextureFormat.RHalf || source.format == TextureFormat.RFloat))
                {
                    var raw = source.GetRawTextureData();
                    int count = checked(width * height);
                    bytes = new byte[count * 4];
                    for (int i = 0; i < count; i++)
                    {
                        float value = source.format == TextureFormat.RFloat ? BitConverter.ToSingle(raw, i * 4) : Half(BitConverter.ToUInt16(raw, i * 2));
                        Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, i * 4, 4);
                    }
                }
                else if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) && SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
                {
                    var previous = RenderTexture.active;
                    var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
                    Texture2D readable = null;
                    try
                    {
                        Graphics.Blit(source, target); RenderTexture.active = target;
                        readable = new Texture2D(width, height, TextureFormat.RFloat, false, true);
                        readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false); readable.Apply(false, false);
                        bytes = readable.GetRawTextureData();
                    }
                    finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); if (readable != null) UnityEngine.Object.DestroyImmediate(readable); }
                }
                if (Valid(bytes, width, height, out minimum, out maximum)) return true;
            }
            catch (Exception) { /* A non-readable source still receives an explicit analytic fallback. */ }
            bytes = null; return false;
        }

        private static bool Valid(byte[] bytes, int width, int height, out float minimum, out float maximum)
        {
            minimum = float.PositiveInfinity; maximum = float.NegativeInfinity;
            if (bytes == null || width != 257 || height != 129 || bytes.Length != width * height * 4) return false;
            for (int i = 0; i < bytes.Length; i += 4)
            {
                float value = BitConverter.ToSingle(bytes, i);
                if (float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 1) return false;
                minimum = Math.Min(minimum, value); maximum = Math.Max(maximum, value);
            }
            return minimum < 0 && maximum > 0;
        }

        private static float Half(ushort bits)
        {
            int exponent = (bits >> 10) & 31, mantissa = bits & 1023;
            float sign = (bits & 32768) == 0 ? 1 : -1;
            if (exponent == 31) return mantissa == 0 ? sign * float.PositiveInfinity : float.NaN;
            return exponent == 0 ? sign * mantissa / 16777216f : sign * (1 + mantissa / 1024f) * (float)Math.Pow(2, exponent - 15);
        }
    }
}
