using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Waffles.CrateRipper
{
    // Shared by file import and editor repair. A successful Unity compilation
    // does not make AssetRipper's white placeholder an implementation.
    internal static class ShaderSourceRecovery
    {
        internal static bool IsPlaceholder(string source) => !string.IsNullOrEmpty(source) &&
            source.IndexOf("DummyShaderTextExporter", StringComparison.OrdinalIgnoreCase) >= 0;

        internal static bool IsCompiledDump(string source) => !string.IsNullOrEmpty(source) &&
            Regex.IsMatch(WithoutComments(source), @"\b(?:Program|SubProgram)\s+""", RegexOptions.CultureInvariant);

        internal static bool HasAuthoringSource(string source) => !string.IsNullOrWhiteSpace(source) &&
            !IsPlaceholder(source) && !IsCompiledDump(source);

        internal static Dictionary<string, string> Properties(string source)
        {
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in Regex.Matches(WithoutComments(source ?? ""),
                @"(?<!\w)(?:\[[^\]\r\n]+\]\s*)*([A-Za-z_]\w*)\s*\(\s*""(?:\\.|[^""\\])*""\s*,\s*(Range\s*\([^)]*\)|[A-Za-z0-9]+)\s*\)"))
                properties[match.Groups[1].Value] = PropertyType(match.Groups[2].Value);
            return properties;
        }

        internal static string PropertyType(string type)
        {
            if (string.IsNullOrEmpty(type)) return "";
            if (type.StartsWith("Range", StringComparison.Ordinal) || type == "Float" || type == "Int" || type == "Integer") return "Float";
            if (type == "2D" || type == "Tex2D") return "Texture2D";
            if (type == "3D" || type == "Tex3D") return "Texture3D";
            if (type == "Cube") return "TextureCube";
            if (type == "2DArray" || type == "Tex2DArray") return "Texture2DArray";
            if (type == "CubeArray") return "TextureCubeArray";
            return type;
        }

        internal static string[] IncompatibleProperties(string shaderName, IDictionary<string, string> expected,
            IDictionary<string, string> installed)
        {
            var required = KnownProperties(shaderName);
            if (expected != null) foreach (var pair in expected) required[pair.Key] = pair.Value;
            return required.Where(pair => installed == null || !installed.TryGetValue(pair.Key, out var type) ||
                !CompatibleType(type, pair.Value)).Select(pair => pair.Key).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        internal static Dictionary<string, string> KnownProperties(string name)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            string numbers = "";
            if (name == "DynamicLiquidBottle/Amber Liquid")
            {
                numbers = "_Density _Scattering _FillLevel _WaveIntensity _RippleIntensity _WaveFrequency _WaveSpeed _WavePhase _Roughness _IOR _SurfaceReflection _MotionGain _FlowGain _SloshDecay _ContactPinning _MeniscusHeight _MeniscusWidth _RefractionStrength _FoamDensity _FoamOpacity _Foam _Bubbles _BubbleDensity _BubbleSize _BubbleOpacity _BubbleRiseSpeed _BubblePhase _BubbleThreshold _LowQuality";
                result["_LiquidColor"] = "Color"; result["_Absorption"] = "Vector"; result["_MotionOrigin"] = "Vector"; result["_FillLUT"] = "Texture2D";
            }
            else if (name == "DynamicLiquidBottle/Glass")
            {
                numbers = "_WallThickness _IOR _Roughness _NormalStrength _ScuffStrength _Haze _InnerSurface _FillLevel";
                result["_Absorption"] = "Vector"; result["_LiquidTint"] = "Vector";
                result["_FillLUT"] = "Texture2D"; result["_Imperfections"] = "Texture2D"; result["_WearMask"] = "Texture2D";
            }
            foreach (var property in numbers.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) result[property] = "Float";
            return result;
        }

        internal static bool CompatibleType(string left, string right)
        {
            left = PropertyType(left); right = PropertyType(right);
            // AssetRipper labels native Color uniforms as Vector in some
            // exported ShaderLab wrappers. Both occupy the original serialized
            // four-component value; reconnection never converts those values.
            return left == right || ((left == "Color" || left == "Vector") && (right == "Color" || right == "Vector"));
        }

        internal static string[] FourComponentDifferences(IDictionary<string, string> expected, IDictionary<string, string> installed)
        {
            if (expected == null || installed == null) return new string[0];
            return expected.Where(pair => installed.TryGetValue(pair.Key, out var type) &&
                PropertyType(type) != PropertyType(pair.Value) && CompatibleType(type, pair.Value)).Select(pair => pair.Key).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        internal static string RepairTmpIncludes(string source, IEnumerable<string> installed, Func<string, bool> exists, IList<string> notes, string origin)
        {
            var candidates = installed.Distinct(StringComparer.Ordinal).ToArray();
            return Regex.Replace(source, @"(?m)^[ \t]*#\s*include(?:_with_pragmas)?\s*""(Assets/TextMesh(?: Pro|Pro)/Shaders/SDFFunctions\.hlsl)""", match =>
            {
                string original = match.Groups[1].Value;
                if (exists(original)) return match.Value;
                if (candidates.Length != 1)
                {
                    notes.Add("UNRESOLVED INCLUDE " + original + " in " + origin + ": " +
                        (candidates.Length == 0 ? "the compatible TMP SDFFunctions.hlsl is not installed; other TMP .cginc files were not substituted." : "multiple installed TMP include candidates exist; no source was guessed."));
                    return match.Value;
                }
                notes.Add("RECONNECTED INCLUDE " + original + " -> " + candidates[0] + " in " + origin + ".");
                return match.Value.Substring(0, match.Groups[1].Index - match.Index) + candidates[0] + "\"";
            });
        }

        internal static string Limitation(string shaderName, IEnumerable<string> propertyNames)
        {
            var names = new HashSet<string>(propertyNames ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            if ((shaderName ?? "").StartsWith("DynamicLiquidBottle/", StringComparison.Ordinal) ||
                (names.Contains("_FillLUT") && names.Contains("_FillLevel")))
                return "Liquid/glass fill lookup, slosh, absorption and refraction require the original shader implementation. The fill LUT and all saved material inputs were retained; a surface shader cannot reproduce this effect.";
            return "Compiled GPU programs and exported property declarations do not contain the original editable shader source. Supply the author's shader/source includes or a verified same-name implementation; specialized effects were not guessed.";
        }

        private static string WithoutComments(string source)
        {
            var result = new StringBuilder(source.Length);
            bool quoted = false;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (quoted)
                {
                    result.Append(c);
                    if (c == '\\' && i + 1 < source.Length) result.Append(source[++i]);
                    else if (c == '"') quoted = false;
                }
                else if (c == '"') { quoted = true; result.Append(c); }
                else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
                {
                    result.Append(' ');
                    while (i + 1 < source.Length && source[i + 1] != '\n' && source[i + 1] != '\r') i++;
                }
                else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
                {
                    result.Append(' '); i++;
                    while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                    { if (source[i] == '\n' || source[i] == '\r') result.Append(source[i]); i++; }
                    if (i + 1 < source.Length) i++;
                }
                else result.Append(c);
            }
            return result.ToString();
        }
    }
}
