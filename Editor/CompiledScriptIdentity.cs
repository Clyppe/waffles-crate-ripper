using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Waffles.CrateRipper
{
    /// <summary>Read exported DLL type definitions as metadata, never executable code.
    /// A Unity DLL has one GUID but a different MonoScript local ID for each type.</summary>
    internal static class CompiledScriptIdentity
    {
        internal static string Key(string guid, long fileId)
        { return guid.ToLowerInvariant() + ":" + fileId.ToString(CultureInfo.InvariantCulture); }

        internal static Dictionary<string, string> Read(string path, string guid)
        {
            // Unity ships its own Cecil metadata reader. Reflection keeps the
            // package independent of a particular editor Cecil assembly version.
            // The exported DLL itself is never Assembly.Load'ed or executed.
            var cecil = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Unity.Cecil" || a.GetName().Name == "Mono.Cecil");
            if (cecil == null)
            {
                try { cecil = Assembly.Load("Unity.Cecil"); }
                catch { cecil = Assembly.Load("Mono.Cecil"); }
            }
            var moduleType = cecil.GetType("Mono.Cecil.ModuleDefinition", true);
            var read = moduleType.GetMethod("ReadModule", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Stream) }, null);
            if (read == null) throw new NotSupportedException("The installed Cecil reader has no metadata-only ReadModule API.");
            using (var stream = LongPathFile.OpenRead(path))
            {
                var module = read.Invoke(null, new object[] { stream });
                try
                {
                    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var type in (IEnumerable)moduleType.GetProperty("Types").GetValue(module, null))
                    {
                        var definition = type.GetType();
                        string name = (string)definition.GetProperty("Name").GetValue(type, null);
                        string ns = (string)definition.GetProperty("Namespace").GetValue(type, null);
                        // Module.Types contains only top-level definitions;
                        // open generics cannot be ordinary Unity MonoScripts.
                        if (string.IsNullOrEmpty(name) || name[0] == '<' || name.IndexOf('`') >= 0) continue;
                        string key = Key(guid, FileId(ns, name));
                        string full = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
                        string previous;
                        if (result.TryGetValue(key, out previous) && previous != full) ambiguous.Add(key);
                        else result[key] = full;
                    }
                    foreach (var key in ambiguous) result.Remove(key);
                    return result;
                }
                finally { (module as IDisposable)?.Dispose(); }
            }
        }

        internal static int FileId(string ns, string name)
        {
            var digest = Md4(Encoding.UTF8.GetBytes("s\0\0\0" + (ns ?? "") + name));
            return unchecked((int)((uint)digest[0] | (uint)digest[1] << 8 | (uint)digest[2] << 16 | (uint)digest[3] << 24));
        }

        // RFC 1320 MD4, as used by Unity's imported-DLL MonoScript local IDs.
        // This is an identity hash, not a security or authenticity check.
        internal static byte[] Md4(byte[] bytes)
        {
            int length = checked(((bytes.Length + 8) / 64 + 1) * 64);
            var padded = new byte[length]; Array.Copy(bytes, padded, bytes.Length); padded[bytes.Length] = 0x80;
            ulong bits = (ulong)bytes.Length * 8;
            for (int i = 0; i < 8; i++) padded[length - 8 + i] = (byte)(bits >> (8 * i));
            uint aa = 0x67452301, bb = 0xefcdab89, cc = 0x98badcfe, dd = 0x10325476;
            var words = new uint[16]; var shifts1 = new[] { 3, 7, 11, 19 }; var shifts2 = new[] { 3, 5, 9, 13 }; var shifts3 = new[] { 3, 9, 11, 15 };
            var indices3 = new[] { 0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15 };
            unchecked
            {
                for (int offset = 0; offset < length; offset += 64)
                {
                    for (int i = 0; i < 16; i++) { int j = offset + i * 4; words[i] = (uint)padded[j] | (uint)padded[j + 1] << 8 | (uint)padded[j + 2] << 16 | (uint)padded[j + 3] << 24; }
                    uint a = aa, b = bb, c = cc, d = dd;
                    for (int round = 0; round < 3; round++)
                    for (int i = 0; i < 16; i++)
                    {
                        uint function = round == 0 ? (b & c) | (~b & d) : round == 1 ? (b & c) | (b & d) | (c & d) : b ^ c ^ d;
                        int index = round == 0 ? i : round == 1 ? i % 4 * 4 + i / 4 : indices3[i];
                        int shift = (round == 0 ? shifts1 : round == 1 ? shifts2 : shifts3)[i % 4];
                        uint sum = a + function + words[index] + (round == 0 ? 0u : round == 1 ? 0x5a827999u : 0x6ed9eba1u);
                        uint next = (sum << shift) | (sum >> (32 - shift)); a = d; d = c; c = b; b = next;
                    }
                    aa += a; bb += b; cc += c; dd += d;
                }
            }
            var digest = new byte[16]; var state = new[] { aa, bb, cc, dd };
            for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) digest[i * 4 + j] = (byte)(state[i] >> (8 * j));
            return digest;
        }
    }
}
