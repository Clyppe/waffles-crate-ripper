using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;
using UnityEditor;

namespace Waffles.CrateRipper
{
    internal static class ShaderIncludeRecovery
    {
        internal static int RepairFolder(string folder, IList<string> notes)
        {
            var candidates = AssetDatabase.GetAllAssetPaths().Where(path =>
                path == "Assets/TextMesh Pro/Shaders/SDFFunctions.hlsl" || path == "Assets/TextMeshPro/Shaders/SDFFunctions.hlsl" ||
                (path.StartsWith("Packages/com.unity.textmeshpro/", StringComparison.Ordinal) && path.EndsWith("/SDFFunctions.hlsl", StringComparison.Ordinal)))
                .Where(path => File.Exists(MaterialShaderRecovery.PhysicalPath(path))).Distinct(StringComparer.Ordinal).ToArray();
            int count = 0;
            var changed = new List<string>();
            foreach (var physical in Directory.EnumerateFiles(MaterialShaderRecovery.PhysicalPath(folder), "*", SearchOption.AllDirectories))
            {
                var extension = Path.GetExtension(physical);
                if (extension != ".shader" && extension != ".hlsl" && extension != ".cginc") continue;
                string source = File.ReadAllText(physical);
                string result = ShaderSourceRecovery.RepairTmpIncludes(source, candidates, path => File.Exists(MaterialShaderRecovery.PhysicalPath(path)), notes, physical);
                if (result == source) continue;
                string root = Directory.GetParent(UnityEngine.Application.dataPath).FullName;
                string assetPath = physical.Substring(root.Length + 1).Replace('\\', '/');
                string backup = Path.Combine(root, folder, "_ShaderRecoveryOriginals", "IncludeSources", AssetDatabase.AssetPathToGUID(assetPath) + extension + ".txt");
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                if (!File.Exists(backup)) File.Copy(physical, backup, false);
                File.WriteAllText(physical, result);
                changed.Add(assetPath); count++;
            }
            foreach (var path in changed) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            return count;
        }
    }
}
