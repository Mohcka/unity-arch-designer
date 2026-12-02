using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>
    /// Builds a Wood-style <see cref="ArchStairs"/>: the C# port of the Blender "Stair Generator" node setup
    /// (Blender/Staircase/Staircase_Parts.blend). Same parts, same formulas:
    ///   carpeted step blocks and treads (with nosing), a painted underside, a side board (stringer) on the railing
    ///   side and optionally on the wall side, then a railing from the stair kit: a newel post at each end, one
    ///   baluster per tread in between, and the handrail stretched along the slope.
    ///
    /// Stair frame, as in Blender: x across (+x is the right as you walk up), y up the stairs from the front edge of
    /// the first step, z up from the stair's base. Width is the treads' width; the side boards sit outside it.
    /// Steps and boards go into the Structure mesh (they get the collider); the railing goes into Fixtures (no
    /// collider, no shadow), so the Tripo-detailed balusters don't end up in the physics mesh.
    /// </summary>
    public static class ArchWoodStairs
    {
        struct Frame
        {
            public Vector3 o, r, f, u;
            public Vector3 P(float x, float y, float z) => o + r * x + f * y + u * z;
            public Vector3 D(float x, float y, float z) => r * x + f * y + u * z;
        }

        /// <summary>Collects triangles with their own normals and grain-following UVs, then appends them.</summary>
        class Batch
        {
            public readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<int> t = new List<int>();

            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing, Vector3 grain)
            {
                Vector3 nn = Vector3.Cross(b - a, d - a);
                if (nn.sqrMagnitude < 1e-12f) nn = Vector3.Cross(c - b, d - b);
                if (nn.sqrMagnitude < 1e-12f) return;
                nn.Normalize();
                // Same convention as ArchMeshData.Quad: triangles (a,b,c),(a,c,d) face along Cross(b-a, d-a).
                if (Vector3.Dot(nn, facing) < 0) { var s = b; b = d; d = s; nn = -nn; }
                int i = v.Count;
                foreach (var p in new[] { a, b, c, d }) { v.Add(p); n.Add(nn); uv.Add(Project(p, nn, grain)); }
                t.Add(i); t.Add(i + 1); t.Add(i + 2);
                t.Add(i); t.Add(i + 2); t.Add(i + 3);
            }

            public void Flush(ArchMeshData mesh, string key)
            {
                if (v.Count > 0) mesh.Append(key, v, n, uv, t);
            }
        }

        /// <summary>
        /// Metre-scale UVs with V along the grain: the face is projected on whichever of the two cross-grain axes it
        /// faces least (a box projection turned to the grain), like the Blender material's grain-aligned box mapping.
        /// </summary>
        static Vector2 Project(Vector3 p, Vector3 n, Vector3 grain)
        {
            Vector3 a1 = Vector3.Cross(grain, Vector3.up);
            if (a1.sqrMagnitude < 1e-6f) a1 = Vector3.Cross(grain, Vector3.right);
            a1.Normalize();
            Vector3 a2 = Vector3.Cross(grain, a1).normalized;
            float u = Mathf.Abs(Vector3.Dot(n, a1)) >= Mathf.Abs(Vector3.Dot(n, a2)) ? Vector3.Dot(p, a2) : Vector3.Dot(p, a1);
            return new Vector2(u, Vector3.Dot(p, grain));
        }

        public static void Build(ArchMeshData structure, ArchMeshData fixtures, ArchLevel level, ArchStairs s)
        {
            int n = Mathf.Max(1, s.steps);
            float fh = Mathf.Max(0.01f, s.rise), run = Mathf.Max(0.01f, s.run);
            float r = fh / n, t = run / n, tl = run, slope = r / t;
            float hw = s.width * 0.5f, tt = Mathf.Clamp(s.treadThickness, 0.001f, r);
            float side = s.railSide == StairSide.Right ? 1f : -1f;

            Vector2 f2 = ArchGeometry.Forward(s.rotation), r2 = ArchGeometry.Right(s.rotation);
            var fr = new Frame
            {
                o = ArchGeometry.To3(s.position, level.elevation + s.baseOffset),
                r = new Vector3(r2.x, 0, r2.y), f = new Vector3(f2.x, 0, f2.y), u = Vector3.up,
            };

            // ---- steps: a carpeted block under every tread, and the tread with its nosing
            string carpet = s.carpetMaterial;
            for (int i = 0; i < n; i++)
            {
                float blockTop = (i + 1) * r - tt;
                if (blockTop > i * r + 0.001f)
                    Box(structure, carpet, fr, -hw, hw, i * t, (i + 1) * t, i * r, blockTop, false);
                Box(structure, carpet, fr, -hw, hw, i * t - s.nosing, (i + 1) * t, blockTop, (i + 1) * r, true);
            }

            // ---- underside: a painted slab under the step line, flat on the floor, ending at the top floor
            float ub = Mathf.Clamp(s.stringerDepth / slope, 0, tl), ut = Mathf.Clamp(fh / slope, 0, tl);
            float[] uy = { 0, Mathf.Min(ub, ut), Mathf.Max(ub, ut), tl };
            Board(structure, s.paintMaterial, fr, -hw, hw, uy, y => Mathf.Min(y * slope, fh), y => Mathf.Max(y * slope - s.stringerDepth, 0), false, Vector3.zero);

            // ---- side boards: above the step corners by stringerAbove, down to stringerDepth below the step line
            float top0 = r + s.stringerAbove, topMax = fh + s.stringerAbove;
            float sb = Mathf.Clamp(s.stringerDepth / slope, 0, tl), st = Mathf.Clamp((topMax - top0) / slope, 0, tl);
            float[] sy = { 0, Mathf.Min(sb, st), Mathf.Max(sb, st), tl };
            Vector3 slopeGrain = fr.D(0, t, r).normalized;
            System.Func<float, float> sTop = y => Mathf.Min(y * slope + top0, topMax), sBot = y => Mathf.Max(y * slope - s.stringerDepth, 0);
            var wood = new Batch();
            BoardInto(wood, fr, side * hw, side * (hw + s.stringerThickness), sy, sTop, sBot, slopeGrain);
            if (s.wallStringer) BoardInto(wood, fr, -side * hw, -side * (hw + s.stringerThickness), sy, sTop, sBot, slopeGrain);
            wood.Flush(structure, s.woodMaterial);

            // ---- railing from the kit
            ArchStairKit kit = s.kit;
            if (kit == null) return;
            float railX = side * (hw - s.railInset);
            float pitch = Mathf.Atan2(r, t);
            var rail = new Batch();
            if (kit.baluster != null)
            {
                float h = Mathf.Max(kit.baluster.bounds.max.y, 0.001f);
                float sz = (r * 0.5f + s.railHeight + s.balusterOverlap) / h;
                for (int k = 0; k < n - 2; k++)
                    CopyPart(rail, kit.baluster, fr, new Vector3(railX, (k + 1.5f) * t, (k + 2) * r), sz, 1f, 0f, Vector3.up);
            }
            if (kit.newel != null)
            {
                float h = Mathf.Max(kit.newel.bounds.max.y, 0.001f);
                float yb = 0.3f * t, yt = (n - 0.5f) * t;
                CopyPart(rail, kit.newel, fr, new Vector3(railX, yb, 0), (yb * slope + r + s.railHeight + s.postExtra) / h, 1f, 0f, Vector3.up);
                CopyPart(rail, kit.newel, fr, new Vector3(railX, yt, fh), (r * 0.5f + s.railHeight + s.postExtra) / h, 1f, 0f, Vector3.up);
            }
            if (kit.handrail != null)
            {
                float len = Mathf.Max(-kit.handrail.bounds.min.z, 0.001f);
                float y0 = 0.3f * t, y1 = (n - 0.5f) * t;
                float l = (y1 - y0) / Mathf.Cos(pitch);
                CopyPart(rail, kit.handrail, fr, new Vector3(railX, y0, y0 * slope + r + s.railHeight), 1f, l / len, pitch, slopeGrain);
            }
            rail.Flush(fixtures, s.woodMaterial);
        }

        /// <summary>
        /// A level railing (<see cref="ArchRailing"/>) from the same kit: a newel post on every point, balusters spread
        /// evenly between the posts at about <c>spacing</c>, and a level handrail along each run. Each run also gets a
        /// thin invisible box in the collision mesh, from the floor to just above the handrail.
        /// </summary>
        public static void BuildRailing(ArchMeshData fixtures, ArchMeshData collision, ArchLevel level, ArchRailing rl)
        {
            if (rl == null || rl.points == null || rl.points.Count < 2) return;
            int count = rl.closed ? rl.points.Count : rl.points.Count - 1;
            float y0 = level.elevation + rl.baseOffset;
            ArchStairKit kit = rl.kit;
            var rail = new Batch();
            for (int i = 0; i < count; i++)
            {
                Vector2 a = rl.points[i], b = rl.points[(i + 1) % rl.points.Count];
                float len = Vector2.Distance(a, b);
                if (len < 0.05f) continue;
                Vector2 f2 = (b - a) / len, r2 = new Vector2(f2.y, -f2.x);
                var fr = new Frame
                {
                    o = ArchGeometry.To3(a, y0),
                    r = new Vector3(r2.x, 0, r2.y), f = new Vector3(f2.x, 0, f2.y), u = Vector3.up,
                };
                Vector3 grainUp = Vector3.up, grainAlong = fr.f;

                if (kit != null && kit.newel != null)
                {
                    float h = Mathf.Max(kit.newel.bounds.max.y, 0.001f);
                    float sz = (rl.height + rl.postExtra) / h;
                    CopyPart(rail, kit.newel, fr, Vector3.zero, sz, 1f, 0f, grainUp);
                    if (!rl.closed && i == count - 1) CopyPart(rail, kit.newel, fr, new Vector3(0, len, 0), sz, 1f, 0f, grainUp);
                }
                if (kit != null && kit.baluster != null)
                {
                    float h = Mathf.Max(kit.baluster.bounds.max.y, 0.001f);
                    float sz = (rl.height + rl.balusterOverlap) / h;
                    int n = Mathf.Max(0, Mathf.RoundToInt(len / Mathf.Max(0.05f, rl.spacing)) - 1);
                    for (int k = 1; k <= n; k++)
                        CopyPart(rail, kit.baluster, fr, new Vector3(0, len * k / (n + 1), 0), sz, 1f, 0f, grainUp);
                }
                if (kit != null && kit.handrail != null)
                {
                    float kl = Mathf.Max(-kit.handrail.bounds.min.z, 0.001f);
                    CopyPart(rail, kit.handrail, fr, new Vector3(0, 0, rl.height), 1f, len / kl, 0f, grainAlong);
                }

                // The guard wall: 8 cm thick, floor to 5 cm over the handrail.
                float top = rl.height + 0.1f;
                collision.Box("collision", fr.P(0, len * 0.5f, top * 0.5f), fr.r * 0.04f, fr.u * (top * 0.5f), fr.f * (len * 0.5f), true);
            }
            rail.Flush(fixtures, string.IsNullOrEmpty(rl.material) ? ArchKeys.StairWood : rl.material);
        }

        /// <summary>An axis-aligned box in the stair frame, with the mesh's usual world-planar UVs (carpet).</summary>
        static void Box(ArchMeshData mesh, string key, Frame fr, float x0, float x1, float y0, float y1, float z0, float z1, bool bottom)
        {
            float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f, cz = (z0 + z1) * 0.5f;
            mesh.Box(key, fr.P(cx, cy, cz), fr.r * ((x1 - x0) * 0.5f), fr.u * ((z1 - z0) * 0.5f), fr.f * ((y1 - y0) * 0.5f), bottom);
        }

        /// <summary>
        /// A board between x0 and x1 whose side outline is given by columns at y with a top and bottom height:
        /// the 4-column side boards and underside of the Blender generator.
        /// </summary>
        static void BoardInto(Batch b, Frame fr, float x0, float x1, float[] ys, System.Func<float, float> top, System.Func<float, float> bot, Vector3 grain)
        {
            float xa = Mathf.Min(x0, x1), xb = Mathf.Max(x0, x1);
            for (int k = 0; k < ys.Length - 1; k++)
            {
                float ya = ys[k], yb = ys[k + 1];
                if (yb - ya < 1e-4f) continue;
                float ta = top(ya), tb = top(yb), ba = bot(ya), bb = bot(yb);
                // outer and inner faces
                b.Quad(fr.P(xb, ya, ba), fr.P(xb, yb, bb), fr.P(xb, yb, tb), fr.P(xb, ya, ta), fr.r, grain);
                b.Quad(fr.P(xa, ya, ba), fr.P(xa, yb, bb), fr.P(xa, yb, tb), fr.P(xa, ya, ta), -fr.r, grain);
                // top and bottom edges
                b.Quad(fr.P(xa, ya, ta), fr.P(xb, ya, ta), fr.P(xb, yb, tb), fr.P(xa, yb, tb), fr.D(0, -(tb - ta), yb - ya), grain);
                b.Quad(fr.P(xa, ya, ba), fr.P(xb, ya, ba), fr.P(xb, yb, bb), fr.P(xa, yb, bb), fr.D(0, bb - ba, -(yb - ya)), grain);
            }
            float y0 = ys[0], y1 = ys[ys.Length - 1];
            if (top(y0) - bot(y0) > 1e-4f)
                b.Quad(fr.P(xa, y0, bot(y0)), fr.P(xb, y0, bot(y0)), fr.P(xb, y0, top(y0)), fr.P(xa, y0, top(y0)), -fr.f, grain);
            if (top(y1) - bot(y1) > 1e-4f)
                b.Quad(fr.P(xa, y1, bot(y1)), fr.P(xb, y1, bot(y1)), fr.P(xb, y1, top(y1)), fr.P(xa, y1, top(y1)), fr.f, grain);
        }

        /// <summary>The painted underside: same outline as a board, planar UVs from the mesh (no grain).</summary>
        static void Board(ArchMeshData mesh, string key, Frame fr, float x0, float x1, float[] ys, System.Func<float, float> top, System.Func<float, float> bot, bool withTop, Vector3 _)
        {
            for (int k = 0; k < ys.Length - 1; k++)
            {
                float ya = ys[k], yb = ys[k + 1];
                if (yb - ya < 1e-4f) continue;
                float ta = top(ya), tb = top(yb), ba = bot(ya), bb = bot(yb);
                mesh.Quad(key, fr.P(x1, ya, ba), fr.P(x1, yb, bb), fr.P(x1, yb, tb), fr.P(x1, ya, ta), fr.r);
                mesh.Quad(key, fr.P(x0, ya, ba), fr.P(x0, yb, bb), fr.P(x0, yb, tb), fr.P(x0, ya, ta), -fr.r);
                mesh.Quad(key, fr.P(x0, ya, ba), fr.P(x1, ya, ba), fr.P(x1, yb, bb), fr.P(x0, yb, bb), fr.D(0, bb - ba, -(yb - ya)));
                if (withTop) mesh.Quad(key, fr.P(x0, ya, ta), fr.P(x1, ya, ta), fr.P(x1, yb, tb), fr.P(x0, yb, tb), fr.D(0, -(tb - ta), yb - ya));
            }
            float y1 = ys[ys.Length - 1];
            if (top(y1) - bot(y1) > 1e-4f)
                mesh.Quad(key, fr.P(x0, y1, bot(y1)), fr.P(x1, y1, bot(y1)), fr.P(x1, y1, top(y1)), fr.P(x0, y1, top(y1)), fr.f);
        }

        /// <summary>
        /// Copies a kit mesh into the stair: turned 180 degrees so its -Z runs up the stairs, stretched on Y (height)
        /// and along its length, tilted up by pitch (the handrail), and placed at a point in the stair frame.
        /// </summary>
        static void CopyPart(Batch b, Mesh m, Frame fr, Vector3 at, float scaleUp, float scaleLength, float pitch, Vector3 grain)
        {
            float c = Mathf.Cos(pitch), sn = Mathf.Sin(pitch);
            Vector3 origin = fr.P(at.x, at.y, at.z);
            // Kit axes in the building: X -> -right, Y -> up (tilted), -Z -> forward (tilted).
            Vector3 ax = -fr.r;
            Vector3 ay = fr.D(0, -sn, c) * scaleUp;
            Vector3 az = -fr.D(0, c, sn) * scaleLength;
            var lin = new Matrix4x4(ax, ay, az, new Vector4(0, 0, 0, 1));
            Matrix4x4 nrm = lin.inverse.transpose;

            Vector3[] mv = m.vertices, mn = m.normals;
            int baseIndex = b.v.Count;
            for (int i = 0; i < mv.Length; i++)
            {
                Vector3 p = origin + lin.MultiplyVector(mv[i]);
                Vector3 nn = mn.Length == mv.Length ? nrm.MultiplyVector(mn[i]).normalized : Vector3.up;
                b.v.Add(p); b.n.Add(nn); b.uv.Add(Project(p, nn, grain));
            }
            for (int sm = 0; sm < m.subMeshCount; sm++)
                foreach (int idx in m.GetTriangles(sm)) b.t.Add(baseIndex + idx);
        }
    }
}
