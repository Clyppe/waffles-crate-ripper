# Waffles Crate Ripper

A Unity Editor tool for recovering BONELAB maps, avatars, spawnable crates and complete mod ZIPs into editable project folders.

## Install

Unity **2021.3 or newer**, Windows x64. The Marrow SDK is recommended for reconnecting BONELAB components.

1. Open **Window â†’ Package Manager**.
2. Choose **+ â†’ Add package from git URL**.
3. Paste:

   ```text
   https://github.com/Clyppe/waffles-crate-ripper.git#v1.3.2
   ```

4. Open **Tools â†’ Waffles â†’ Crate Ripper**.
5. For packed mods, click **Download official AssetRipper 2.0.0** once. The release is verified against its SHA-256 checksum and stored under your project's `Library/CrateRipper/Backend` folder. You can also select an existing compatible AssetRipper executable.

The tool contains Editor code only. It adds no runtime components to your mod. Unity installs the Newtonsoft JSON, Addressables and official FBX Exporter package dependencies automatically.

## Rip one crate

- The picker automatically lists crates from **Marrow's Asset Warehouse**, including built-in game crates, loaded mod pallets and project crates. Use **Find crate** to search the list, or **All available crates** to refresh it manually. The list also refreshes as the warehouse finishes loading pallets.
- For a packed mod, choose **Load mod ZIP** or **Load mod folder**, then pick a crate from the searchable list. Loading your BONELAB `Mods` folder indexes its pallets too.
- Click **Rip selected crate**.

The output is `Assets/Ripped Crates/<crate name>`. Existing output folders get a numbered suffix. The import includes the selected scene or prefab's referenced meshes, textures, materials, animation, audio and other recoverable assets. Streaming files are included only when owned or referenced by a selected asset.

For packed crates, the tool starts at the selected crate's main asset GUID in its Addressables catalog and follows that asset's bundle dependencies. Only those bundle files are staged for AssetRipper, including required files from other pallets. Missing catalogs or dependency bundles stop extraction with an error; selected-crate extraction never falls back to processing the whole game or pallet folder. Warehouse crates use their registered catalogs and pallet locations automatically. ZIP/folder sources use their packaged catalogs, while project crates use their authored scene or prefab directly.

Use **Crate type** to choose **All**, **Spawnables**, **Maps** or **Avatars**. Maps recover their scene together with explicitly packed persistent/chunk scenes; avatars recover their prefab, skeleton, skin meshes, Animator/Avatar assets and other referenced dependencies. Built-in BONELAB crates work through their registered warehouse catalog, or by loading the game's `StreamingAssets/aa/StandaloneWindows64` folder. The game is never used as a whole-folder fallback for a selected crate.

If the exported root cannot be matched uniquely, choose its scene or prefab from the recovered root list before importing. Explicitly packed supporting assets, including policy assets, are included without importing unrelated crates.

## Rip a whole ZIP or mod

Load the ZIP/folder and click **Rip entire mod / ZIP**. All recoverable assets are imported into a folder named after the pallet, or the ZIP/folder when it contains multiple pallets. Platform-specific duplicate pallets remain separate in the picker; choose a Windows mod build when editing a PC project.

Large file work runs in the background. **Cancel operation** stops extraction. Job files and backend logs stay under `Library/CrateRipper/Jobs` for diagnosis; they are not included in your packed mod.

## Avatar rigs as FBX

**Export avatar rig as FBX** is enabled by default. Ripping an AvatarCrate also creates a binary FBX in `Assets/Ripped Crates/<avatar name>/FBX/<avatar name>.fbx`. Whole-mod extraction exports the identified AvatarCrate roots without treating dependency props or NPC prefabs as avatars.

The file contains an editable generic skeleton, skinned meshes, bone weights, UVs and supported blendshapes. Export uses a separate script-free copy restored to a shared joint frame while retaining every mesh's own bind poses. Compiled meshes with Read/Write disabled are made readable only on owned export copies. All LOD/inactive mesh parts are included. The recovered Unity prefab is retained; animation clips, SDK behaviors and Unity shader implementations remain in the normal recovered assets rather than being converted into FBX features. Textures stay in their recovered folders.

For earlier imports, set **Output folder** and click **Export FBX rigs from recovered avatars**. This uses saved crate identities or installed SDK Avatar components. If the SDK is unavailable, select the exact recovered avatar prefab in the Project window and use **Assets → Waffles → Export selected prefab rig to FBX**.

Existing FBX files are preserved; another export receives a numbered filename. `avatar-fbx-report.json` lists completed files and per-avatar failures. Mixed eye/accessory bind frames are preserved in the individual FBX skin clusters and reported. Missing bones, invalid bind arrays and non-representable rig transforms are rejected instead of being silently exported as an unrigged model. Reflected joint transforms are also refused because the official exporter loses their negative scale and distorts the skin. Unity's exporter can merge exactly coincident vertices: differing weights or blendshape position deltas at those positions are reported as fidelity warnings.

