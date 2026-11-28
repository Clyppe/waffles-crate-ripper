using System.Collections.Generic;

namespace Waffles.CrateRipper
{
    public sealed class ScriptBinding
    {
        public string FullTypeName;
        public string Guid;
        public long FileId;
    }

    public sealed class ShaderBinding
    {
        public string Name;
        // Name stays the exported shader identity. ReplacementName describes an
        // explicitly selected compatible installed shader, when it differs.
        public string ReplacementName;
        public string Guid;
        public long FileId;
        // Actual compiled property schema, captured from the installed Shader.
        // A matching name alone must not reconnect a custom shader to a flat
        // stand-in that omits its original inputs.
        public Dictionary<string, string> PropertyTypes;
        public bool Reconstructed;
    }

    public sealed class RecoveryReport
    {
        public int copiedFiles;
        public int repairedScriptReferences;
        public int reusedShaders;
        public int repairedStaticRenderers;
        public int repairedMeshBounds;
        public int recoveredMaterials;
        public int unresolvedMaterials;
        public int reconstructedMaterials;
        public List<string> warnings = new List<string>();
        public List<string> missingScripts = new List<string>();
        public List<string> recoveredScriptIdentities = new List<string>();
        public List<string> prefabs = new List<string>();
        public List<string> scenes = new List<string>();
        public List<string> avatarFbxFiles = new List<string>();
        public List<string> spawnPolicies = new List<string>();
        public List<string> missingSpawnPolicies = new List<string>();
        public List<string> recoveredSourceFiles = new List<string>();
        public List<string> quarantinedFiles = new List<string>();
        public List<string> missingAssetReferences = new List<string>();
        public string outputFolder;
    }
}
