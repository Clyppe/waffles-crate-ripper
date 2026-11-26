using System;

namespace Waffles.CrateRipper
{
    // Scalar-only policy so corruption/large-coordinate edge cases can be
    // checked without a Unity editor or modifying any mesh data.
    internal static class MapGeometryBoundsPolicy
    {
        internal static bool Finite(float value)
        { return !float.IsNaN(value) && !float.IsInfinity(value); }

        internal static float Midpoint(float min, float max)
        { return (float)((double)min + ((double)max - min) * .5); }

        internal static float EnclosingExtent(float min, float max, float roundedCenter)
        {
            double needed = Math.Max(Math.Abs((double)min - roundedCenter), Math.Abs((double)max - roundedCenter));
            float extent = (float)needed;
            // Round outward. A midpoint at a large coordinate can round to one
            // endpoint; half the raw span would then omit the other endpoint.
            if ((double)extent < needed && Finite(extent))
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(extent), 0);
                extent = BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0);
            }
            return extent;
        }

        internal static bool NeedsRepair(float cx, float cy, float cz, float ex, float ey, float ez,
            float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
        {
            if (!Finite(minX) || !Finite(minY) || !Finite(minZ) || !Finite(maxX) || !Finite(maxY) || !Finite(maxZ) ||
                minX > maxX || minY > maxY || minZ > maxZ) return false;
            if (!Finite(cx) || !Finite(cy) || !Finite(cz) || !Finite(ex) || !Finite(ey) || !Finite(ez) || ex < 0 || ey < 0 || ez < 0)
                return true;
            return Outside(cx - ex, cx + ex, minX, maxX) || Outside(cy - ey, cy + ey, minY, maxY) ||
                Outside(cz - ez, cz + ez, minZ, maxZ);
        }

        private static bool Outside(float low, float high, float min, float max)
        {
            // Finite center/extents can deliberately describe a very expanded
            // box whose derived endpoint overflows to infinity. Such a box
            // still contains finite geometry; do not shrink it automatically.
            if (float.IsNaN(low) || float.IsNaN(high)) return true;
            // Compare the same float endpoints Unity uses. Center magnitude
            // alone must not make a small distant object needlessly re-bound.
            double tolerance = Math.Max(.00001, ((double)max - min) * .000001);
            return min < (double)low - tolerance || max > (double)high + tolerance;
        }
    }
}