The package pins Unity's FBX Exporter **5.1.6**, which supports Unity 2020.3 and newer. See its [exported attributes and limitations](https://docs.unity3d.com/Packages/com.unity.formats.fbx@5.1/manual/features-behaviors-exported-attributes.html) for format constraints.

## Editable map meshes

Imported static batches are converted into individual mesh assets in `_EditableMeshes`. Each renderer receives only its own submeshes, transformed back to the object's local coordinates. UVs, normals, tangents, vertex colors and material assignments are retained. Moving, rotating or turning the object into a prefab then moves its visible geometry along with its colliders. Skinned avatar meshes are left intact.

Map recovery also checks actual vertex/index data, missing mesh references and unresolved static batches. Finite non-skinned meshes with undersized bounds receive a scoped copy with corrected bounds; positions, triangles, UVs, transforms and deliberately expanded bounds are preserved. The results identify the scene/prefab and object hierarchy in `map-geometry-repair-report.json`. Invalid source geometry is reported rather than reshaped or deleted.

**Recover material shaders** is enabled by default. Authored ShaderLab/HLSL source and its relative includes take precedence over installed replacements. Original compiled shaders may export as placeholders that ignore textures. A placeholder can reconnect to a working installed shader with the same name only when its declared properties and types are compatible, including texture dimensions. Reconnection preserves the complete serialized material inputs, texture transforms, orphan properties, keywords, custom render queue and disabled passes. For conventional surface materials, a reported LitMAS/URP visual approximation can map supported PBR inputs. Original material/shader files are retained as inert text in `_ShaderRecoveryOriginals` before a replacement.

These are visual approximations for missing shader source. Animated rain, custom vertex deformation, refraction, specialized sky/grass/particle effects and the original custom baked lighting are not recreated. Unresolved shaders stay in `shader-repair-report.txt` rather than receiving an arbitrary surface shader.

DynamicLiquidBottle liquid/glass has an automatic, verified recovery recipe for its complete original 33-property liquid and 13-property glass contracts. It creates editable URP liquid/glass effects in `_RecoveredShaders`, preserving native fill, motion, absorption, foam, bubbles and glass inputs. This is a compatible **reconstruction**, not the author's recovered source or pixel-identical original compiled shader. Authored originals take precedence. The recipe requires an active Universal Render Pipeline; unsupported schemas/pipelines remain explicitly unresolved.

For the supported `dynamicliquidbottle.bundle` input, the importer captures original signed fill-table texture values directly before export and writes new linear RFloat assets in `_RecoveredShaderInputs`. It reads asset-prefab shared material references without instantiating gameplay objects or cloning native Shader assets. Valid signed lookups already in a project are retained. An unsigned/clamped exported image is rejected; when original data is unavailable, the reconstructed shader uses a disclosed analytic bottle-volume approximation. An authored original shader keeps its existing inputs if verified replacement lookup data is unavailable. `reconstructedMaterials` and detailed reports distinguish reconstructed effects and analytic estimates from original source/data recovery.

Missing TMP `SDFFunctions.hlsl` paths are reconnected only when one compatible canonical or installed TMP include exists. The original shader source is backed up before a path edit. If that file is absent, the report identifies the dependency; unrelated TMP `.cginc` files are not substituted.

For an existing import, choose its recovered folder as **Output folder**, then click **Repair map meshes and materials in output folder**. New imports run the same checks automatically. `map-repair-summary.json` lists completed repairs; the detailed geometry and shader reports list remaining issues.

Save edits to open scenes before repairing an existing import. Completed static-batch repairs are recorded in `static-mesh-repair-report.json` and saved to the recovered scenes/prefabs. Moving a lightmapped object still requires rebaking lighting for its new position.

## Prefab and script repair

To fix a prefab already in your project, drag its saved `.prefab` asset into **Fix an existing prefab**, then click **Fix prefab and gather assets**. You can also right-click the prefab in the Project window and choose **Waffles → Fix Prefab and Gather Assets**. This needs no AssetRipper download.

If only the prefab was copied into your project and its meshes, materials or textures are missing, set **Missing assets source** to the complete exported **Assets** folder it came from. The repair follows the prefab's exact asset GUIDs through that folder and gathers only its referenced dependencies. It does not copy the whole game or substitute similarly named assets. The selected folder is also used for the Project context-menu action and project-crate imports. Large dependency indexing/copying runs in the background; complete staged dependencies skip the external index.

The repaired copy is created in **`Assets/FIXED PREFABS/<prefab name>`**, together with its referenced meshes, materials, textures, nested prefabs, animation, audio and other available dependencies. Existing output receives a numbered folder; original assets are unchanged. Project-owned shader source and includes remain with the copied materials. Binary Unity assets are converted to text using private copies so their references can be remapped safely. `prefab-fix-report.json` identifies the repaired root and any unresolved dependencies.

