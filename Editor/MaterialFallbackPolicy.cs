using System;
using System.Collections.Generic;

namespace Waffles.CrateRipper
{
    internal enum MaterialFallbackKind { None, LitMas, Pbr, FoliageCutout, Glass }

    // Property semantics are considered only after the Unity adapter proves that
    // the source shader is a dummy, missing or broken. Names alone never
    // replace an author's working shader.
    internal static class MaterialFallbackPolicy
    {
        internal static MaterialFallbackKind Choose(string shaderName, bool unusable,
            IEnumerable<string> propertyNames, bool explicitlyTransparent)
        {
            if (!unusable) return MaterialFallbackKind.None;
            var properties = new HashSet<string>(propertyNames ?? new string[0], StringComparer.Ordinal);
            var name = (shaderName ?? "").ToLowerInvariant();
            // Unity resolves a lost shader reference to this built-in error
            // shader. Saved conventional material inputs still remain usable.
            if (name == "hidden/internalerrorshader") name = "";
            // Saved orphan PBR fields do not make liquid volume / optical glass
            // effects into ordinary surface materials, even after their name is
            // lost. Their lookup data and optical properties must stay intact.
            if ((properties.Contains("_FillLUT") && properties.Contains("_FillLevel")) ||
                (properties.Contains("_Absorption") && properties.Contains("_IOR"))) return MaterialFallbackKind.None;
            foreach (var specialized in new[] { "sky", "water", "liquid", "slosh", "particle", "terrain", "grass", "decal", "tvcam", "video", "screen", "hidden/", "ui/", "dissolve", "hologram", "portal", "distort", "refract", "hair", "skin", "fur", "trail", "cloud", "volumetric", "outline" })
                if (name.Contains(specialized)) return MaterialFallbackKind.None;
            bool baseMap = properties.Contains("_BaseMap") || properties.Contains("_MainTex");
            bool foliage = name.Contains("leaves") || name.Contains("leaf") || name.Contains("foliage") || name.Contains("ivy");
            if (foliage)
                return baseMap && (properties.Contains("_Cutoff") || properties.Contains("_AlphaCutoff"))
                    ? MaterialFallbackKind.FoliageCutout : MaterialFallbackKind.None;
            if (name.Contains("glass"))
                return explicitlyTransparent && (properties.Contains("_BaseColor") || properties.Contains("_Color"))
                    ? MaterialFallbackKind.Glass : MaterialFallbackKind.None;
            if (explicitlyTransparent) return MaterialFallbackKind.None;
            if (properties.Contains("_BaseMap") && properties.Contains("_MAS") &&
                (properties.Contains("_NormalMap") || properties.Contains("_BumpMap")))
                return MaterialFallbackKind.LitMas;
            if (baseMap && (properties.Contains("_MetallicGlossMap") || properties.Contains("_BumpMap") || properties.Contains("_OcclusionMap")))
                return MaterialFallbackKind.Pbr;
            return MaterialFallbackKind.None;
        }
    }
}
