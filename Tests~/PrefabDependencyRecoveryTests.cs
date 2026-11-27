using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Waffles.CrateRipper.Tests
{
    internal static class PrefabDependencyRecoveryTests
    {
        public static void Register(List<KeyValuePair<string, Action>> tests)
        {
            Add(tests, "Prefab external recovery copies exact recursive closure", () => WithRecovered((f, r) =>
                Check.Equal(11, r.copiedAssets, "Only the eleven concrete referenced assets should be gathered.")));
            Add(tests, "Prefab external recovery reports unresolved concrete GUIDs", () => WithRecovered((f, r) =>
                Check.True(r.missingGuids.SequenceEqual(new[] { Id(99) }), "Only the deliberately absent GUID should remain unresolved.")));
            Add(tests, "Prefab external recovery follows nested shader includes", () => WithRecovered((f, r) =>
                Check.True(r.copiedPaths.Contains("Assets/Shaders/Includes/Nested.cginc"), "Relative include_with_pragmas must be followed recursively.")));
            Add(tests, "Prefab external recovery retains exact owner sidecars", () => WithRecovered((f, r) =>
                Check.True(r.copiedPaths.Contains("Assets/Texture.png.resS"), "A texture's exact sibling payload must be gathered.")));
            Add(tests, "Prefab external recovery follows explicit streaming paths", () => WithRecovered((f, r) =>
                Check.True(r.copiedPaths.Contains("Assets/Payload.bin"), "An explicitly referenced streaming payload must be gathered.")));
            Add(tests, "Prefab external recovery follows escaped ShaderGraph GUIDs", () => WithRecovered((f, r) =>
                Check.True(r.copiedPaths.Contains("Assets/Stream.asset"), "Asset references embedded in escaped graph JSON must be followed.")));
            Add(tests, "Prefab external recovery excludes unrelated export content", () => WithRecovered((f, r) =>
                Check.True(!r.copiedPaths.Any(p => p.Contains("Unrelated") || p.Contains("UnusedDup")), "Neither unrelated assets nor irrelevant duplicate GUIDs should be copied.")));
            Add(tests, "Prefab external recovery leaves export bytes unchanged", SourceUnchanged);
            Add(tests, "Prefab external staging preserves source metadata GUIDs", () => WithRecovered((f, r) =>
                Check.True(File.ReadAllText(Path.Combine(f.Stage, "Assets/Texture.png.meta")).Contains(Id(19)), "GUID remapping belongs to the later import step, not dependency staging.")));
            Add(tests, "Prefab external recovery is idempotent", Idempotent);
            Add(tests, "Complete staged prefabs skip the external GUID index", CompleteSkipsIndex);
            Add(tests, "Prefab external recovery refuses requested duplicate GUIDs", DuplicateRefused);
            Add(tests, "Duplicate external GUID failure leaves staging unchanged", DuplicateUnchanged);
            Add(tests, "Prefab external recovery refuses conflicting staged paths", CollisionRefused);
            Add(tests, "Conflicting external path failure leaves staging unchanged", CollisionUnchanged);
            Add(tests, "Prefab external recovery honors cancellation before work", Cancellation);
            Add(tests, "Prefab external recovery follows parent folder importer references", () => WithRecovered((f, r) =>
                Check.True(r.copiedPaths.Contains("Assets/FolderDependency.asset"), "References in selected files' parent folder metadata must be included without copying siblings.")));
        }

        private static void Add(List<KeyValuePair<string, Action>> tests, string name, Action action)
        { tests.Add(new KeyValuePair<string, Action>(name, action)); }

        private static void WithRecovered(Action<DependencyFixture, PrefabDependencyRecoveryReport> check)
        {
            using (var fixture = new DependencyFixture())
                check(fixture, PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportProject));
        }

        private static void SourceUnchanged()
        {
            using (var fixture = new DependencyFixture())
            {
                var before = Snapshot(fixture.ExportAssets);
                PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportAssets);
                Check.True(Same(before, Snapshot(fixture.ExportAssets)), "An external export is a read-only recovery source.");
            }
        }

        private static void Idempotent()
        {
            using (var fixture = new DependencyFixture())
            {
                PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportAssets);
                var before = Snapshot(fixture.Stage);
                var repeat = PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportAssets);
                Check.Equal(0, repeat.copiedAssets, "Existing staged GUIDs should satisfy repeated requests.");
                Check.True(Same(before, Snapshot(fixture.Stage)), "A repeated recovery must not rewrite staged assets.");
            }
        }

        private static void CompleteSkipsIndex()
        {
            using (var fixture = new DependencyFixture())
            {
                PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportAssets);
                var path = Path.Combine(fixture.Stage, "Assets/Root.prefab");
                var text = File.ReadAllText(path).Replace("\n  reference99: {fileID: 100, guid: " + Id(99) + ", type: 2}", "");
                File.WriteAllText(path, text);
                var complete = PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportAssets);
                Check.Equal(0, complete.indexedAssets, "A complete prefab must not trigger a scan of the full game export.");
                Check.Equal(0, complete.copiedAssets, "A complete prefab must not copy additional external assets.");
            }
        }

        private static void DuplicateRefused()
        {
            using (var fixture = new DependencyFixture())
            {
                var stage = fixture.WriteStage("duplicate", Yaml(46));
                var error = Check.Throws<InvalidDataException>(() => PrefabDependencyRecovery.Recover(stage, fixture.ExportAssets), "A requested ambiguous GUID must fail");
                Check.True(error.Message.Contains("Ambiguous exported GUID"), "The failure should identify GUID ambiguity rather than choose a filename.");
            }
        }

        private static void DuplicateUnchanged()
        {
            using (var fixture = new DependencyFixture())
            {
                var stage = fixture.WriteStage("duplicate", Yaml(46));
                var before = Snapshot(stage);
                Check.Throws<InvalidDataException>(() => PrefabDependencyRecovery.Recover(stage, fixture.ExportAssets), "Duplicate GUID must fail before copying");
                Check.True(Same(before, Snapshot(stage)), "A failed duplicate-GUID preflight must not partially copy dependencies.");
            }
        }

        private static void CollisionRefused()
        {
            using (var fixture = new DependencyFixture())
            {
                var stage = fixture.CollisionStage();
                var error = Check.Throws<InvalidDataException>(() => PrefabDependencyRecovery.Recover(stage, fixture.ExportAssets), "A different-GUID path collision must fail");
                Check.True(error.Message.Contains("path collision"), "The failure should identify the collision rather than overwrite the staged asset.");
            }
        }

        private static void CollisionUnchanged()
        {
            using (var fixture = new DependencyFixture())
            {
                var stage = fixture.CollisionStage();
                var before = Snapshot(stage);
                Check.Throws<InvalidDataException>(() => PrefabDependencyRecovery.Recover(stage, fixture.ExportAssets), "Path collision must fail before copying");
                Check.True(Same(before, Snapshot(stage)), "Collision rejection must preserve the entire existing stage.");
            }
        }

        private static void Cancellation()
        {
            using (var fixture = new DependencyFixture())
            {
                var before = Snapshot(fixture.Stage);
                Check.Throws<OperationCanceledException>(() => PrefabDependencyRecovery.Recover(fixture.Stage, fixture.ExportAssets, new CancellationToken(true)), "Cancellation must occur before scanning or copying");
                Check.True(Same(before, Snapshot(fixture.Stage)), "A canceled recovery must leave staging unchanged.");
            }
        }

        private static string Id(int number) { return "f" + number.ToString("x31"); }
        private static string Yaml(params int[] references)
        {
            return "%YAML 1.1\n--- !u!1 &1000\nFixture:\n" + string.Join("\n", references.Select(i =>
                "  reference" + i + ": {fileID: 100, guid: " + Id(i) + ", type: 2}"));
        }
        private static Dictionary<string, string> Snapshot(string directory)
        {
            return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .ToDictionary(p => p, p => Convert.ToBase64String(File.ReadAllBytes(p)), StringComparer.Ordinal);
        }
        private static bool Same(Dictionary<string, string> first, Dictionary<string, string> second)
        {
            return first.Count == second.Count && first.All(pair => second.TryGetValue(pair.Key, out var value) && value == pair.Value);
        }

        private sealed class DependencyFixture : IDisposable
        {
            private readonly Fixture fixture = new Fixture("prefab-dependencies");
            internal string Stage { get { return fixture.PathFor("stage"); } }
            internal string ExportProject { get { return fixture.PathFor("ExportedProject"); } }
            internal string ExportAssets { get { return fixture.PathFor("ExportedProject/Assets"); } }

            internal DependencyFixture()
            {
                fixture.Asset("stage/Assets/Root.prefab", Id(1), Yaml(17, 18, 99));
                Export("Mesh.asset", Yaml(), 17);
                Export("Material.mat", Yaml(19, 20, 21), 18);
                Export("Texture.png", "binarytexture", 19);
                Export("Texture.png.resS", "exact-owned-payload");
                Export("Shaders/Working.shader", "Shader \"Example\" {\n#include \"Includes/Common.hlsl\"\n}", 20);
                Export("Shaders/Includes/Common.hlsl", "#include_with_pragmas \"Nested.cginc\"\n");
                Export("Shaders/Includes/Nested.cginc", "float4 Nested() { return 1; }\n");
                Export("Shaders.meta", "fileFormatVersion: 2\nguid: " + Id(24) + "\nDefaultImporter:\n  externalObjects: [{fileID: 100, guid: " + Id(23) + ", type: 2}]\n");
                Export("FolderDependency.asset", Yaml(), 23);
                Export("Graph.shadergraph", "{\"m_SerializedTexture\":\"{\\\"guid\\\":\\\"" + Id(22) + "\\\"}\"}", 21);
                Export("Stream.asset", Yaml() + "\n  m_StreamData:\n    offset: 0\n    size: 17\n    path: Payload.bin\n", 22);
                Export("Payload.bin", "explicit-streaming-resource");
                Export("Unrelated.prefab", Yaml(), 45);
                Export("UnusedDupOne.asset", Yaml(), 46);
                Export("UnusedDupTwo.asset", Yaml(), 46);
            }

            private void Export(string path, string text, int? guid = null)
            {
                if (guid.HasValue) fixture.Asset("ExportedProject/Assets/" + path, Id(guid.Value), text);
                else fixture.Write("ExportedProject/Assets/" + path, text);
            }
            internal string WriteStage(string name, string text)
            {
                fixture.Asset(name + "/Assets/Root.prefab", Id(1), text);
                return fixture.PathFor(name);
            }
            internal string CollisionStage()
            {
                var stage = WriteStage("collision", Yaml(17));
                fixture.Asset("collision/Assets/Mesh.asset", Id(68), Yaml());
                return stage;
            }
            public void Dispose() { fixture.Dispose(); }
        }
    }
}
