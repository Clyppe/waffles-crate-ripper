using Waffles.CrateRipper;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}
var mas = new[] { "_BaseMap", "_NormalMap", "_MAS", "_Color" };
var pbr = new[] { "_MainTex", "_BumpMap", "_MetallicGlossMap", "_OcclusionMap", "_Color" };
MaterialFallbackKind Choose(string name, string[] properties, bool unusable = true, bool transparent = false)
    => MaterialFallbackPolicy.Choose(name, unusable, properties, transparent);
Check(Choose("BaBaCorp/Litmas Rain Surface", mas) == MaterialFallbackKind.LitMas, "Actual Stormbound rain shader's packed MAS inputs select compatible LitMAS");
Check(Choose("BaBaCorp/Litmas Rain Surface", mas, unusable: false) == MaterialFallbackKind.None, "Working authored rain implementation is never replaced by an approximation");
Check(Choose("BaBaCorp/LitmasMetallicSmoothness", pbr) == MaterialFallbackKind.Pbr, "Actual Stormbound standard metallic/smoothness inputs select PBR fallback");
Check(Choose("My Fully Working Shader", pbr, unusable: false) == MaterialFallbackKind.None, "A working shader with generic PBR properties remains untouched");
Check(Choose("BaBaLeaves", new[] { "_MainTex", "_Cutoff" }) == MaterialFallbackKind.FoliageCutout, "Explicit leaf shader with cutoff preserves cutout semantics");
Check(Choose("Custom/Lordenfel/URP/Ivy", new[] { "_BaseMap", "_AlphaCutoff" }) == MaterialFallbackKind.FoliageCutout, "Explicit ivy and alpha cutoff select foliage fallback");
Check(Choose("BaBaLeaves", new[] { "_MainTex" }) == MaterialFallbackKind.None, "Leaf name alone cannot invent an alpha cutoff");
Check(Choose("BaBaLeaves", new[] { "_Cutoff" }) == MaterialFallbackKind.None, "Missing foliage base texture inputs are not guessed");
Check(Choose("BaBaCorp/SimpleGlass", new[] { "_Color", "_MAS" }, transparent: true) == MaterialFallbackKind.Glass, "Explicit glass plus serialized transparency selects transparent fallback");
Check(Choose("BaBaCorp/SimpleGlass", new[] { "_Color", "_MAS" }) == MaterialFallbackKind.None, "Glass name without transparent semantics is not converted");
Check(Choose("BaBaCorp/SimpleGlass", new[] { "_MAS" }, transparent: true) == MaterialFallbackKind.None, "Glass without a color input is not guessed");
Check(Choose("Unknown Transparent Shader", pbr, transparent: true) == MaterialFallbackKind.None, "Unknown transparent specialized materials are left for manual repair");
foreach (string specialized in new[] { "Sky/Starry", "SLZ/Grass Blades (Baked Mesh)", "Water/River", "Particles/Lit", "Terrain/Lit", "Decal/Rain", "BaBaCorp/TVCam", "Video/Screen", "UI/World", "Hidden/Composite" })
    Check(Choose(specialized, mas.Concat(pbr).ToArray()) == MaterialFallbackKind.None, "Specialized shader is excluded even when it has PBR-looking orphan fields: " + specialized);
Check(Choose("Unlit Custom", new[] { "_Color" }) == MaterialFallbackKind.None, "Unknown color-only shader is not flattened into an opaque material");
Check(Choose("Unknown Custom", new[] { "_MainTex" }) == MaterialFallbackKind.None, "Unknown texture-only shader does not acquire invented lighting semantics");
Check(Choose("OpaquePbr", new[] { "_BaseMap", "_BumpMap" }) == MaterialFallbackKind.Pbr, "Conventional base and normal properties support a PBR approximation");
Check(Choose("PackedMAS", new[] { "_BaseMap", "_MAS" }) == MaterialFallbackKind.None, "Ambiguous packed map is not treated as metallic/smoothness");
Check(Choose("PackedMAS", new[] { "_BaseMap", "_MAS", "_BumpMap" }) == MaterialFallbackKind.LitMas, "Packed MAS is kept with its actual channel layout");
Check(Choose(null, pbr) == MaterialFallbackKind.Pbr, "A missing shader can be approximated from conventional saved material inputs");
Check(Choose("Hidden/InternalErrorShader", pbr) == MaterialFallbackKind.Pbr, "Unity's built-in error shader still allows recovery from conventional saved inputs");
Check(Choose("Hidden/InternalErrorShader", pbr, unusable: false) == MaterialFallbackKind.None, "The explicit unusable gate still applies to internal error shader classification");
foreach (string specialized in new[] { "Custom/Dissolve", "Custom/Hologram", "Custom/Portal", "Custom/Distort", "Custom/Refract", "Custom/Hair", "Custom/Skin", "Custom/Fur", "Custom/Trail", "Custom/Cloud", "Custom/Volumetric", "Custom/Outline" })
    Check(Choose(specialized, pbr) == MaterialFallbackKind.None, "Unknown specialized implementation is not replaced with opaque PBR: " + specialized);
Check(Choose("OpaquePbr", new[] { "_basemap", "_bumpmap" }) == MaterialFallbackKind.None, "Property names are matched exactly without silently binding unrelated fields");
Check(Choose("DynamicLiquidBottle/Amber Liquid", pbr) == MaterialFallbackKind.None, "Dynamic liquid is never flattened into PBR because of orphan surface fields");
Check(Choose("DynamicLiquidBottle/Glass", mas.Concat(new[] { "_Color", "_FillLUT", "_FillLevel" }).ToArray(), transparent: true) == MaterialFallbackKind.None, "Bottle glass fill lookup is never replaced with ordinary transparent glass");
Check(Choose("Hidden/InternalErrorShader", pbr.Concat(new[] { "_FillLUT", "_FillLevel" }).ToArray()) == MaterialFallbackKind.None, "Lost liquid shader identity is still protected by its saved fill schema");
Check(Choose("Unknown Optical Surface", pbr.Concat(new[] { "_Absorption", "_IOR" }).ToArray()) == MaterialFallbackKind.None, "Optical absorption/refraction cannot be reconstructed with PBR");
Check(MaterialFallbackPolicy.Choose("Unknown", true, null, false) == MaterialFallbackKind.None, "Missing property enumeration remains unresolved without throwing");
Console.WriteLine("PASS " + checks + " source-linked fallback policy checks");
