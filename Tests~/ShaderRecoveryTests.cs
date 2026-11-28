using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Waffles.CrateRipper.Tests
{
    internal static class ShaderRecoveryTests
    {
        public static void Register(List<KeyValuePair<string, Action>> tests)
        {
            tests.Add(new KeyValuePair<string, Action>("Compatible shader aliases preserve material data and SDK script repair", CompatibleAliases));
            tests.Add(new KeyValuePair<string, Action>("Unused shader aliases do not generate replacement warnings", UnusedAlias));
            tests.Add(new KeyValuePair<string, Action>("Authored custom shader source and includes take precedence over installed shaders", AuthoredSourcePrecedence));
            tests.Add(new KeyValuePair<string, Action>("Custom shader reconnection requires a compatible original property schema", CustomSchema));
            tests.Add(new KeyValuePair<string, Action>("Dynamic bottle shader contracts reject flat same-name stand-ins", BottleContracts));
        }

        private const string PrefabGuid = "11111111111111111111111111111111";
        private const string MaterialGuid = "22222222222222222222222222222222";
        private const string ShaderGuid = "33333333333333333333333333333333";
        private const string TextureGuid = "44444444444444444444444444444444";
        private const string ScriptGuid = "55555555555555555555555555555555";
        private const string TargetShaderGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string TargetScriptGuid = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string TargetName = "SLZ/LitMAS/LitMAS Standard";

        private const string KeywordBlock = "  m_ValidKeywords:\n  - _DETAILS_ON\n  - _NO_SSR\n  m_InvalidKeywords:\n  - _NORMALS_ON\n";
        private const string PropertyBlock =
            "  m_SavedProperties:\n    serializedVersion: 3\n    m_TexEnvs:\n" +
            "    - _BaseMap:\n        m_Texture: {fileID: 2800000, guid: " + TextureGuid + ", type: 3}\n" +
            "        m_Scale: {x: 4, y: 2}\n        m_Offset: {x: 0.25, y: -0.1}\n" +
            "    - _BumpMap:\n        m_Texture: {fileID: 2800000, guid: " + TextureGuid + ", type: 3}\n" +
            "        m_Scale: {x: 1, y: 1}\n        m_Offset: {x: 0, y: 0}\n" +
            "    m_Floats:\n    - _Normals: 1\n    - _Details: 1\n    - _Emission: 1\n    - _SSROff: 1\n" +
            "    - _SSRTemporalMul: 0.7\n    - _AlphaClipThreshhold: 0.2\n    - _BakedMutiplier: 0.8\n" +
            "    m_Colors:\n    - _BaseColor: {r: 0.4, g: 0.6, b: 0.8, a: 1}\n" +
            "    - _EmissionColor: {r: 2, g: 1, b: 0.5, a: 1}\n";

        private static string Build(Fixture fixture, string shaderName)
        {
            fixture.Asset("export/Assets/Selected.prefab", PrefabGuid,
                "%YAML 1.1\n--- !u!114 &123\nMonoBehaviour:\n" +
                "  m_Script: {fileID: 11500000, guid: " + ScriptGuid + ", type: 3}\n" +
                "  m_EditorClassIdentifier: FixtureSdk::FixtureSdk.Grip\n  health: 32\n" +
                "  material: {fileID: 2100000, guid: " + MaterialGuid + ", type: 2}\n");
            fixture.Asset("export/Assets/Skin.mat", MaterialGuid,
                "%YAML 1.1\n--- !u!21 &2100000\nMaterial:\n  m_Name: Skin\n" +
                "  m_Shader: {fileID: 4800000, guid: " + ShaderGuid + ", type: 3}\n" + KeywordBlock + PropertyBlock);
            fixture.Asset("export/Assets/Legacy.shader", ShaderGuid,
                "Shader \"" + shaderName + "\" { //DummyShaderTextExporter\n SubShader { Pass { } } }\n");
            fixture.WriteBytes("export/Assets/Surface.png", Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jQXcAAAAASUVORK5CYII="));
            fixture.Write("export/Assets/Surface.png.meta", "fileFormatVersion: 2\nguid: " + TextureGuid + "\nTextureImporter:\n  sRGBTexture: 0\n");
            return fixture.PathFor("export/Assets");
        }

        private static RecoveryReport Import(Fixture fixture, string source, IDictionary<string, ShaderBinding> shaders)
        {
            var previous = Directory.GetCurrentDirectory();
            var project = fixture.PathFor("project");
            Directory.CreateDirectory(Path.Combine(project, "Assets"));
            try
            {
                Directory.SetCurrentDirectory(project);
                return RecoveryPipeline.Import(source, "Assets/Recovered", "Selected.prefab", false,
                    new Dictionary<string, ScriptBinding>
                    {
                        ["FixtureSdk.Grip"] = new ScriptBinding { FullTypeName = "FixtureSdk.Grip", Guid = TargetScriptGuid, FileId = 321987 }
                    }, shaders);
            }
            finally { Directory.SetCurrentDirectory(previous); }
        }

        private static void CompatibleAliases()
        {
            foreach (var name in new[] { "SLZ/LitMAS/LitMAS MonoSH", "Shader Graphs/BakeryURPMonoSHSpecGraphMAS" })
            using (var fixture = new Fixture("shader-alias"))
            {
                var source = Build(fixture, name);
                var report = Import(fixture, source, new Dictionary<string, ShaderBinding>
                {
                    [name] = new ShaderBinding { Name = name, ReplacementName = TargetName, Guid = TargetShaderGuid, FileId = 654321 }
                });
                var output = fixture.PathFor("project/Assets/Recovered");
                var material = File.ReadAllText(Path.Combine(output, "Skin.mat"));
                var textureMeta = File.ReadAllText(Path.Combine(output, "Surface.png.meta"));
                var guid = Regex.Match(textureMeta, @"(?m)^guid:\s*([a-f0-9]{32})").Groups[1].Value;
                Check.True(guid.Length == 32 && guid != TextureGuid, "Texture dependencies must still receive fresh GUIDs.");
                Check.True(material.Contains("m_Shader: {fileID: 654321, guid: " + TargetShaderGuid), "An alias must use the installed replacement shader's actual GUID and local file ID.");
                Check.True(material.Contains(KeywordBlock), "Shader alias recovery must preserve valid and invalid keyword lists for later editor validation.");
                Check.True(material.EndsWith(PropertyBlock.Replace(TextureGuid, guid), StringComparison.Ordinal), "All texture references, tiling, offsets, floats and colors must remain unchanged except recovered dependency GUIDs.");
                var prefab = File.ReadAllText(Path.Combine(output, "Selected.prefab"));
                Check.True(prefab.Contains("m_Script: {fileID: 321987, guid: " + TargetScriptGuid) && prefab.Contains("  health: 32"), "Shader aliases must not regress exact SDK script repair or serialized fields.");
                Check.Equal(1, report.repairedScriptReferences, "The existing script repair path must remain active.");
                Check.Equal(1, report.reusedShaders, "A compatible shader binding must be counted as reused.");
                Check.True(report.warnings.Any(warning => warning.Contains(name + " -> " + TargetName) && warning.Contains("Baked MonoSH/Bakery lighting is not reconstructed")), "The report must disclose the actual replacement and missing original baked lighting.");
                Check.SameBytes(Path.Combine(source, "Legacy.shader"), Path.Combine(output, "_RecoveredSource/Legacy.shader.txt"), "The original exported shader must remain available byte for byte as inert text.");
                Check.True(!Directory.GetFiles(output, "*.shader", SearchOption.AllDirectories).Any(), "A reused placeholder must not remain as a compiling shader.");
            }
        }

        private static void UnusedAlias()
        {
            using (var fixture = new Fixture("shader-unused-alias"))
            {
                var source = Build(fixture, TargetName);
                const string unusedName = "SLZ/LitMAS/LitMAS MonoSH";
                var report = Import(fixture, source, new Dictionary<string, ShaderBinding>
                {
                    [TargetName] = new ShaderBinding { Name = TargetName, Guid = TargetShaderGuid, FileId = 4800000 },
                    [unusedName] = new ShaderBinding { Name = unusedName, ReplacementName = TargetName, Guid = TargetShaderGuid, FileId = 4800000 }
                });
                Check.True(!report.warnings.Any(warning => warning.Contains("Shader compatibility replacement")), "Only selected, actually used aliases should be reported as replacements.");
            }
        }

        private static void AuthoredSourcePrecedence()
        {
            using (var fixture = new Fixture("authored-shader"))
            {
                const string name = "Custom/Original Ink";
                var source = Build(fixture, name);
                const string authored = "Shader \"Custom/Original Ink\" {\nProperties { _Ink (\"Ink\", Color) = (1,0,0,1) }\nSubShader { Pass {\nHLSLPROGRAM\n#include \"InkBody.hlsl\"\nENDHLSL\n} } }\n";
                fixture.Write("export/Assets/Legacy.shader", authored);
                fixture.Asset("export/Assets/InkBody.hlsl", "66666666666666666666666666666666", "float4 OriginalInk() { return float4(1,0,0,1); }\n");
                var report = Import(fixture, source, new Dictionary<string, ShaderBinding> {
                    [name] = new ShaderBinding { Name = name, Guid = TargetShaderGuid, FileId = 4800000 }
                });
                var output = fixture.PathFor("project/Assets/Recovered");
                Check.Equal(0, report.reusedShaders, "Original authoring source must not be replaced by an installed same-name shader.");
                Check.SameBytes(Path.Combine(source, "Legacy.shader"), Path.Combine(output, "Legacy.shader"), "The original authoring source must stay editable byte for byte.");
                Check.SameBytes(Path.Combine(source, "InkBody.hlsl"), Path.Combine(output, "InkBody.hlsl"), "Shader includes must remain in the source's relative layout.");
                var material = File.ReadAllText(Path.Combine(output, "Skin.mat"));
                var fresh = Regex.Match(File.ReadAllText(Path.Combine(output, "Legacy.shader.meta")), @"(?m)^guid:\s*([a-f0-9]{32})").Groups[1].Value;
                Check.True(fresh != ShaderGuid && material.Contains("m_Shader: {fileID: 4800000, guid: " + fresh), "The material must reference its freshly imported original source.");
                Check.True(!report.warnings.Any(w => w.Contains("UNRESOLVED shader")), "Authored source must not be diagnosed as a compiled-only placeholder.");
            }
        }

        private static void CustomSchema()
        {
            foreach (var mode in new[] { "compatible", "missing", "wrong-type", "wrong-dimension", "unknown-schema" })
            using (var fixture = new Fixture("custom-schema-" + mode))
            {
                const string name = "Custom/Ink Surface";
                var source = Build(fixture, name);
                fixture.Write("export/Assets/Legacy.shader", "Shader \"" + name + "\" {\nProperties {\n" +
                    "// _Comment (\"Not a property\", 2D) = \"white\" {}\n" +
                    "[MainTexture] _BaseMap (\"https://example.com/texture\", 2D) = \"white\" {}\n" +
                    "_Color (\"Tint\", Color) = (1,1,1,1)\n_Strength (\"Strength\", Range(0, 1)) = 1\n}\n" +
                    "//DummyShaderTextExporter\nSubShader { Pass { } } }\n");
                var properties = new Dictionary<string, string> { ["_BaseMap"] = "Texture2D", ["_Color"] = "Color", ["_Strength"] = "Float" };
                if (mode == "missing") properties.Remove("_Strength");
                if (mode == "wrong-type") properties["_BaseMap"] = "Vector";
                if (mode == "wrong-dimension") properties["_BaseMap"] = "TextureCube";
                var report = Import(fixture, source, new Dictionary<string, ShaderBinding> {
                    [name] = new ShaderBinding { Name = name, Guid = TargetShaderGuid, FileId = 123456,
                        PropertyTypes = mode == "unknown-schema" ? null : properties }
                });
                var output = fixture.PathFor("project/Assets/Recovered");
                bool compatible = mode == "compatible";
                Check.Equal(compatible ? 1 : 0, report.reusedShaders, "Only a verified property-compatible implementation may reconnect: " + mode);
                var material = File.ReadAllText(Path.Combine(output, "Skin.mat"));
                Check.True(material.Contains(KeywordBlock) && material.Contains("m_Scale: {x: 4, y: 2}") && material.Contains("_SSRTemporalMul: 0.7"), "Custom reconnection must preserve saved properties and keyword lists: " + mode);
                Check.True(compatible ? material.Contains("m_Shader: {fileID: 123456, guid: " + TargetShaderGuid) : File.Exists(Path.Combine(output, "Legacy.shader")), "Unverified implementations must retain their source material/shader reference: " + mode);
                Check.True(compatible || report.warnings.Any(w => w.Contains("Rejected same-name shader") && w.Contains("incompatible properties")), "Rejected schemas must name the incompatibility: " + mode);
            }
        }

        private static void BottleContracts()
        {
            var empty = new Dictionary<string, string>();
            Check.True(ShaderSourceRecovery.IncompatibleProperties("DynamicLiquidBottle/Amber Liquid", empty, empty).Contains("_MotionOrigin"), "A same-name liquid stand-in cannot omit the slosh origin.");
            Check.True(ShaderSourceRecovery.IncompatibleProperties("DynamicLiquidBottle/Glass", empty, empty).Contains("_WallThickness"), "A same-name glass stand-in cannot omit optical thickness.");
            var glass = new Dictionary<string, string> {
                ["_FillLUT"] = "Texture2D", ["_FillLevel"] = "Range", ["_Absorption"] = "Vector",
                ["_IOR"] = "Float", ["_WallThickness"] = "Float", ["_Imperfections"] = "Texture2D"
            };
            Check.Equal(0, ShaderSourceRecovery.IncompatibleProperties("DynamicLiquidBottle/Glass", empty, glass).Length, "A native bottle glass schema supports exact implementation reconnection.");
            Check.True(ShaderSourceRecovery.IsCompiledDump("Shader \"Original\" { SubShader { Pass { Program \"vp\" { SubProgram \"d3d11\" { } } } } }"), "GPU assembly dumps are not authoring source.");
            Check.True(!ShaderSourceRecovery.IsCompiledDump("Shader \"Original\" { // Program \"vp\"\nSubShader { Pass { } } }"), "Comment text cannot classify real authoring source as compiled assembly.");
            Check.True(ShaderSourceRecovery.Limitation("DynamicLiquidBottle/Glass", empty.Keys).Contains("fill lookup"), "Known bottle diagnostics explain the missing implementation and retained LUT.");
        }
    }
}
