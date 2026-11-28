using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

// Run only in a disposable project. Generates its own shader/material inputs.
public static class ShaderRecoveryNativeRegression
{
    private const string Root = "Assets/ShaderRecoveryFixture";
    private const string Recovered = Root + "/Recovered";
    private const string Original = Root + "/Original.shader";
    private const string Placeholder = Recovered + "/Exported.shader";
    private const string Mat = Recovered + "/Custom.mat";
    private const string Name = "Waffles Tests/Original Custom Effect";
    private const string Properties = "Properties {\n_BaseMap (\"Map\", 2D) = \"white\" {}\n_Tint (\"Tint\", Color) = (1,1,1,1)\n_Motion (\"Motion\", Vector) = (0,0,0,0)\n_Gain (\"Gain\", Range(0,3)) = 1\n}\n";
    private const string Body = "SubShader { Pass { Name \"Forward\"\nCGPROGRAM\n#pragma vertex vert\n#pragma fragment frag\n#include \"UnityCG.cginc\"\nfloat4 vert(float4 p : POSITION) : SV_POSITION { return UnityObjectToClipPos(p); }\nfloat4 frag() : SV_Target { return float4(0.2,0.4,0.6,1); }\nENDCG\n} } }\n";

    public static void Run()
    {
        try
        {
            if (AssetDatabase.IsValidFolder(Root)) AssetDatabase.DeleteAsset(Root);
            Directory.CreateDirectory(Recovered);
            File.WriteAllText(Original, "Shader \"" + Name + "\" {\n" + Properties + Body);
            File.WriteAllText(Placeholder, "Shader \"" + Name + "\" {\n" + Properties + "//DummyShaderTextExporter\n" + Body);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var authored = AssetDatabase.LoadAssetAtPath<Shader>(Original);
            var dummy = AssetDatabase.LoadAssetAtPath<Shader>(Placeholder);
            Require(authored != null && dummy != null && !ShaderUtil.ShaderHasError(authored), "Fixture shaders must compile.");

            var texture = new Texture2D(2, 2);
            AssetDatabase.CreateAsset(texture, Recovered + "/Lookup.asset");
            var material = new Material(dummy);
            material.SetTexture("_BaseMap", texture);
            material.SetTextureScale("_BaseMap", new Vector2(4, 2));
            material.SetTextureOffset("_BaseMap", new Vector2(.25f, -.125f));
            material.SetColor("_Tint", new Color(.2f, .4f, .6f, .8f));
            material.SetVector("_Motion", new Vector4(-1, .025f, 3, .019080734f));
            material.SetFloat("_Gain", 1.75f);
            material.shaderKeywords = new[] { "_CUSTOM_ON", "_PRESERVE_UNKNOWN" };
            material.renderQueue = 3021;
            material.SetOverrideTag("CustomAuthorTag", "retained");
            material.SetShaderPassEnabled("Forward", false);
            AssetDatabase.CreateAsset(material, Mat);
            AddOrphanFloat(material);
            AssetDatabase.SaveAssets();
            var inputs = Inputs(material);

            var recovery = typeof(Waffles.CrateRipper.RecoveryPipeline).Assembly.GetType("Waffles.CrateRipper.MaterialShaderRecovery", true);
            var method = recovery.GetMethod("RepairFolder", BindingFlags.Static | BindingFlags.NonPublic);
            Require(method != null, "Shader repair entry point must exist.");
            int count = (int)method.Invoke(null, new object[] { Recovered, null });
            Require(count == 1, "Exactly one placeholder should reconnect.");
            Require(material.shader == authored, "The original same-name shader must be assigned.");
            Require(Inputs(material) == inputs, "Saved textures/transforms/vector precision/numbers/keywords/render queue/passes must survive shader assignment.");
            Require(material.GetTag("CustomAuthorTag", false, "") == "retained", "Authored override tags must remain intact.");
            Require(material.GetTag("WafflesOriginalShader", false, "") == Name, "Repair provenance must identify the original shader.");
            AssetDatabase.ImportAsset(Mat, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            material = AssetDatabase.LoadAssetAtPath<Material>(Mat);
            Require(material.shader == authored && Inputs(material) == inputs, "References and every saved input must survive a disk reimport.");
            Require((int)method.Invoke(null, new object[] { Recovered, null }) == 0, "Repeated repair must preserve the working original implementation.");
            Require(Directory.GetFiles(Recovered + "/_ShaderRecoveryOriginals", "*.mat.txt").Length == 1, "One original material backup must be retained.");

            // A white placeholder can compile without any Unity errors. It must
            // still appear as unresolved in the public repair summaries.
            const string opticalPath = Recovered + "/Unresolved.shader";
            File.WriteAllText(opticalPath, "Shader \"DynamicLiquidBottle/Glass\" {\nProperties {\n_FillLUT (\"Fill\", 2D) = \"black\" {}\n_FillLevel (\"Fill\", Float) = 0.65\n_Absorption (\"Absorb\", Vector) = (1,2,3,0)\n_IOR (\"IOR\", Float) = 1.52\n}\n//DummyShaderTextExporter\n" + Body);
            AssetDatabase.ImportAsset(opticalPath, ImportAssetOptions.ForceSynchronousImport);
            var opticalShader = AssetDatabase.LoadAssetAtPath<Shader>(opticalPath);
            Require(opticalShader != null && !ShaderUtil.ShaderHasError(opticalShader), "Unresolved optical placeholder must compile, reproducing the white-shader failure.");
            var optical = new Material(opticalShader);
            AssetDatabase.CreateAsset(optical, Recovered + "/Optical.mat");
            Require((int)method.Invoke(null, new object[] { Recovered, null }) == 0 && optical.shader == opticalShader, "Compiled-only optical effects must not receive an ordinary surface shader or increment repair counts.");
            var unresolvedMethod = recovery.GetMethod("UnresolvedMaterials", BindingFlags.Static | BindingFlags.NonPublic);
            var unresolved = (System.Collections.Generic.List<string>)unresolvedMethod.Invoke(null, new object[] { Recovered });
            Require(unresolved.Count == 1 && unresolved[0].Contains("Optical.mat") && unresolved[0].Contains("fill lookup"), "Compiling placeholders must be counted as unresolved with their concrete material and missing effect.");
            Debug.Log("WAFFLES_SHADER_NATIVE_OK: original shader reconnected, serialized inputs preserved through disk reimport, repeat stable, compiling optical placeholders reported unresolved.");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error.InnerException ?? error);
            EditorApplication.Exit(1);
        }
    }

