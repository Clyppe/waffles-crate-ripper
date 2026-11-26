using System.Collections.Generic;

namespace Waffles.CrateRipper
{
    // The editor-backed tests supply real bindings. This compile-only boundary
    // lets Roslyn verify all material/serialization APIs against Unity 2021.3.
    internal static class UnityBindings
    {
        internal static Dictionary<string, ShaderBinding> Shaders() => new Dictionary<string, ShaderBinding>();
    }
}
