using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>
    /// Roof underside queries used to fit attic walls and ceilings under the roof.
    /// The underside matches what <see cref="ArchGenerator"/> builds: the top surface minus the roof thickness.
    /// </summary>
    public static class ArchRoofMath
    {
        /// <summary>Roof axes and half extents, with the hip-roof swap the generator applies (ridge along the long side).</summary>
        public static void Frame(ArchRoof r, out Vector2 rx, out Vector2 rz, out float hx, out float hz)
        {
            Vector2 size = r.size; float rot = r.rotation;
            if (r.type == RoofType.Hip && size.x > size.y) { size = new Vector2(size.y, size.x); rot += 90f; }
            rx = ArchGeometry.Right(rot); rz = ArchGeometry.Forward(rot);
            hx = size.x * 0.5f; hz = size.y * 0.5f;
        }

        static float Tan(ArchRoof r) => Mathf.Tan(Mathf.Clamp(r.pitch, 0, 80) * Mathf.Deg2Rad);

        /// <summary>Height of the roof's underside above p (building space), or false if p is outside the eaves.</summary>
        public static bool Underside(ArchRoof r, Vector2 p, out float y)
        {
            Frame(r, out var rx, out var rz, out float hx, out float hz);
            Vector2 rel = p - r.center;
            float x = Vector2.Dot(rel, rx), z = Vector2.Dot(rel, rz);
            float o = r.overhang, ex = hx + o, ez = hz + o;
            y = 0;
            if (Mathf.Abs(x) > ex + 1e-4f || Mathf.Abs(z) > ez + 1e-4f) return false;
            float tan = Tan(r), f;
            switch (r.type)
            {
                case RoofType.Shed: f = x + hx; break;
                case RoofType.Gable: f = hx - Mathf.Abs(x); break;
                case RoofType.Hip: f = Mathf.Min(ex - Mathf.Abs(x), ez - Mathf.Abs(z)) - o; break;
                default: f = 0; break;
            }
            y = r.baseHeight + tan * f;
            return true;
        }

        /// <summary>Roofs that cover an attic at <paramref name="atticElevation"/> (they sit on or above it).</summary>
        public static bool Covers(ArchRoof r, float atticElevation) => r.baseHeight >= atticElevation - 0.05f;

        /// <summary>Lowest roof underside above p among roofs covering the attic; false if no roof is above p.</summary>
        public static bool UndersideAt(ArchBuildingData d, float atticElevation, Vector2 p, out float y)
        {
            y = float.MaxValue; bool any = false;
            foreach (var r in d.roofs)
            {
                if (!Covers(r, atticElevation) || !Underside(r, p, out float ry)) continue;
                if (ry < y) y = ry;
                any = true;
            }
            return any;
        }

        /// <summary>
        /// Distances along the line origin + dir * x (x in [x0, x1]) where the roof underside changes slope:
        /// ridges, hips and eaves of every covering roof, plus regular samples so overlapping roofs are followed closely.
        /// </summary>
        public static void Breaks(ArchBuildingData d, float atticElevation, Vector2 origin, Vector2 dir, float x0, float x1, List<float> outX)
        {
            outX.Clear();
            if (x1 <= x0) return;
            foreach (var r in d.roofs)
            {
                if (!Covers(r, atticElevation)) continue;
                Frame(r, out var rx, out var rz, out float hx, out float hz);
                float ex = hx + r.overhang, ez = hz + r.overhang;
                // Local coordinates are linear in x: lx(x) = ax + bx * x, lz(x) = az + bz * x.
                Vector2 rel = origin - r.center;
                float ax = Vector2.Dot(rel, rx), bx = Vector2.Dot(dir, rx), az = Vector2.Dot(rel, rz), bz = Vector2.Dot(dir, rz);
                void Root(float a, float b, float c) // a + b * x = c
                {
                    if (Mathf.Abs(b) < 1e-6f) return;
                    float x = (c - a) / b;
                    if (x > x0 + 1e-4f && x < x1 - 1e-4f) outX.Add(x);
                }
                Root(ax, bx, ex); Root(ax, bx, -ex); Root(az, bz, ez); Root(az, bz, -ez);
                if (r.type == RoofType.Gable || r.type == RoofType.Hip) Root(ax, bx, 0);
                if (r.type == RoofType.Hip)
                {
                    Root(az, bz, 0);
                    // Hip lines: |lx| - |lz| = ex - ez for each sign combination.
                    for (int sx = -1; sx <= 1; sx += 2)
                        for (int sz = -1; sz <= 1; sz += 2)
                            Root(sx * ax - sz * az, sx * bx - sz * bz, ex - ez);
                }
            }
            if (d.roofs.Count > 1)
                for (float x = x0 + 0.5f; x < x1 - 0.05f; x += 0.5f) outX.Add(x);
            outX.Sort();
        }

        /// <summary>
        /// Convex plan region (building space) where this roof's underside is at least <paramref name="y"/> high,
        /// i.e. where a flat ceiling at that height fits under it. Null if nowhere.
        /// </summary>
        public static List<Vector2> RegionAbove(ArchRoof r, float y)
        {
            Frame(r, out var rx, out var rz, out float hx, out float hz);
            float o = r.overhang, ex = hx + o, ez = hz + o, tan = Tan(r);
            float k = tan > 1e-4f ? (y - r.baseHeight) / tan : (y <= r.baseHeight ? float.NegativeInfinity : float.PositiveInfinity);
            float xMin = -ex, xMax = ex, zMin = -ez, zMax = ez;
            switch (r.type)
            {
                case RoofType.Flat: if (r.baseHeight < y) return null; break;
                case RoofType.Shed: xMin = Mathf.Max(xMin, k - hx); break;
                case RoofType.Gable: { float h = hx - k; xMin = Mathf.Max(xMin, -h); xMax = Mathf.Min(xMax, h); break; }
                case RoofType.Hip:
                {
                    float m = k + o;   // min(ex - |x|, ez - |z|) >= m
                    xMin = Mathf.Max(xMin, -(ex - m)); xMax = Mathf.Min(xMax, ex - m);
                    zMin = Mathf.Max(zMin, -(ez - m)); zMax = Mathf.Min(zMax, ez - m);
                    break;
                }
            }
            if (xMax - xMin < 0.01f || zMax - zMin < 0.01f) return null;
            return new List<Vector2>
            {
                r.center + rx * xMin + rz * zMin, r.center + rx * xMax + rz * zMin,
                r.center + rx * xMax + rz * zMax, r.center + rx * xMin + rz * zMax,
            };
        }

        /// <summary>Sutherland–Hodgman: clip a simple polygon against a convex polygon (any winding).</summary>
        public static List<Vector2> ClipConvex(IList<Vector2> subject, IList<Vector2> clip)
        {
            var output = new List<Vector2>(subject);
            float wind = ArchGeometry.SignedArea(clip) >= 0 ? 1 : -1;
            for (int i = 0; i < clip.Count && output.Count > 0; i++)
            {
                Vector2 a = clip[i], b = clip[(i + 1) % clip.Count];
                var input = output; output = new List<Vector2>();
                bool Inside(Vector2 p) => ArchGeometry.Cross(b - a, p - a) * wind >= -1e-6f;
                for (int j = 0; j < input.Count; j++)
                {
                    Vector2 p = input[j], q = input[(j + 1) % input.Count];
                    bool pin = Inside(p), qin = Inside(q);
                    if (pin) output.Add(p);
                    if (pin != qin)
                    {
                        float da = ArchGeometry.Cross(b - a, p - a), db = ArchGeometry.Cross(b - a, q - a);
                        output.Add(Vector2.Lerp(p, q, da / (da - db)));
                    }
                }
            }
            return output;
        }
    }
}
