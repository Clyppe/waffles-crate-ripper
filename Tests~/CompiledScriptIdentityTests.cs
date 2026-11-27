using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Waffles.CrateRipper.Tests
{
    internal sealed class CompiledFixtureOne { }
    internal sealed class CompiledFixtureTwo { }
    internal static class CompiledScriptIdentityTests
    {
        private const string DllGuid = "c971b9e4b27aad5909a1ab488f7cb554";
        private const string OneGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string TwoGuid = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        public static void Register(List<KeyValuePair<string, Action>> tests)
        {
            tests.Add(new KeyValuePair<string, Action>("DLL MonoScript MD4 matches RFC vectors and ten actual CoreKey IDs", HashVectors));
            tests.Add(new KeyValuePair<string, Action>("Metadata-only DLL reader preserves distinct source GUID and local-ID type identities", MetadataTypes));
            tests.Add(new KeyValuePair<string, Action>("Recovery binds two DLL types sharing one GUID without executing source code", MultipleTypes));
            tests.Add(new KeyValuePair<string, Action>("Unknown DLL local IDs stay unresolved and source fields remain intact", UnknownType));
            tests.Add(new KeyValuePair<string, Action>("Conflicting explicit and compiled DLL identities fail before import", ConflictingType));
        }
        private static void HashVectors()
        {
            var vectors = new Dictionary<string, string> { { "", "31d6cfe0d16ae931b73c59d7e0c089c0" }, { "a", "bde52cb31de33e46245e05fbdbd6fb24" },
                { "abc", "a448017aaf21d8525fc10ae87aa6729d" }, { "message digest", "d9130a8164549fe818874806e1c7014b" },
                { "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", "043f8582f241db351ce627e153e7f0e4" },
                { "12345678901234567890123456789012345678901234567890123456789012345678901234567890", "e33b4ddc9c38f2199c3e7b164fcc0536" } };
            foreach (var pair in vectors) Check.Equal(pair.Value, BitConverter.ToString(CompiledScriptIdentity.Md4(Encoding.UTF8.GetBytes(pair.Key))).Replace("-", "").ToLowerInvariant(), "MD4 standard vector");
            var actual = new Dictionary<string, int> {
                { "SLZ.Marrow.InteractableHost", 82622361 }, { "SLZ.Marrow.Interaction.RigidbodySettings", -1684892577 },
                { "SLZ.Marrow.ImpactProperties", -322213003 }, { "SLZ.Marrow.ImpactSFX", -827070187 }, { "SLZ.Marrow.Pool.Poolee", 410334113 },
                { "SLZ.Marrow.Interaction.MarrowEntity", -348586632 }, { "SLZ.Marrow.Interaction.MarrowBody", -172886087 },
                { "SLZ.Marrow.VoidLogic.DamageVolume", -521944823 }, { "SLZ.Marrow.VoidLogic.PowerSource", -1510530223 },
                { "SLZ.Marrow.Interaction.Tracker", 1307950046 } };
            foreach (var pair in actual) { int dot = pair.Key.LastIndexOf('.'); Check.Equal(pair.Value, CompiledScriptIdentity.FileId(pair.Key.Substring(0, dot), pair.Key.Substring(dot + 1)), "Actual CoreKey script ID " + pair.Key); }
        }
        private static int Id(Type type) { return CompiledScriptIdentity.FileId(type.Namespace, type.Name); }
        private static void MetadataTypes()
        {
            var map = CompiledScriptIdentity.Read(typeof(CompiledFixtureOne).Assembly.Location, DllGuid);
            Check.Equal(typeof(CompiledFixtureOne).FullName, map[CompiledScriptIdentity.Key(DllGuid, Id(typeof(CompiledFixtureOne)))], "First exact DLL type metadata");
            Check.Equal(typeof(CompiledFixtureTwo).FullName, map[CompiledScriptIdentity.Key(DllGuid, Id(typeof(CompiledFixtureTwo)))], "Second exact DLL type metadata");
            Check.True(Id(typeof(CompiledFixtureOne)) != Id(typeof(CompiledFixtureTwo)), "Shared DLL GUID does not collapse distinct type IDs");
        }
        private static string Block(long id, int component, string identifier = "")
        {
            return "--- !u!114 &" + component + "\nMonoBehaviour:\n  m_GameObject: {fileID: 1}\n  m_Script: {fileID: " + id + ", guid: " + DllGuid + ", type: 3}\n  m_EditorClassIdentifier: " + identifier + "\n  retainedValue: 713\n  scriptObject: {fileID: " + id + ", guid: " + DllGuid + ", type: 3}\n";
        }
        private static void RunImport(string text, Action<RecoveryReport, string> inspect)
        {
            using (var fixture = new Fixture("dll-script-identity"))
            {
                var source = fixture.PathFor("export");
                fixture.Asset("export/Root.prefab", "11111111111111111111111111111111", "%YAML 1.1\n" + text);
                fixture.WriteBytes("export/Source.dll", File.ReadAllBytes(typeof(CompiledFixtureOne).Assembly.Location));
                fixture.Write("export/Source.dll.meta", "fileFormatVersion: 2\nguid: " + DllGuid + "\n");
                string previous = Environment.CurrentDirectory;
                try
                {
                    Directory.CreateDirectory(fixture.PathFor("project/Assets")); Environment.CurrentDirectory = fixture.PathFor("project");
                    var scripts = new Dictionary<string, ScriptBinding> {
                        { typeof(CompiledFixtureOne).FullName, new ScriptBinding { FullTypeName = typeof(CompiledFixtureOne).FullName, Guid = OneGuid, FileId = 11500000 } },
                        { typeof(CompiledFixtureTwo).FullName, new ScriptBinding { FullTypeName = typeof(CompiledFixtureTwo).FullName, Guid = TwoGuid, FileId = 11500000 } } };
                    var result = RecoveryPipeline.Import(source, "Assets/Fixed", "Root.prefab", true, scripts);
                    inspect(result, File.ReadAllText("Assets/Fixed/Root.prefab"));
                    Check.True(!Directory.GetFiles("Assets/Fixed", "*.dll", SearchOption.AllDirectories).Any(), "Exported DLL stays inert, rather than loading into Unity");
                    Check.True(Directory.GetFiles("Assets/Fixed", "*.dll.txt", SearchOption.AllDirectories).Length == 1, "Original DLL bytes retained as inert source");
                }
                finally { Environment.CurrentDirectory = previous; }
            }
        }
        private static void MultipleTypes()
        {
            RunImport(Block(Id(typeof(CompiledFixtureOne)), 2) + Block(Id(typeof(CompiledFixtureTwo)), 3), (report, text) => {
                Check.Equal(2, report.repairedScriptReferences, "Both distinct types sharing one DLL GUID are repaired");
                Check.Equal(0, report.missingScripts.Count, "Both exact installed type bindings are available");
                Check.True(text.Contains("m_Script: {fileID: 11500000, guid: " + OneGuid) && text.Contains("m_Script: {fileID: 11500000, guid: " + TwoGuid), "Each type receives its own installed MonoScript GUID");
                Check.True(text.Contains("scriptObject: {fileID: 11500000, guid: " + TwoGuid), "Non-m_Script MonoScript object references use exact source local IDs too");
                Check.True(text.Contains("retainedValue: 713"), "All component fields survive binding");
                Check.Equal(2, report.recoveredScriptIdentities.Count, "Report records exact resolved source pairs");
            });
        }
        private static void UnknownType()
        {
            RunImport(Block(Id(typeof(CompiledFixtureOne)), 2) + Block(2147483647, 3), (report, text) => {
                Check.Equal(1, report.repairedScriptReferences, "Unknown source local ID is never guessed from another type sharing the GUID");
                Check.Equal(1, report.missingScripts.Count, "Unidentified component is reported");
                Check.True(report.missingScripts[0].Contains("fileID 2147483647"), "Report distinguishes missing types sharing a DLL GUID");
                Check.True(text.Contains("fileID: 2147483647, guid: " + DllGuid), "Unresolved script reference is preserved");
            });
        }
        private static void ConflictingType()
        {
            Check.Throws<InvalidDataException>(() => RunImport(Block(Id(typeof(CompiledFixtureOne)), 2, typeof(CompiledFixtureTwo).FullName), (r, t) => { }), "Conflicting identity must not bind an unrelated SDK type");
        }
    }
}