Installed scripts and SDKs remain project dependencies; recovered code is retained as inert text. Missing components are reconnected only when their type can be identified and a matching script is installed. Missing code or asset files cannot be invented. A result with unresolved entries needs review before packing.

Every recovered prefab and scene is scanned. Identifiable MonoScript references are matched by **full type name** to components already installed in Unity, including Marrow and extended SDK components. Both the script GUID and local file ID are restored, preserving the component's serialized settings. Matching uses actual Unity MonoScript assets, including scripts imported from DLLs.

When a prefab uses several MonoScripts from one DLL and has blank class identifiers, the importer reads the original DLL's type metadata and resolves each exact **GUID and local file ID** separately. Matching installed types are reconnected without executing the recovered assembly or compiling a second copy of the SDK. Keep that original DLL in the complete exported source folder so its component identities can be recovered.

When the original MonoSH or Bakery MonoSH MAS shader is unavailable, the importer can reconnect its shared material properties to the installed **SLZ/LitMAS/LitMAS Standard** shader. Textures, UV transforms, colors and scalar values are retained. This is a compatible replacement; the original baked MonoSH/Bakery lighting is not reconstructed, and the report identifies the substitution. Functional exact-name shader matches take precedence.

For shader-only repair, use **Tools → Waffles → Repair Recovered Shaders** on the default `Assets/Ripped Crates` folder. Material edits support Unity Undo and write `shader-repair-report.txt`.

Spawn policy ScriptableObjects are recovered with their original pooling settings and references. When the original script identity is missing, only the complete known SDK policy field schema is eligible for reconnection. Missing policy dependencies are listed in `missingSpawnPolicies`; the tool does not invent default policies.

The importer gives copied assets fresh GUIDs and updates their references together. Native SDK script references continue pointing at the installed SDK. Shaders with an exact installed shader name can also be reconnected; their exported source is retained for inspection.

Generated script files, assemblies and compilation configuration are preserved as text in `_RecoveredSource`, so importing a mod does not compile duplicate game assemblies. Unsupported binary serialized Unity assets are preserved in `_QuarantinedAssets` and described in the report.

Each output includes:

- `recovery-report.json`: repaired references, imported scenes/prefabs, spawn policies, unresolved scripts and asset warnings.
- `unity-prefab-check.txt`: the result of loading every imported prefab and counting missing-script components in Unity.
- `unity-scene-check.txt`: scene loading and missing-component diagnostics.
- `static-mesh-repair-report.json`: converted renderer count and repair warnings.
- `RECOVERY-README.txt`: import notes and recovery limits.

## Recovery limits

Asset bundles usually contain script type identifiers and serialized fields, **not executable script implementations**. The importer can reconnect matching installed code; it cannot reconstruct absent arbitrary gameplay code. Install the original SDK/package for types listed as missing, then rerun the import. It preserves missing components for diagnosis rather than deleting them.

Compiled shaders also lack the original authoring source. AssetRipper's free shader export often produces placeholders. Reconnecting an installed shader with the same name can restore its implementation, but custom shaders may need their original source or manual work. The report calls this out. No extractor can promise that every compiled script or shader becomes the original editable source.

Missing bundles or assets excluded when the mod was built cannot be recovered. Geometry, references and prefab loading are checked; gameplay, shader appearance and multiplayer behavior require testing in BONELAB.

Use the tool with assets you own or are allowed to recover. Extracted assets stay on your computer; this repository contains only the importer and synthetic tests.

## Implementation and validation

- Official [AssetRipper](https://github.com/AssetRipper/AssetRipper) 2.0.0 is launched as an owned, temporary loopback server. Imports and exports use its local backend routes.
- Selected-crate operations stage only the root asset's recursive bundle dependency set; whole-mod operations require the separate **Rip entire mod / ZIP** action.
- Bundle files sharing a basename are placed in separate staging subfolders with their own streaming companions, preserving their serialized identities and cross-bundle references.
- AssetRipper exports into a fresh empty staging folder, and never receives the project's `Assets` folder as an export target.
- ZIP extraction rejects traversal, duplicate paths, links, oversized archives and file/folder aliases.
- Cancellation closes the backend process started by this operation.
- Exported code is quarantined; project assets are written only after dependency and reference processing completes.
- The synthetic core suite can be run using `dotnet run --project "Tests~/CrateRipper.Tests.csproj"`. Local validation also compiles the package with Unity 2021.3 and exercises real bundle export.

Unity's [Git package documentation](https://docs.unity3d.com/2021.3/Documentation/Manual/upm-ui-giturl.html), AssetRipper's [script recovery notes](https://assetripper.github.io/AssetRipper/articles/CommonIssues.html) and [shader recovery notes](https://assetripper.github.io/AssetRipper/articles/PremiumFeatures.html) explain the underlying constraints.

## License

This Editor package is MIT licensed. AssetRipper is a separate dependency with [its own license](https://github.com/AssetRipper/AssetRipper/blob/master/LICENSE.md). It is downloaded from its official release and is not bundled in this repository. Recovered assets retain their original owners and licenses.
