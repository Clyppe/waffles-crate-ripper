# Changelog

## 1.3.2 — 2026-11-28

- Prefer recoverable authored custom shader source and includes over installed replacements; verify property types and texture dimensions before reconnecting same-name placeholder shaders.
- Preserve complete serialized material inputs, orphan properties, keywords, render queue and disabled shader passes during shader reconnection.
- Protect DynamicLiquidBottle liquid/glass, fill lookup and optical absorption effects from generic PBR fallbacks, with explicit diagnostics when their original implementation is unavailable.
- Automatically reconstruct the verified 33-property liquid and 13-property glass shader families with compatible editable URP effects, explicitly labeled as reconstructions rather than recovered original source.
- Preserve original signed bottle lookup data directly from supported input bundles as RFloat assets. Reject clamped/unsigned lookups and disclose the analytic volume approximation when native data is unavailable.
- Reconnect missing TMP SDFFunctions.hlsl include paths only when one compatible canonical/installed TMP dependency exists; retain source backups and report missing dependencies.

## 1.3.1 — 2026-11-27

- Recover missing prefab dependencies from a selected complete export using exact GUIDs, including recursive meshes, materials, textures, audio and shader includes, without whole-export copying.
- Reconnect multiple MonoScript types from a shared exported DLL by their individual local IDs and original metadata, including Core Key's Marrow components with blank class identifiers.
- Index and copy external dependencies in the background, preserve original assets, and retain diagnostics for unavailable dependencies.

## 1.3.0 — 2026-11-27

- Add a prefab repair action in the main window and Project context menu, gathering the prefab's recursive asset dependencies into a new `Assets/FIXED PREFABS/<name>` folder.
- Reconnect identifiable installed scripts, preserve settings and nested prefab links, remap copied assets to fresh GUIDs, and retain source code as text without changing the original assets.
- Convert binary Unity assets on private copies, keep custom shader source/includes and Shader Graph references together, and report missing scripts or assets that cannot be recovered.

## 1.2.1 — 2026-11-26

- Fix Jay and other compiled avatars failing FBX export because their meshes have Read/Write disabled. Enable access on owned export copies without changing the recovered assets.
- Preserve per-mesh bind poses when eye and accessory meshes have different bindings. Choose common joint frames from weighted bones, ignore unused binding disagreements and report supported mixed bindings instead of rejecting valid rigs.
- Prevent repeated folder exports from accumulating duplicate avatar identities or replacing a crate title with an internal prefab filename.

## 1.2.0 — 2026-11-26

- Export identified avatar crates as binary FBX models alongside the recovered Unity assets, with a generic skeleton, skin weights and supported blendshapes.
- Export a separate script-free bind-pose copy; retain the recovered prefab and report missing/invalid rigs and coincident-vertex export limitations.
- Add folder and selected-prefab actions for existing avatar imports, safe numbered filenames and per-avatar FBX reports.
- Pin the official Unity FBX Exporter 5.1.6 dependency and use explicit model-only settings independent of the user's exporter preferences.

## 1.1.1 — 2026-11-26

- Recover supported placeholder map materials with compatible textured shaders, retaining material backups and reporting specialized shaders that still need manual work.
- Check recovered scenes and prefabs for missing meshes, invalid geometry, unresolved static batches and incorrect mesh bounds. Restore undersized bounds on scoped non-skinned meshes without reshaping their geometry.
- Run mesh and material recovery automatically after import, with one repair action for existing recovered folders and separate diagnostic reports.

## 1.1.0 — 2026-10-30

- Recover individual BONELAB and modded map scenes and avatars, with explicit crate type filtering.
- Resolve explicitly packed support assets, persistent scenes and level chunks alongside the selected root, without whole-game extraction.
- Restore static-batched map geometry as compact local-space mesh assets so objects and saved prefabs move correctly. Add repair for existing imports.
- Recover source-free SDK spawn policy identities conservatively, preserve pooling settings and report missing policies.
- Validate recovered scenes as well as prefabs.
- Preserve the locally installed 1.0.4 Windows long-path fixes for deeply nested exports.

## 1.0.3 — 2026-10-03

- Fix selected-crate extraction failing when required bundles share a filename, including Backlot's two `polymer.bundle` files. Preserve both bundles and their own sidecars in separate staging folders.
- Add compatible installed LitMAS Standard replacements for missing MonoSH and Bakery MonoSH MAS shaders, preserving shared material properties and reporting the lighting limitation.
- Add an Undo-enabled shader repair action for existing imports.
- Record crate requests in each job folder to make extraction errors diagnosable.
- Validate duplicate-bundle extraction and material repairs in a real Unity SDK project.

## 1.0.2 — 2026-10-03

- Resolve and stage only the selected crate's recursive bundle dependencies before running AssetRipper, instead of loading the entire BONELAB or pallet folder.
- Resolve each dependency through its own pallet location, including unregistered pallets supplied in ZIPs.
- Stop selected-crate extraction when catalogs or dependency bundles are missing, without a whole-folder fallback.
- Import only streaming resources owned or referenced by selected assets; exclude unrelated sidecars.
- Install Addressables automatically for catalog decoding and add crate-isolation regression checks.

## 1.0.1 — 2026-10-03

- Replaced the generic object field with a searchable picker populated from Marrow's Asset Warehouse and project crate assets.
- Included registered built-in game and loaded mod crates, with their pallet source folders and catalog paths.
- Refresh the list automatically as pallets load and deduplicate crates by barcode.
- Restrict picker entries to actual SDK crate types.

## 1.0.0 — 2026-10-03

- Unity Package Manager installation from a GitHub URL.
- Project spawnable crate picker and packed-mod pallet search.
- ZIP/folder loading and whole-mod extraction.
- Native asset dependency collection and fresh GUID remapping.
- Installed SDK MonoScript and shader reconnection.
- Missing-script, shader and prefab import reports.
- Verified official AssetRipper download, background jobs and cancellation.