    private static void AddOrphanFloat(Material material)
    {
        var serialized = new SerializedObject(material);
        var values = serialized.FindProperty("m_SavedProperties.m_Floats");
        int index = values.arraySize;
        values.InsertArrayElementAtIndex(index);
        var element = values.GetArrayElementAtIndex(index);
        element.FindPropertyRelative("first").stringValue = "_OrphanFromOriginalGraph";
        element.FindPropertyRelative("second").floatValue = -.73125f;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static string Inputs(Material material)
    {
        // JsonUtility is a serialization oracle here: compare the complete
        // saved-property tree, both keyword lists and render settings rather
        // than assertions that duplicate the repair's property mappings.
        var json = EditorJsonUtility.ToJson(material);
        var state = JsonUtility.FromJson<MaterialState>(json);
        return JsonUtility.ToJson(state);
    }

    [Serializable] private sealed class MaterialState
    {
        public SavedProperties m_SavedProperties;
        public string[] m_ValidKeywords;
        public string[] m_InvalidKeywords;
        public string m_ShaderKeywords;
        public int m_CustomRenderQueue;
        public string[] disabledShaderPasses;
    }
    [Serializable] private sealed class SavedProperties
    {
        public TexturePair[] m_TexEnvs;
        public NumberPair[] m_Floats;
        public NumberPair[] m_Ints;
        public ColorPair[] m_Colors;
    }
    [Serializable] private sealed class TexturePair { public string first; public TextureInput second; }
    [Serializable] private sealed class TextureInput { public Texture m_Texture; public Vector2 m_Scale; public Vector2 m_Offset; }
    [Serializable] private sealed class NumberPair { public string first; public float second; }
    [Serializable] private sealed class ColorPair { public string first; public Color second; }
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
