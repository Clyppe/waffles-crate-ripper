using System;
using System.Collections.Generic;
using System.IO;
using File = Waffles.CrateRipper.LongPathFile;
using Directory = Waffles.CrateRipper.LongPathDirectory;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Waffles.CrateRipper
{
    public sealed class CrateRipperWindow : EditorWindow
    {
        [SerializeField] private List<CrateEntry> crates = new List<CrateEntry>();
        [SerializeField] private string sourceFolder = "";
        [SerializeField] private string sourceLabel = "";
        [SerializeField] private string backend = "";
        [SerializeField] private string outputRoot = "Assets/Ripped Crates";
        [SerializeField] private string search = "";
        [SerializeField] private CrateKindFilter crateKind = CrateKindFilter.All;
        [SerializeField] private bool reuseShaders = true;
        [SerializeField] private bool exportAvatarFbx = true;
        [SerializeField] private int selected;
        [SerializeField] private string exportedAssets = "";
        [SerializeField] private string pendingDestination = "";
        [SerializeField] private string lastOutput = "";
        [SerializeField] private bool pendingWholeMod;
        [SerializeField] private bool pendingIsMap;
        [SerializeField] private bool pendingIsAvatar;
        [SerializeField] private string pendingAvatarName = "";
        [SerializeField] private List<string> pendingAdditionalRoots = new List<string>();
        [SerializeField] private List<string> pendingWarnings = new List<string>();
        [SerializeField] private string pendingShaderInputCache = "";
        [SerializeField] private bool browsingWarehouse = true;
        [SerializeField] private GameObject prefabToFix;
        [SerializeField] private string prefabDependencyAssets = "";
        private string warehouseState;
        private double nextWarehousePoll;
        private Vector2 scroll;
        private string status = "Choose a crate or load a mod ZIP.";
        private string error = "";
        private bool busy;
        private CancellationTokenSource cancellation;
        private string[] exportedPrefabs;
        private int selectedPrefab;

        [MenuItem("Tools/Waffles/Crate Ripper")]
        public static void Open() { GetWindow<CrateRipperWindow>("Crate Ripper"); }

        private static string ProjectRoot { get { return Directory.GetParent(Application.dataPath).FullName; } }
        private static string CacheRoot { get { return Path.Combine(ProjectRoot, "Library", "CrateRipper"); } }
        private static string NewJob()
        {
            var folder = Path.Combine(CacheRoot, "Jobs", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        private void OnEnable()
        {
            minSize = new Vector2(630, 540);
            if (string.IsNullOrEmpty(backend)) backend = EditorPrefs.GetString("Waffles.CrateRipper.Backend", "");
            if (string.IsNullOrEmpty(prefabDependencyAssets)) prefabDependencyAssets = EditorPrefs.GetString(PrefabRepair.DependencySourcePreference, "");
            if (!string.IsNullOrEmpty(exportedAssets) && Directory.Exists(exportedAssets)) RefreshPrefabChoices();
            AssemblyReloadEvents.beforeAssemblyReload += Cancel;
            EditorApplication.update += PollWarehouse;
            EditorApplication.delayCall += RefreshOnOpen;
        }

        private void OnDisable()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Cancel;
            EditorApplication.update -= PollWarehouse;
            EditorApplication.delayCall -= RefreshOnOpen;
            Cancel();
        }

        private void RefreshOnOpen() { if (this != null && browsingWarehouse && !busy && string.IsNullOrEmpty(exportedAssets)) RefreshCrates(); }

        private void PollWarehouse()
        {
            if (!browsingWarehouse || busy || !string.IsNullOrEmpty(exportedAssets) || EditorApplication.timeSinceStartup < nextWarehousePoll) return;
            nextWarehousePoll = EditorApplication.timeSinceStartup + 1;
            var state = UnityBindings.WarehouseState();
            if (state != warehouseState) RefreshCrates();
        }

        private void RefreshCrates()
        {
            var visible = VisibleCrates();
            var oldBarcode = visible.Count > selected && selected >= 0 ? visible[selected].Barcode : null;
            crates = UnityBindings.AvailableCrates(SetStatus);
            sourceFolder = "";
            sourceLabel = "";
            browsingWarehouse = true;
            warehouseState = UnityBindings.WarehouseState();
            var current = VisibleCrates();
            selected = string.IsNullOrEmpty(oldBarcode) ? 0 : Math.Max(current.FindIndex(c => c.Barcode == oldBarcode), 0);
            ClearPending();
            SetStatus("Found " + crates.Count + " available crates from the Marrow warehouse and project.");
        }
        private void Cancel() { cancellation?.Cancel(); }
        private void SetStatus(string value) { status = value; Repaint(); }
        private IProgress<string> Progress() { return new Progress<string>(SetStatus); }

        private async void Run(Func<CancellationToken, Task> operation)
        {
            if (busy) return;
            busy = true; error = "";
            cancellation = new CancellationTokenSource();
            try { await operation(cancellation.Token); }
            catch (OperationCanceledException) { SetStatus("Cancelled. Partial imports are listed in the output folder if copying had started."); }
            catch (Exception exception) { error = exception.Message; Debug.LogException(exception); SetStatus("Could not complete the import. Check the message below."); }
            finally { busy = false; cancellation.Dispose(); cancellation = null; Repaint(); }
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("Waffles Crate Ripper", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Pick a spawnable, avatar or map crate, or extract an entire mod. Maps keep editable scenes; avatars keep their rig, meshes and referenced assets in a named folder.", MessageType.Info);
            using (new EditorGUI.DisabledScope(busy))
            {
                EditorGUILayout.LabelField("Fix an existing prefab", EditorStyles.boldLabel);
                prefabToFix = (GameObject)EditorGUILayout.ObjectField("Prefab", prefabToFix, typeof(GameObject), false);
                EditorGUILayout.BeginHorizontal();
                var dependencyFolder = EditorGUILayout.TextField("Missing assets source", prefabDependencyAssets);
                if (dependencyFolder != prefabDependencyAssets) { prefabDependencyAssets = dependencyFolder; EditorPrefs.SetString(PrefabRepair.DependencySourcePreference, dependencyFolder); }
                if (GUILayout.Button("Browse", GUILayout.Width(65)))
                {
                    var folder = EditorUtility.OpenFolderPanel("Select the complete exported Assets folder", prefabDependencyAssets, "");
                    if (folder.Length > 0) { prefabDependencyAssets = folder; EditorPrefs.SetString(PrefabRepair.DependencySourcePreference, folder); }
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.HelpBox("If this prefab has missing meshes, materials or textures, choose the complete Assets folder it came from. Recovery follows exact asset IDs and includes only referenced dependencies.", MessageType.None);
                EditorGUILayout.HelpBox("Creates a repaired copy and gathers its referenced assets in Assets/FIXED PREFABS. Your original stays unchanged. Matching scripts and SDKs must be installed to reconnect missing components.", MessageType.None);
                using (new EditorGUI.DisabledScope(!PrefabRepair.IsPrefab(prefabToFix)))
                    if (GUILayout.Button("Fix prefab and gather assets"))
                    {
                        var chosen = prefabToFix;
                        Run(async token => {
                            SetStatus("Gathering prefab assets and reconnecting installed scripts...");
                            await Task.Yield();
                            var result = await PrefabRepair.FixAsync(chosen, token, prefabDependencyAssets);
                            lastOutput = result.outputFolder;
                            Selection.activeObject = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
                            EditorGUIUtility.PingObject(Selection.activeObject);
                            SetStatus("Fixed prefab in " + result.outputFolder + ". " + result.warnings.Count + " items need review; see prefab-fix-report.json.");
                        });
                    }
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Source", EditorStyles.boldLabel);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Load mod ZIP"))
                {
                    var zip = EditorUtility.OpenFilePanel("Select BONELAB mod ZIP", "", "zip");
                    if (zip.Length > 0) Run(token => LoadZip(zip, token));
                }
                if (GUILayout.Button("Load mod folder"))
                {
                    var folder = EditorUtility.OpenFolderPanel("Select mod or Mods folder", DefaultMods(), "");
                    if (folder.Length > 0) Run(token => LoadFolder(folder, token));
                }
                if (GUILayout.Button("All available crates")) RefreshCrates();
                EditorGUILayout.EndHorizontal();
                if (browsingWarehouse) EditorGUILayout.LabelField("Marrow Asset Warehouse · built-in, loaded mod and project crates", EditorStyles.wordWrappedMiniLabel);
                if (!string.IsNullOrEmpty(sourceFolder)) EditorGUILayout.LabelField(sourceFolder, EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.BeginHorizontal();
                search = EditorGUILayout.TextField("Find crate", search);
                crateKind = (CrateKindFilter)EditorGUILayout.EnumPopup(crateKind, GUILayout.Width(125));
                EditorGUILayout.EndHorizontal();
                var visible = VisibleCrates();
                selected = Mathf.Clamp(selected, 0, Math.Max(visible.Count - 1, 0));
                if (visible.Count > 0) selected = EditorGUILayout.Popup("Crate", selected, visible.Select(c => c.ToString()).ToArray());
                else EditorGUILayout.HelpBox("No matching crates yet. The list refreshes as Marrow loads its pallets. You can also load a ZIP/folder or choose All to show maps and avatars too.", MessageType.None);
                if (visible.Count > 0)
                {
                    EditorGUILayout.LabelField(visible[selected].Barcode, EditorStyles.wordWrappedMiniLabel);
                    if (!string.IsNullOrEmpty(visible[selected].OriginalAssetPath)) EditorGUILayout.LabelField(visible[selected].OriginalAssetPath, EditorStyles.wordWrappedMiniLabel);
                    if (!string.IsNullOrEmpty(visible[selected].SourceFolder)) EditorGUILayout.LabelField("Pallet source: " + visible[selected].SourceFolder, EditorStyles.wordWrappedMiniLabel);
                }
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Extraction backend", EditorStyles.boldLabel);
                EditorGUILayout.BeginHorizontal();
                backend = EditorGUILayout.TextField("AssetRipper", backend);
                if (GUILayout.Button("Browse", GUILayout.Width(65)))
                {
                    var exe = EditorUtility.OpenFilePanel("Select AssetRipper executable", "", "exe");
                    if (exe.Length > 0) { backend = exe; EditorPrefs.SetString("Waffles.CrateRipper.Backend", backend); }
                }
                EditorGUILayout.EndHorizontal();
                if (!File.Exists(backend) && GUILayout.Button("Download official AssetRipper " + AssetRipperBackend.BackendVersion))
                    Run(async token => {
                        backend = await AssetRipperBackend.DownloadBackendAsync(Path.Combine(CacheRoot, "Backend"), Progress(), token);
                        EditorPrefs.SetString("Waffles.CrateRipper.Backend", backend);
                    });
                outputRoot = EditorGUILayout.TextField("Output folder", outputRoot);
                reuseShaders = EditorGUILayout.Toggle("Recover material shaders", reuseShaders);
                exportAvatarFbx = EditorGUILayout.Toggle("Export avatar rig as FBX", exportAvatarFbx);
                EditorGUILayout.HelpBox("Reconnects installed shaders and replaces supported placeholder materials with textured equivalents. Specialized effects that cannot be recovered are listed in the report. Missing scripts remain in the recovered source folder.", MessageType.None);
                EditorGUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(visible.Count == 0))
                    if (GUILayout.Button("Rip selected crate", GUILayout.Height(32)))
                    { var chosen = visible[selected]; Run(token => Rip(chosen, false, token)); }
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(sourceFolder)))
                    if (GUILayout.Button("Rip entire mod / ZIP", GUILayout.Height(32)))
                        Run(token => Rip(null, true, token));
                EditorGUILayout.EndHorizontal();
                DrawPending();
                using (new EditorGUI.DisabledScope(!AssetDatabase.IsValidFolder(outputRoot)))
                    if (GUILayout.Button("Export FBX rigs from recovered avatars"))
                    {
                        Run(async token =>
                        {
                            await Task.Yield();
                            SetStatus("Finding recovered avatar prefabs and exporting their rigs...");
                            var sources = AvatarFbxExport.DiscoverFolder(outputRoot);
                            var report = AvatarFbxExport.ExportFolder(outputRoot, sources, token);
                            lastOutput = outputRoot;
                            SetStatus("Exported " + report.exportedFiles.Count + " avatar FBX rigs. See FBX and avatar-fbx-report.json in the output folder.");
                        });
                    }
                using (new EditorGUI.DisabledScope(!AssetDatabase.IsValidFolder(outputRoot)))
                    if (GUILayout.Button("Repair map meshes and materials in output folder"))
                    {
                        Run(async token =>
                        {
                            await Task.Yield();
                            SetStatus("Checking recovered meshes, bounds and materials...");
                            var repaired = RepairRendering(outputRoot, reuseShaders, token);
                            lastOutput = outputRoot;
                            SetStatus(RepairStatus(repaired) + " See map-repair-summary.json and map-geometry-repair-report.json.");
                        });
                    }
            }
            if (busy)
            {
                EditorGUILayout.Space();
                if (GUILayout.Button("Cancel operation")) Cancel();
            }
            EditorGUILayout.LabelField(status, EditorStyles.wordWrappedLabel);
            if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Error);
            if (!string.IsNullOrEmpty(lastOutput))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Show extracted folder"))
                { var asset = AssetDatabase.LoadMainAssetAtPath(lastOutput); if (asset != null) { EditorGUIUtility.PingObject(asset); Selection.activeObject = asset; } }
                if (GUILayout.Button("Open repair report"))
                {
                    var path = Path.Combine(ProjectRoot, lastOutput, "map-repair-summary.json");
                    if (File.Exists(Path.Combine(ProjectRoot, lastOutput, "prefab-fix-report.json"))) path = Path.Combine(ProjectRoot, lastOutput, "prefab-fix-report.json");
                    if (!File.Exists(path)) path = Path.Combine(ProjectRoot, lastOutput, "recovery-report.json");
                    if (File.Exists(path)) EditorUtility.RevealInFinder(path);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        private List<CrateEntry> VisibleCrates()
        {
            return crates.Where(c => SourceCatalog.MatchesKind(c, crateKind) &&
                (string.IsNullOrWhiteSpace(search) || (c.Name + " " + c.Barcode + " " + c.PalletName).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        }

        private static string DefaultMods()
        { return Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "..", "LocalLow", "Stress Level Zero", "BONELAB", "Mods")); }

        private async Task LoadZip(string zip, CancellationToken token)
        {
            ClearPending();
            var folder = Path.Combine(NewJob(), "Source");
            var progress = Progress();
            await Task.Run(() => SourceCatalog.ExtractZip(zip, folder, token, progress), token);
            await LoadFolder(folder, token, Path.GetFileNameWithoutExtension(zip));
        }

        private async Task LoadFolder(string folder, CancellationToken token, string label = null)
        {
            ClearPending();
            browsingWarehouse = false;
            sourceFolder = Path.GetFullPath(folder);
            sourceLabel = label ?? Path.GetFileName(sourceFolder.TrimEnd(Path.DirectorySeparatorChar));
            SetStatus("Reading pallet metadata...");
            crates = await Task.Run(() => SourceCatalog.ReadPallets(sourceFolder), token);
            token.ThrowIfCancellationRequested();
            UnityBindings.ResolveCatalogPaths(crates, SetStatus);
            selected = 0;
            SetStatus("Found " + crates.Count + " crates. Pick a crate or rip the entire source.");
        }

        private string Destination(string name)
        {
            var root = outputRoot.Replace('\\', '/').TrimEnd('/');
            var fullRoot = Path.GetFullPath(Path.Combine(ProjectRoot, root));
            if (!root.StartsWith("Assets/", StringComparison.Ordinal) || !fullRoot.StartsWith(Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Output must be a folder inside Assets, for example Assets/Ripped Crates.");
            var folder = root + "/" + SourceCatalog.FolderName(name);
            var unique = folder;
            int suffix = 2;
            while (Directory.Exists(Path.Combine(ProjectRoot, unique)) || File.Exists(Path.Combine(ProjectRoot, unique)) || File.Exists(Path.Combine(ProjectRoot, unique + ".meta")))
                unique = folder + " (" + suffix++ + ")";
            return unique;
        }

        private async Task Rip(CrateEntry crate, bool wholeMod, CancellationToken token)
        {
            ClearPending();
            var job = NewJob();
            var destination = Destination(wholeMod ? ModName() : crate.Name);
            File.WriteAllText(Path.Combine(job, "request.json"), Newtonsoft.Json.JsonConvert.SerializeObject(new {
                wholeMod, sourceFolder, destination, crate
            }, Newtonsoft.Json.Formatting.Indented));
            var progress = Progress();
            string assets;
            string prefab = null;
            var additionalRoots = new List<string>();
            var importWarnings = new List<string>();
            var avatarSources = new List<AvatarFbxSource>();
            string shaderInputCache = "";
            if (!wholeMod && !string.IsNullOrEmpty(crate.LocalPrefabPath))
            {
                SetStatus("Gathering project crate dependencies...");
                assets = UnityBindings.StageProjectCrate(crate, job);
                if (!string.IsNullOrWhiteSpace(prefabDependencyAssets))
                {
                    SetStatus("Finding missing project-crate assets in the selected export...");
                    var dependencySource = prefabDependencyAssets;
                    var recovered = await Task.Run(() => PrefabDependencyRecovery.Recover(assets, dependencySource, token), token);
                    importWarnings.AddRange(recovered.warnings);
                }
                prefab = crate.LocalPrefabPath;
                additionalRoots = (crate.AdditionalAssets ?? new List<CrateAssetEntry>()).Select(a => a.LocalAssetPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
            }
            else
            {
                if (!File.Exists(backend)) throw new InvalidOperationException("Download or select AssetRipper first.");
                var input = sourceFolder;
                if (!wholeMod)
                {
                    SetStatus("Resolving the selected crate's bundle dependencies...");
                    var files = UnityBindings.BundleFiles(crate);
                    input = await Task.Run(() => BundleStaging.Stage(files, Path.Combine(job, "SelectedBundles"), token, progress), token);
                    SetStatus("Extracting " + files.Count + " bundles belonging to the selected crate and its dependencies...");
                }
                if (string.IsNullOrEmpty(input)) throw new InvalidOperationException("Load the mod folder or ZIP containing this crate first.");
                if (reuseShaders)
                {
                    SetStatus("Preserving known signed shader lookup data...");
                    shaderInputCache = SignedShaderInputs.Capture(input, job, importWarnings, token);
                }
                assets = await AssetRipperBackend.ExportAsync(backend, input, Path.Combine(job, "Export"), progress, token);
                token.ThrowIfCancellationRequested();
                if (!wholeMod)
                {
                    prefab = UnityBindings.MatchPrefab(assets, crate);
                    additionalRoots = UnityBindings.MatchAdditionalAssets(assets, crate, out var additionalWarnings);
                    importWarnings.AddRange(additionalWarnings);
                }
            }
            if (!wholeMod && string.IsNullOrEmpty(prefab))
            {
                exportedAssets = assets; pendingDestination = destination; pendingWholeMod = false;
                pendingIsMap = SourceCatalog.IsMap(crate); pendingAdditionalRoots = additionalRoots; pendingWarnings = importWarnings;
                pendingShaderInputCache = shaderInputCache;
                pendingIsAvatar = SourceCatalog.MatchesKind(crate, CrateKindFilter.Avatars);
                pendingAvatarName = crate.Name;
                RefreshPrefabChoices();
                SetStatus("Export complete. The catalog did not identify one exact scene/prefab. Choose its root below to finish the crate import.");
                return;
            }
            if (!wholeMod && SourceCatalog.MatchesKind(crate, CrateKindFilter.Avatars))
                avatarSources.Add(new AvatarFbxSource { Name = crate.Name, RelativePrefab = prefab });
            if (wholeMod)
                foreach (var avatar in crates.Where(c => SourceCatalog.MatchesKind(c, CrateKindFilter.Avatars)))
                {
                    try
                    {
                        string root = SourceCatalog.MatchMainAsset(assets, avatar);
                        if (string.IsNullOrEmpty(root)) importWarnings.Add("Avatar FBX skipped: the exact root for " + avatar.Name + " could not be identified.");
                        else avatarSources.Add(new AvatarFbxSource { Name = avatar.Name, RelativePrefab = root });
                    }
                    catch (Exception ex) { importWarnings.Add("Avatar FBX skipped for " + avatar.Name + ": " + ex.GetBaseException().Message); }
                }
            await Import(assets, destination, prefab, wholeMod, token, additionalRoots, importWarnings, avatarSources, shaderInputCache);
        }

        private string ModName()
        {
            var names = crates.Select(c => c.PalletName).Distinct().ToArray();
            return names.Length == 1 ? names[0] : sourceLabel;
        }

        private async Task Import(string assets, string destination, string prefab, bool wholeMod, CancellationToken token,
            List<string> additionalRoots = null, List<string> importWarnings = null, List<AvatarFbxSource> avatarSources = null, string shaderInputCache = null)
        {
            var scripts = UnityBindings.Scripts();
            var shaders = reuseShaders ? UnityBindings.Shaders() : null;
            SetStatus("Recovering dependencies and reconnecting installed scripts...");
            // Bind Unity objects on the editor thread; pure file work can run in the background.
            var report = await Task.Run(() => RecoveryPipeline.Import(assets, destination, prefab, wholeMod, scripts, shaders, token, additionalRoots), token);
            lastOutput = destination;
            AssetDatabase.Refresh();
            if (importWarnings != null) report.warnings.AddRange(importWarnings);
            SetStatus("Restoring editable map meshes and textured materials...");
            var rendering = RepairRendering(destination, reuseShaders, token, shaderInputCache);
            report.repairedStaticRenderers = rendering.repairedStaticRenderers;
            report.repairedMeshBounds = rendering.repairedMeshBounds;
            report.recoveredMaterials = rendering.recoveredMaterials;
            report.unresolvedMaterials = rendering.unresolvedMaterials;
            report.reconstructedMaterials = rendering.reconstructedMaterials;
            report.warnings.AddRange(rendering.warnings);
            File.WriteAllText(Path.Combine(ProjectRoot, destination, "recovery-report.json"),
                Newtonsoft.Json.JsonConvert.SerializeObject(report, Newtonsoft.Json.Formatting.Indented) + "\n");
            await ValidatePrefabs(report, token);
            if (exportAvatarFbx && avatarSources != null && avatarSources.Count > 0)
            {
                SetStatus("Exporting avatar skeletons and skinned meshes as FBX...");
                var fbx = AvatarFbxExport.ExportFolder(destination, avatarSources, token);
                report.avatarFbxFiles.AddRange(fbx.exportedFiles);
                report.warnings.AddRange(fbx.warnings);
                File.WriteAllText(Path.Combine(ProjectRoot, destination, "recovery-report.json"),
                    Newtonsoft.Json.JsonConvert.SerializeObject(report, Newtonsoft.Json.Formatting.Indented) + "\n");
            }
            ClearPending();
            SetStatus("Imported into " + destination + ". " + RepairStatus(rendering) + " " + report.avatarFbxFiles.Count + " FBX rigs exported; " + report.missingScripts.Count + " unresolved script entries. See the repair report.");
        }

        private sealed class RenderingRepairSummary
        {
            public int repairedStaticRenderers;
            public int repairedMeshBounds;
            public int recoveredMaterials;
            public int unresolvedMaterials;
            public int reconstructedMaterials;
            public List<string> warnings = new List<string>();
        }

        private static RenderingRepairSummary RepairRendering(string folder, bool materials, CancellationToken token, string shaderInputCache = null)
        {
            var result = new RenderingRepairSummary();
            var batches = StaticMeshRecovery.RepairFolder(folder, token);
            result.repairedStaticRenderers = batches.repairedRenderers;
            result.warnings.AddRange(batches.warnings);
            token.ThrowIfCancellationRequested();
            var geometry = MapGeometryRecovery.RepairFolder(folder, token);
            result.repairedMeshBounds = geometry.repairedBounds;
            result.warnings.AddRange(geometry.warnings);
            token.ThrowIfCancellationRequested();
            if (materials)
            {
                result.recoveredMaterials = MaterialShaderRecovery.RepairFolderWithInputs(folder, null, shaderInputCache);
                var unresolved = MaterialShaderRecovery.UnresolvedMaterials(folder);
                result.unresolvedMaterials = unresolved.Count;
                result.warnings.AddRange(unresolved);
                var reconstructed = KnownShaderRecovery.DescribeMaterials(folder);
                result.reconstructedMaterials = reconstructed.Count;
                result.warnings.AddRange(reconstructed);
            }
            File.WriteAllText(Path.Combine(ProjectRoot, folder, "map-repair-summary.json"),
                Newtonsoft.Json.JsonConvert.SerializeObject(result, Newtonsoft.Json.Formatting.Indented) + "\n");
            AssetDatabase.Refresh();
            return result;
        }

        private static string RepairStatus(RenderingRepairSummary value)
        {
            return "Restored " + value.repairedStaticRenderers + " static renderers, " + value.repairedMeshBounds +
                " mesh bounds and " + value.recoveredMaterials + " materials." +
                (value.reconstructedMaterials == 0 ? "" : " " + value.reconstructedMaterials + " material effects use compatible reconstructed shaders.") +
                (value.unresolvedMaterials == 0 ? "" : " " + value.unresolvedMaterials + " materials still require shader recovery.");
        }

        private static async Task ValidatePrefabs(RecoveryReport report, CancellationToken token)
        {
            var messages = new List<string>();
            foreach (var path in Directory.GetFiles(Path.Combine(ProjectRoot, report.outputFolder), "*.prefab", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                var assetPath = UnityBindings.Relative(ProjectRoot, path);
                try
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                    if (prefab == null) { messages.Add(assetPath + ": Unity could not load this prefab."); continue; }
                    int missing = prefab.GetComponentsInChildren<Transform>(true).Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
                    if (missing > 0) messages.Add(assetPath + ": " + missing + " missing script components.");
                }
                catch (Exception ex) { messages.Add(assetPath + ": " + ex.GetBaseException().Message); }
                await Task.Yield();
            }
            File.WriteAllText(Path.Combine(ProjectRoot, report.outputFolder, "unity-prefab-check.txt"),
                report.prefabs.Count == 0 ? "No prefabs were recovered in this import. See recovery-report.json for scene and asset diagnostics.\n" :
                messages.Count == 0 ? "Every recovered prefab loaded in Unity with no missing-script components. Runtime behavior still requires testing.\n" : string.Join("\n", messages));
            var sceneMessages = new List<string>();
            foreach (var path in Directory.GetFiles(Path.Combine(ProjectRoot, report.outputFolder), "*.unity", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                var assetPath = UnityBindings.Relative(ProjectRoot, path);
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(assetPath);
                bool opened = !scene.IsValid() || !scene.isLoaded;
                try
                {
                    if (opened) scene = EditorSceneManager.OpenScene(assetPath, OpenSceneMode.Additive);
                    int missing = scene.GetRootGameObjects().Sum(root => root.GetComponentsInChildren<Transform>(true)
                        .Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)));
                    if (missing > 0) sceneMessages.Add(assetPath + ": " + missing + " missing script components.");
                }
                catch (Exception ex) { sceneMessages.Add(assetPath + ": " + ex.GetBaseException().Message); }
                finally { if (opened && scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true); }
                await Task.Yield();
            }
            File.WriteAllText(Path.Combine(ProjectRoot, report.outputFolder, "unity-scene-check.txt"),
                report.scenes.Count == 0 ? "No scenes were recovered in this import.\n" :
                sceneMessages.Count == 0 ? "Every recovered scene opened in Unity with no missing-script components. Runtime behavior still requires testing.\n" : string.Join("\n", sceneMessages));
            AssetDatabase.Refresh();
        }

        private void ClearPending() { exportedAssets = ""; pendingDestination = ""; exportedPrefabs = null; pendingAdditionalRoots.Clear(); pendingWarnings.Clear(); pendingShaderInputCache = ""; pendingIsMap = false; pendingIsAvatar = false; pendingAvatarName = ""; }
        private void RefreshPrefabChoices()
        { exportedPrefabs = Directory.GetFiles(exportedAssets, pendingIsMap ? "*.unity" : "*.prefab", SearchOption.AllDirectories).Select(p => UnityBindings.Relative(exportedAssets, p)).OrderBy(p => p).ToArray(); selectedPrefab = 0; }
        private void DrawPending()
        {
            if (string.IsNullOrEmpty(exportedAssets)) return;
            EditorGUILayout.HelpBox("Choose the crate's root scene/prefab from the export. Referenced assets and explicitly packed level chunks will be included.", MessageType.Warning);
            if (exportedPrefabs == null) RefreshPrefabChoices();
            if (exportedPrefabs.Length == 0) { EditorGUILayout.HelpBox("No matching root assets were recovered. Verify that the source contains every bundle for this crate.", MessageType.Error); return; }
            selectedPrefab = EditorGUILayout.Popup(pendingIsMap ? "Root scene" : "Root prefab", Mathf.Clamp(selectedPrefab, 0, exportedPrefabs.Length - 1), exportedPrefabs);
            if (GUILayout.Button("Import chosen root and dependencies"))
            {
                var assets = exportedAssets; var target = pendingDestination; var root = exportedPrefabs[selectedPrefab];
                var extra = pendingAdditionalRoots.ToList(); var warnings = pendingWarnings.ToList();
                var shaderInputCache = pendingShaderInputCache;
                var avatarSources = pendingIsAvatar ? new List<AvatarFbxSource> {
                    new AvatarFbxSource { Name = pendingAvatarName, RelativePrefab = root }
                } : new List<AvatarFbxSource>();
                Run(token => Import(assets, target, root, pendingWholeMod, token, extra, warnings, avatarSources, shaderInputCache));
            }
        }
    }
}
