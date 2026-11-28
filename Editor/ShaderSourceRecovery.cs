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
            var required = new Dictionary<string, string>(StringComparer.Ordinal);
            if (expected != null) foreach (var pair in expected) required[pair.Key] = pair.Value;
            // A lost shader reference may expose no Properties block. These
            // verified family contracts still reject same-name flat stand-ins.
            if (shaderName == "DynamicLiquidBottle/Amber Liquid")
            {
                required["_FillLUT"] = "Texture2D"; required["_FillLevel"] = "Float";
                required["_LiquidColor"] = "Vector"; required["_Absorption"] = "Vector";
                required["_MotionOrigin"] = "Vector"; required["_IOR"] = "Float";
            }
            else if (shaderName == "DynamicLiquidBottle/Glass")
            {
                required["_FillLUT"] = "Texture2D"; required["_FillLevel"] = "Float";
                required["_Absorption"] = "Vector"; required["_IOR"] = "Float";
                required["_WallThickness"] = "Float"; required["_Imperfections"] = "Texture2D";
            }
            return required.Where(pair => installed == null || !installed.TryGetValue(pair.Key, out var type) ||
                PropertyType(type) != PropertyType(pair.Value)).Select(pair => pair.Key).OrderBy(name => name, StringComparer.Ordinal).ToArray();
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
