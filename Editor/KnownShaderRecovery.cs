using System;
using System.Collections.Generic;
using System.IO;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;
using UnityEditor;
using UnityEngine;

namespace Waffles.CrateRipper
{
    internal static class KnownShaderRecovery
    {
        internal const string Marker = "WafflesReconstructedShader: DynamicLiquidBottle/1";
        internal const string RecoveryTag = "WafflesShaderRecovery";
        internal static bool IsBottle(string name) => name == "DynamicLiquidBottle/Amber Liquid" || name == "DynamicLiquidBottle/Glass";

        internal static Shader Create(string name, Shader placeholder, string assetFolder, IList<string> notes)
        {
            if (!IsBottle(name) || placeholder == null) return null;
            string originalPath = MaterialShaderRecovery.PhysicalPath(AssetDatabase.GetAssetPath(placeholder));
            if (!originalPath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || !File.Exists(originalPath)) return null;
            string original = File.ReadAllText(originalPath);
            // Retain authored implementations even when they need an include or
            // pipeline dependency fixed. A recipe is only for exported dummies
            // or GPU program dumps with this exact known property contract.
            if (ShaderSourceRecovery.HasAuthoringSource(original)) return null;
            string filename = name.EndsWith("/Glass", StringComparison.Ordinal) ? "DynamicLiquidBottle_Glass.shader" : "DynamicLiquidBottle_Amber Liquid.shader";
            string templatePath = MaterialShaderRecovery.PhysicalPath("Packages/com.clyppe.crate-ripper/Editor/ShaderTemplates/" + filename + ".txt");
            if (!File.Exists(templatePath)) { notes.Add("Known bottle reconstruction template unavailable: " + filename); return null; }
            string template = File.ReadAllText(templatePath);
            var expected = ShaderSourceRecovery.Properties(template);
            var actual = ShaderSourceRecovery.Properties(original);
            if (actual.Count != expected.Count || ShaderSourceRecovery.IncompatibleProperties(name, expected, actual).Length != 0)
            {
                notes.Add("RECIPE REJECTED " + name + ": exported property schema does not match the verified " + expected.Count + "-property bottle contract. Original material retained.");
                return null;
            }
            if (!ActiveUniversalPipeline())
            {
                notes.Add("RECIPE UNAVAILABLE " + name + ": the active render pipeline is not Universal Render Pipeline. Original material retained.");
                return null;
            }
            if (!File.Exists(MaterialShaderRecovery.PhysicalPath("Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl")) ||
                !File.Exists(MaterialShaderRecovery.PhysicalPath("Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl")))
            {
                notes.Add("RECIPE UNAVAILABLE " + name + ": reconstructed effect requires an installed Universal Render Pipeline. Original material retained.");
                return null;
            }
            string folder = assetFolder + "/_RecoveredShaders";
            Directory.CreateDirectory(MaterialShaderRecovery.PhysicalPath(folder));
            AssetDatabase.Refresh();
            string target = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + filename);
            File.WriteAllText(MaterialShaderRecovery.PhysicalPath(target), "// " + Marker + "\n" + template);
            AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(target);
            if (shader == null || ShaderUtil.ShaderHasError(shader) ||
                (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null && !shader.isSupported))
            {
                notes.Add("RECIPE FAILED " + name + ": reconstructed source did not compile in this project's pipeline. Original material retained; inspect " + target);
                return null;
            }
            notes.Add("RECONSTRUCTED EFFECT " + name + " -> " + target + ". Editable compatible liquid/glass implementation; this is not recovered author HLSL or the original compiled shader. Original " + expected.Count + "-property contract retained; signed lookup data is checked separately.");
            return shader;
        }

        internal static bool IsReconstructed(Shader shader)
        {
            if (shader == null) return false;
            string path = MaterialShaderRecovery.PhysicalPath(AssetDatabase.GetAssetPath(shader));
            if (!path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return false;
            string source = File.ReadAllText(path);
            return source.IndexOf(Marker, StringComparison.Ordinal) >= 0 ||
                (IsBottle(shader.name) && source.IndexOf("// Reconstructed editable URP repair", StringComparison.Ordinal) >= 0);
        }

        internal static bool ActiveUniversalPipeline()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            for (var type = pipeline == null ? null : pipeline.GetType(); type != null; type = type.BaseType)
                if (type.FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset") return true;
            return false;
        }

        internal static List<string> DescribeMaterials(string folder)
        {
            var result = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { folder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null || !IsReconstructed(material.shader)) continue;
                result.Add("RECONSTRUCTED material effect " + path + ": compatible DynamicLiquidBottle liquid/glass implementation, not recovered author shader source. " +
                    (material.GetTexture("_FillLUT") == null ? "Original signed lookup unavailable: analytic bottle-volume approximation is active." : "Signed lookup data retained/restored separately from reconstructed rendering."));
            }
            return result;
        }
    }
}
