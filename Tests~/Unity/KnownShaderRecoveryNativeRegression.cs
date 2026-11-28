using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Requires URP. Run only in a disposable project. An optional source bundle may
// be supplied with -wafflesBottleBundle <file> to validate native signed capture.
public static class KnownShaderRecoveryNativeRegression
{
    private const string Root = "Assets/WafflesKnownShaderFixture";
    private const string Folder = Root + "/Recovered";
    private static Assembly Package => typeof(Waffles.CrateRipper.RecoveryPipeline).Assembly;
    private static Type Type(string name) => Package.GetType("Waffles.CrateRipper." + name, true);
    private static object Call(string type, string name, params object[] args) => Type(type).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);

    public static void Run()
    {
        var previousGraphics = GraphicsSettings.renderPipelineAsset;
        var previousQuality = QualitySettings.renderPipeline;
        const string canonicalInclude = "Assets/TextMeshPro/Shaders/SDFFunctions.hlsl";
        bool ownedInclude = false;
        try
        {
            var pipeline = AssetDatabase.FindAssets("t:RenderPipelineAsset").Select(guid => AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(AssetDatabase.GUIDToAssetPath(guid)))
                .FirstOrDefault(asset => asset != null && asset.GetType().FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset");
            Require(pipeline != null, "Fixture requires a configured URP pipeline asset in the disposable project.");
            GraphicsSettings.renderPipelineAsset = pipeline; QualitySettings.renderPipeline = pipeline;
            if (AssetDatabase.IsValidFolder(Root)) AssetDatabase.DeleteAsset(Root);
            Directory.CreateDirectory(Folder);
            var notes = new List<string>();
            string cache = "";
            var arguments = Environment.GetCommandLineArgs();
            int argument = Array.IndexOf(arguments, "-wafflesBottleBundle");
            if (argument >= 0 && argument + 1 < arguments.Length)
            {
                cache = (string)Call("SignedShaderInputs", "Capture", arguments[argument + 1], Path.GetFullPath("Library/WafflesSignedInputFixture"), notes, System.Threading.CancellationToken.None);
                foreach (var note in notes) Debug.Log("SIGNED_INPUT_TEST " + note);
                Require(!string.IsNullOrEmpty(cache), "Explicit original bundle input must produce a signed input cache.");
                Require(notes.Any(note => note.Contains("Captured original signed _FillLUT")), "Original bundle must retain signed data without cloning its Shader objects.");
            }
            var liquid = Placeholder("DynamicLiquidBottle_Amber Liquid.shader");
            var glass = Placeholder("DynamicLiquidBottle_Glass.shader");
            var clamped = new Texture2D(257, 129, TextureFormat.RGBA32, false, true);
            clamped.SetPixels(Enumerable.Range(0, 257 * 129).Select(i => new Color((i % 257) / 2100f, 0, 0, 1)).ToArray());
            clamped.Apply(false, false); AssetDatabase.CreateAsset(clamped, Folder + "/ClampedExport.asset");
            var first = Material("M_LiquidAmber", liquid, clamped);
            var second = Material("M_BottleGlass", glass, clamped);
            var analytic = Material("M_NoNativeTable", glass, clamped);

            var signed = new Texture2D(257, 129, TextureFormat.RHalf, false, true);
            signed.SetPixels(Enumerable.Range(0, 257 * 129).Select(i => new Color(((i % 257) - 128) / 1042f, 0, 0, 1)).ToArray());
            signed.Apply(false, false); AssetDatabase.CreateAsset(signed, Folder + "/SignedHalf.asset");
            var retained = Material("M_ExistingSignedData", glass, signed);
            var readArgs = new object[] { signed, null, 0, 0, 0f, 0f };
            Require((bool)Call("SignedShaderInputs", "TryRead", readArgs) && (float)readArgs[4] < 0 && (float)readArgs[5] > 0, "Signed half-float source must retain negative and positive values.");

            AssetDatabase.SaveAssets();
            var excluded = AssetDatabase.FindAssets("t:Shader").Where(guid => !AssetDatabase.GUIDToAssetPath(guid).StartsWith(Folder + "/", StringComparison.Ordinal)).ToArray();
            int repaired = (int)Call("MaterialShaderRecovery", "RepairFolderWithInputs", Folder, excluded, cache);
            Require(repaired == 4, "All four verified bottle placeholders must receive the compatible reconstruction.");
            Require(first.shader.GetPropertyCount() == 33 && second.shader.GetPropertyCount() == 13, "Original complete property contracts must remain present.");
            Require(!ShaderUtil.ShaderHasError(first.shader) && !ShaderUtil.ShaderHasError(second.shader), "Both recipe shaders must compile in this URP project.");
            Require(first.shader.name == "DynamicLiquidBottle/Amber Liquid" && second.shader.name == "DynamicLiquidBottle/Glass", "Original shader identities must remain usable.");
            Require(first.GetTag("WafflesShaderRecovery", false, "").Contains("Reconstructed"), "Material provenance must disclose reconstruction.");
            Require(first.GetFloat("_FillLevel") == .65f && first.GetVector("_MotionOrigin") == new Vector4(0, .025f, 0, .019080734f), "Native fill/motion inputs must survive the recipe.");
            Require(analytic.GetTexture("_FillLUT") == null, "Clamped unsigned lookup must be cleared to the analytic path.");
            Require(retained.GetTexture("_FillLUT") == signed, "Valid existing signed data must remain its original asset.");
            if (!string.IsNullOrEmpty(cache))
            {
                foreach (var material in new[] { first, second })
                {
                    var table = material.GetTexture("_FillLUT") as Texture2D;
                    Require(table != null && table.format == TextureFormat.RFloat, "Original bundle lookup must become a new signed RFloat asset.");
                    var values = table.GetRawTextureData<float>();
                    Require(values.Min() < -.12f && values.Max() > .12f, "Original bottle negative and positive ranges must survive recovery.");
                }
            }
            else Require(first.GetTexture("_FillLUT") == null && second.GetTexture("_FillLUT") == null, "No native lookup means explicit analytic approximation.");
            GraphicsSettings.renderPipelineAsset = null; QualitySettings.renderPipeline = null;
            var incompatible = Material("M_UnsupportedPipeline", glass, clamped);
            Require((int)Call("MaterialShaderRecovery", "RepairFolder", Folder, excluded) == 0 && incompatible.shader == glass,
                "Existing URP recipe bindings must not be applied in a Built-in pipeline project.");
            Require(Directory.GetFiles(Folder + "/_RecoveredShaders", "*.shader").Length == 2, "Pipeline rejection must not create failed duplicate shader assets.");
            AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(incompatible));
            GraphicsSettings.renderPipelineAsset = pipeline; QualitySettings.renderPipeline = pipeline;
            analytic.SetTexture("_FillLUT", clamped); EditorUtility.SetDirty(analytic); AssetDatabase.SaveAssets();
            Require((int)Call("MaterialShaderRecovery", "RepairFolder", Folder, null) == 1 && analytic.GetTexture("_FillLUT") == null,
                "An already-installed reconstruction with a clamped lookup must repair its data during manual no-cache repair.");
            if (!string.IsNullOrEmpty(cache))
            {
                // Exercise a material already bound by the file import stage:
                // working authored source stays intact while signed data repairs.
                string authoredPath = Folder + "/AuthoredOriginal.shader";
                File.WriteAllText(authoredPath, File.ReadAllText(Folder + "/DynamicLiquidBottle_Amber Liquid.shader").Replace("//DummyShaderTextExporter", "// Authored compatible fixture"));
                AssetDatabase.ImportAsset(authoredPath, ImportAssetOptions.ForceSynchronousImport);
                var authored = AssetDatabase.LoadAssetAtPath<Shader>(authoredPath);
                var alreadyBound = new Material(authored) { name = "M_LiquidAmber", renderQueue = 2801 };
                alreadyBound.SetTexture("_FillLUT", clamped); alreadyBound.SetFloat("_FillLevel", .27f);
                Directory.CreateDirectory(Folder + "/AlreadyBound"); AssetDatabase.Refresh();
                AssetDatabase.CreateAsset(alreadyBound, Folder + "/AlreadyBound/M_LiquidAmber.mat");
                Require((int)Call("MaterialShaderRecovery", "RepairFolderWithInputs", Folder, null, cache) == 1,
                    "Signed input capture must still repair a known material whose authored shader was already reconnected.");
                Require(alreadyBound.shader == authored && alreadyBound.renderQueue == 2801 && alreadyBound.GetFloat("_FillLevel") == .27f &&
                    (alreadyBound.GetTexture("_FillLUT") as Texture2D)?.format == TextureFormat.RFloat, "Data-only repair preserves authored shader/render settings/native floats.");

                string authoredGlassPath = Folder + "/AuthoredGlass.shader";
                File.WriteAllText(authoredGlassPath, File.ReadAllText(Folder + "/DynamicLiquidBottle_Glass.shader").Replace("//DummyShaderTextExporter", "// Authored compatible fixture"));
                AssetDatabase.ImportAsset(authoredGlassPath, ImportAssetOptions.ForceSynchronousImport);
                var authoredGlass = AssetDatabase.LoadAssetAtPath<Shader>(authoredGlassPath);
                var reconnect = new Material(glass) { name = "M_BottleGlass" }; reconnect.SetTexture("_FillLUT", clamped);
                Directory.CreateDirectory(Folder + "/ReconnectedAuthored"); AssetDatabase.Refresh();
                AssetDatabase.CreateAsset(reconnect, Folder + "/ReconnectedAuthored/M_BottleGlass.mat");
                Require((int)Call("MaterialShaderRecovery", "RepairFolderWithInputs", Folder, null, cache) == 1 && reconnect.shader == authoredGlass &&
                    (reconnect.GetTexture("_FillLUT") as Texture2D)?.format == TextureFormat.RFloat,
                    "Placeholder-to-authored shader reconnection must also restore signed inputs rather than leave clamped data.");
            }
            Require(Directory.GetFiles(Folder + "/_RecoveredShaders", "*.shader").Length == 2, "One shader per known family must be shared by its recovered materials.");
            Require(File.ReadAllText(Folder + "/DynamicLiquidBottle_Glass.shader").Contains("DummyShaderTextExporter"), "The exported original placeholder source must remain unmodified.");
            foreach (var material in new[] { first, second, analytic, retained })
            {
                var path = AssetDatabase.GetAssetPath(material);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Require(!ShaderUtil.ShaderHasError(AssetDatabase.LoadAssetAtPath<Material>(path).shader), "Saved recipe references must survive disk reimport.");
            }
            Require((int)Call("MaterialShaderRecovery", "RepairFolder", Folder, null) == 0, "Working recipe repair must be stable on repeat.");
            // Synthetic include content is created only in this disposable
            // project and deleted in finally. It is never shipped as a TMP fix.
            Require(!File.Exists(canonicalInclude), "Include fixture requires the alternate canonical path to be unoccupied.");
            Directory.CreateDirectory(Path.GetDirectoryName(canonicalInclude));
            File.WriteAllText(canonicalInclude, "// Waffles disposable test fixture only\nfloat4 WafflesTmpFixtureFunction(){return float4(.1,.2,.3,1);}\n");
            ownedInclude = true; AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            const string includeShader = Folder + "/TmpInclude.shader";
            File.WriteAllText(includeShader, "Shader \"Waffles Tests/TMP Include\" { SubShader { Pass {\nCGPROGRAM\n#pragma vertex vert\n#pragma fragment frag\n#include \"UnityCG.cginc\"\n#include \"Assets/TextMesh Pro/Shaders/SDFFunctions.hlsl\" // retain this comment\nfloat4 vert(float4 p:POSITION):SV_POSITION{return UnityObjectToClipPos(p);}\nfloat4 frag():SV_Target{return WafflesTmpFixtureFunction();}\nENDCG\n} } }\n");
            AssetDatabase.ImportAsset(includeShader, ImportAssetOptions.ForceSynchronousImport);
            Require((int)Call("ShaderIncludeRecovery", "RepairFolder", Folder, notes) == 1, "Exactly the missing canonical TMP include must reconnect.");
            Require(File.ReadAllText(includeShader).Contains("#include \"" + canonicalInclude + "\" // retain this comment") &&
                !ShaderUtil.ShaderHasError(AssetDatabase.LoadAssetAtPath<Shader>(includeShader)), "The remapped authored shader must compile with its remaining source/comments preserved.");
            Require(Directory.GetFiles(Folder + "/_ShaderRecoveryOriginals/IncludeSources", "*.shader.txt").Length == 1, "Original include-bearing source must be preserved as inert text before editing.");
            Debug.Log("WAFFLES_KNOWN_SHADER_NATIVE_OK: verified bottle recipe, complete schemas, native signed lookup/analytic fallback, backups and disk reimport passed. Original bundle capture=" + !string.IsNullOrEmpty(cache));
            EditorApplication.Exit(0);
        }
        catch (Exception error) { Debug.LogException(error.InnerException ?? error); EditorApplication.Exit(1); }
        finally
        {
            GraphicsSettings.renderPipelineAsset = previousGraphics; QualitySettings.renderPipeline = previousQuality;
            if (ownedInclude) { AssetDatabase.DeleteAsset(Folder + "/TmpInclude.shader"); AssetDatabase.DeleteAsset(canonicalInclude); }
        }
    }

    private static Shader Placeholder(string filename)
    {
        string path = (string)Call("MaterialShaderRecovery", "PhysicalPath", "Packages/com.clyppe.crate-ripper/Editor/ShaderTemplates/" + filename + ".txt");
        string template = File.ReadAllText(path);
        string header = template.Substring(0, template.IndexOf("// Reconstructed editable", StringComparison.Ordinal));
        header = header.Replace("_LiquidColor (\"Liquid Color\", Color)", "_LiquidColor (\"Liquid Color\", Vector)");
        File.WriteAllText(Folder + "/" + filename, header + "//DummyShaderTextExporter\nSubShader { Pass {\nCGPROGRAM\n#pragma vertex vert\n#pragma fragment frag\n#include \"UnityCG.cginc\"\nfloat4 vert(float4 p:POSITION):SV_POSITION{return UnityObjectToClipPos(p);}\nfloat4 frag():SV_Target{return float4(1,1,1,1);}\nENDCG\n} } }\n");
        AssetDatabase.ImportAsset(Folder + "/" + filename, ImportAssetOptions.ForceSynchronousImport);
        return AssetDatabase.LoadAssetAtPath<Shader>(Folder + "/" + filename);
    }

    private static Material Material(string name, Shader shader, Texture table)
    {
        var material = new Material(shader) { name = name };
        material.SetTexture("_FillLUT", table); material.SetFloat("_FillLevel", .65f);
        if (material.HasProperty("_MotionOrigin")) material.SetVector("_MotionOrigin", new Vector4(0, .025f, 0, .019080734f));
        AssetDatabase.CreateAsset(material, Folder + "/" + name + ".mat");
        return material;
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
