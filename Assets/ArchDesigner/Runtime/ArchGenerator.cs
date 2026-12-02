using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>Collision: an invisible collider only (no renderer), e.g. the guard wall of a railing.</summary>
    public enum ArchCategory { Walls, Floors, Ceilings, Roof, Structure, Fixtures, Glass, Collision }

    public class ArchOutput
    {
        public int level;               // -1 = roof group
        public ArchCategory category;
        public ArchMeshData data = new ArchMeshData();
    }

    public class ArchPrefabPlacement
    {
        public GameObject prefab;
        public Vector3 position;
        public Quaternion rotation;
        public int level;
        public string name;
    }

    public class ArchGenResult
    {
        public readonly List<ArchOutput> outputs = new List<ArchOutput>();
        public readonly List<ArchPrefabPlacement> prefabs = new List<ArchPrefabPlacement>();

        public ArchMeshData Get(int level, ArchCategory category)
        {
            foreach (var o in outputs)
                if (o.level == level && o.category == category) return o.data;
            var n = new ArchOutput { level = level, category = category };
            outputs.Add(n);
            return n.data;
        }
    }

    /// <summary>Turns ArchBuildingData into mesh data. Pure function of the data: no scene access.</summary>
    public static class ArchGenerator
    {
        struct WallEnd
        {
            public Vector2 left, right, apex;
            public bool joined, cap;
        }

        class Ray
        {
            public int wall; public bool atB;
            public Vector2 node, dir; public float t;
            public Vector2 left, right;
            public bool joined, cap = true;
            public float angle;
        }

        /// <param name="wallClamp">If > 0, walls are cut at this height above each floor (cutaway view).</param>
        public static ArchGenResult Generate(ArchBuildingData data, float wallClamp = 0)
        {
            var result = new ArchGenResult();
            int baseLevel = BaseLevel(data);
            for (int li = 0; li < data.levels.Count; li++)
            {
                var level = data.levels[li];
                BuildWalls(result, data, level, li, wallClamp);
                BuildRooms(result, data, level, li, li == baseLevel);
                if (li == baseLevel && data.foundation) BuildFoundation(result.Get(li, ArchCategory.Walls), data, level);
                foreach (var c in level.columns) BuildColumn(result.Get(li, ArchCategory.Structure), level, c);
                foreach (var s in level.stairs)
                {
                    if (s.style == StairStyle.Wood) ArchWoodStairs.Build(result.Get(li, ArchCategory.Structure), result.Get(li, ArchCategory.Fixtures), level, s);
                    else BuildStairs(result.Get(li, ArchCategory.Structure), level, s);
                }
                if (level.railings != null)
                    foreach (var rl in level.railings)
                        ArchWoodStairs.BuildRailing(result.Get(li, ArchCategory.Fixtures), result.Get(li, ArchCategory.Collision), level, rl);
            }
            foreach (var roof in data.roofs) BuildRoof(result.Get(-1, ArchCategory.Roof), data, roof);
            return result;
        }

        // ------------------------------------------------------------------ walls

        static void ComputeEnds(ArchLevel level, WallEnd[] endA, WallEnd[] endB)
        {
            var rays = new List<Ray>();
            for (int i = 0; i < level.walls.Count; i++)
            {
                var w = level.walls[i];
                if (w.Length < ArchGeometry.Eps) continue;
                rays.Add(new Ray { wall = i, atB = false, node = w.a, dir = w.Dir, t = w.thickness });
                rays.Add(new Ray { wall = i, atB = true, node = w.b, dir = -w.Dir, t = w.thickness });
            }
            foreach (var r in rays)
            {
                Vector2 p = new Vector2(-r.dir.y, r.dir.x) * (r.t * 0.5f);
                r.left = r.node + p; r.right = r.node - p;
                r.angle = Mathf.Atan2(r.dir.y, r.dir.x);
            }

            var done = new bool[rays.Count];
            for (int i = 0; i < rays.Count; i++)
            {
                if (done[i]) continue;
                var group = new List<Ray> { rays[i] };
                done[i] = true;
                for (int j = i + 1; j < rays.Count; j++)
                    if (!done[j] && (rays[j].node - rays[i].node).sqrMagnitude < ArchGeometry.Eps * ArchGeometry.Eps)
                    { group.Add(rays[j]); done[j] = true; }

                if (group.Count == 1) { TrimTJunction(level, group[0]); continue; }

                group.Sort((x, y) => x.angle.CompareTo(y.angle));
                for (int k = 0; k < group.Count; k++)
                {
                    Ray a = group[k], b = group[(k + 1) % group.Count];
                    a.joined = b.joined = true; a.cap = b.cap = false;
                    // Corner between a's left edge and b's right edge.
                    Vector2 pa = a.node + new Vector2(-a.dir.y, a.dir.x) * (a.t * 0.5f);
                    Vector2 pb = b.node - new Vector2(-b.dir.y, b.dir.x) * (b.t * 0.5f);
                    float denom = ArchGeometry.Cross(a.dir, b.dir);
                    if (Mathf.Abs(denom) < 1e-3f) { a.left = pa; b.right = pb; continue; }
                    float s = ArchGeometry.Cross(pb - pa, b.dir) / denom;
                    Vector2 c = pa + a.dir * s;
                    if ((c - a.node).magnitude > 3f * Mathf.Max(a.t, b.t)) { a.left = pa; b.right = pb; continue; }
                    a.left = c; b.right = c;
                }
            }

            foreach (var r in rays)
            {
                var e = new WallEnd { joined = r.joined, cap = r.cap, apex = r.node };
                if (!r.atB) { e.left = r.left; e.right = r.right; endA[r.wall] = e; }
                else { e.left = r.right; e.right = r.left; endB[r.wall] = e; }
            }
        }

        // A free wall end that lands on the middle of another wall is pulled back to that wall's face.
        static void TrimTJunction(ArchLevel level, Ray r)
        {
            for (int i = 0; i < level.walls.Count; i++)
            {
                if (i == r.wall) continue;
                var w = level.walls[i];
                if (w.Length < ArchGeometry.Eps) continue;
                float d = ArchGeometry.DistanceToSegment(r.node, w.a, w.b, out float t);
                if (d > ArchGeometry.Eps * 2 || t <= 0.001f || t >= 0.999f) continue;
                float sin = Mathf.Abs(ArchGeometry.Cross(r.dir, w.Dir));
                if (sin < 0.2f) continue;
                Vector2 p = r.node + r.dir * (w.thickness * 0.5f / sin);
                Vector2 perp = new Vector2(-r.dir.y, r.dir.x) * (r.t * 0.5f);
                r.left = p + perp; r.right = p - perp; r.cap = false;
                return;
            }
        }

        /// <summary>
        /// The part of a wall (distances along a->b) that is not covered by the walls joining it at either end.
        /// Openings have to stay inside it: outside, the adjoining wall's body is in the way.
        /// </summary>
        public static void ClearSpan(ArchLevel level, ArchWall w, out float x0, out float x1)
        {
            x0 = 0; x1 = w.Length;
            int n = level.walls.Count, wi = level.walls.IndexOf(w);
            if (wi < 0 || x1 < ArchGeometry.Eps) return;
            var endA = new WallEnd[n]; var endB = new WallEnd[n];
            ComputeEnds(level, endA, endB);
            ClearSpan(w, endA[wi], endB[wi], out x0, out x1);
        }

        static void ClearSpan(ArchWall w, WallEnd ea, WallEnd eb, out float x0, out float x1)
        {
            Vector2 d = w.Dir;
            x0 = Mathf.Max(0, Mathf.Max(Vector2.Dot(ea.left - w.a, d), Vector2.Dot(ea.right - w.a, d)));
            x1 = Mathf.Min(w.Length, Mathf.Min(Vector2.Dot(eb.left - w.a, d), Vector2.Dot(eb.right - w.a, d)));
            if (x1 < x0) x0 = x1 = (x0 + x1) * 0.5f;
        }

        public static ArchRoom FindRoom(ArchLevel level, Vector2 p, bool includeOutdoor = false)
        {
            foreach (var room in level.rooms)
                if ((includeOutdoor || !room.outdoor) && room.points.Count >= 3 && ArchGeometry.PointInPolygon(p, room.points))
                    return room;
            return null;
        }

        /// <summary>Palette key actually used by a wall side (side: +1 = left of a->b, -1 = right).</summary>
        public static string SideMaterial(ArchLevel level, ArchWall w, int side)
        {
            string explicitKey = side > 0 ? w.leftMaterial : w.rightMaterial;
            if (!string.IsNullOrEmpty(explicitKey)) return explicitKey;
            Vector2 probe = (w.a + w.b) * 0.5f + w.Perp * (side * (w.thickness * 0.5f + 0.05f));
            var room = FindRoom(level, probe);
            if (room == null) return ArchKeys.Exterior;
            return string.IsNullOrEmpty(room.wallMaterial) ? ArchKeys.Interior : room.wallMaterial;
        }

        struct Hole { public float x0, x1, y0, y1; public ArchOpening o; }

        /// <summary>
        /// The floor of the next level up, if there is a gap between this level's ceiling and it and the next level has
        /// a room over this wall (either side of it). Walls with nothing above stop at the ceiling as before.
        /// </summary>
        static bool SlabTop(ArchBuildingData data, ArchLevel level, ArchWall w, out float top)
        {
            top = 0;
            float ceiling = level.elevation + level.height;
            ArchLevel next = null;
            foreach (var l in data.levels)
                if (l != level && l.elevation > level.elevation + 0.01f && (next == null || l.elevation < next.elevation)) next = l;
            if (next == null || next.elevation <= ceiling + 0.01f || next.elevation - ceiling > 1.5f) return false;
            Vector2 mid = (w.a + w.b) * 0.5f, side = w.Perp * (w.thickness * 0.5f + 0.05f);
            foreach (var room in next.rooms)
            {
                if (room.points.Count < 3) continue;
                if (ArchGeometry.PointInPolygon(mid + side, room.points) || ArchGeometry.PointInPolygon(mid - side, room.points))
                {
                    top = next.elevation;
                    return true;
                }
            }
            return false;
        }

        static void BuildWalls(ArchGenResult result, ArchBuildingData data, ArchLevel level, int li, float wallClamp)
        {
            int n = level.walls.Count;
            if (n == 0) return;
            var endA = new WallEnd[n]; var endB = new WallEnd[n];
            ComputeEnds(level, endA, endB);
            var mesh = result.Get(li, ArchCategory.Walls);

            for (int wi = 0; wi < n; wi++)
            {
                var w = level.walls[wi];
                float len = w.Length;
                if (len < ArchGeometry.Eps) continue;
                Vector2 d = w.Dir, perp = w.Perp;
                Vector3 d3 = new Vector3(d.x, 0, d.y), p3 = new Vector3(perp.x, 0, perp.y);
                float yb = w.baseOffset;
                float elev = level.elevation;
                bool attic = level.attic;
                // Attic walls run up to the roof underside (gable ends close, interior walls stop at the roof);
                // a wall that is not under any roof uses its own / the level height.
                float yt = w.height > 0 ? w.height : attic ? Mathf.Max(level.height, 50f) : level.height;
                // Between storeys there is a slab gap (AddFloor leaves 0.3 m); a wall with the level above it runs on
                // up through that gap to the next floor, or the gap is a see-through band round the building.
                if (!attic && w.height <= 0 && SlabTop(data, level, w, out float slabTop)) yt = slabTop - elev;
                bool clamped = wallClamp > 0 && yt > wallClamp;
                if (clamped) yt = wallClamp;
                if (yt <= yb) continue;
                System.Func<Vector2, float> TopP = q =>
                {
                    if (!attic) return yt;
                    if (!ArchRoofMath.UndersideAt(data, elev, q, out float ry)) return w.height > 0 || clamped ? yt : level.height;
                    return Mathf.Min(yt, ry - elev);
                };
                WallEnd ea = endA[wi], eb = endB[wi];

                // Openings as rectangular holes in wall space (x along the wall, y above the floor).
                var holes = new List<Hole>();
                var sorted = new List<ArchOpening>(w.openings);
                sorted.Sort((p, q) => p.position.CompareTo(q.position));
                float lastX = -1e9f;
                // Holes stop short of the walls joining at either end; cutting into their body would leave an open slot.
                ClearSpan(w, ea, eb, out float clear0, out float clear1);
                foreach (var o in sorted)
                {
                    var h = new Hole
                    {
                        x0 = Mathf.Max(o.position - o.width * 0.5f, clear0 + 0.02f),
                        x1 = Mathf.Min(o.position + o.width * 0.5f, clear1 - 0.02f),
                        y0 = Mathf.Max(o.sill, yb), y1 = Mathf.Min(o.sill + o.height, yt), o = o
                    };
                    if (attic)
                    {
                        float lim = float.MaxValue;
                        for (int k = 0; k <= 4; k++)
                            for (int zs = -1; zs <= 1; zs += 2)
                                lim = Mathf.Min(lim, TopP(w.a + d * Mathf.Lerp(h.x0, h.x1, k / 4f) + w.Perp * (zs * w.thickness * 0.5f)));
                        h.y1 = Mathf.Min(h.y1, lim - 0.02f);
                    }
                    if (h.x1 - h.x0 < 0.05f || h.y1 - h.y0 < 0.05f || h.x0 < lastX) continue;
                    lastX = h.x1;
                    holes.Add(h);
                }

                System.Func<float, float, float, Vector3> P = (x, y, z) =>
                    ArchGeometry.To3(w.a + d * x + perp * z, elev + y);
                System.Func<float, float, float> Top = (x, z) => TopP(w.a + d * x + perp * z);
                float ht = w.thickness * 0.5f;
                var brk = new List<float>();

                // Two side faces, cut around the holes.
                for (int side = 1; side >= -1; side -= 2)
                {
                    string key = SideMaterial(level, w, side);
                    float xs = Vector2.Dot((side > 0 ? ea.left : ea.right) - w.a, d);
                    float xe = Vector2.Dot((side > 0 ? eb.left : eb.right) - w.a, d);
                    float z = side * ht;
                    Vector3 facing = p3 * side;
                    if (attic) ArchRoofMath.Breaks(data, elev, w.a + perp * z, d, xs, xe, brk); else brk.Clear();
                    float x = xs;
                    foreach (var h in holes)
                    {
                        float hx0 = Mathf.Clamp(h.x0, xs, xe), hx1 = Mathf.Clamp(h.x1, xs, xe);
                        if (hx0 > x) Strip(mesh, key, P, Top, brk, x, hx0, yb, z, facing);
                        if (h.y0 > yb) mesh.Quad(key, P(hx0, yb, z), P(hx0, h.y0, z), P(hx1, h.y0, z), P(hx1, yb, z), facing);
                        Strip(mesh, key, P, Top, brk, hx0, hx1, h.y1, z, facing);
                        x = hx1;
                    }
                    if (xe > x) Strip(mesh, key, P, Top, brk, x, xe, yb, z, facing);
                }

                // Reveals (the inside faces of each hole) and fixtures.
                foreach (var h in holes)
                {
                    string rk = string.IsNullOrEmpty(h.o.frameMaterial) ? ArchKeys.Trim : h.o.frameMaterial;
                    mesh.Quad(rk, P(h.x0, h.y0, -ht), P(h.x0, h.y1, -ht), P(h.x0, h.y1, ht), P(h.x0, h.y0, ht), d3);
                    mesh.Quad(rk, P(h.x1, h.y0, -ht), P(h.x1, h.y1, -ht), P(h.x1, h.y1, ht), P(h.x1, h.y0, ht), -d3);
                    if (h.y1 < yt)
                        mesh.Quad(rk, P(h.x0, h.y1, -ht), P(h.x1, h.y1, -ht), P(h.x1, h.y1, ht), P(h.x0, h.y1, ht), Vector3.down);
                    float sy = h.y0 + (h.o.type == OpeningType.Window ? 0 : 0.003f); // threshold sits just above the floor
                    mesh.Quad(rk, P(h.x0, sy, -ht), P(h.x1, sy, -ht), P(h.x1, sy, ht), P(h.x0, sy, ht), Vector3.up);

                    // Cutaway hides fixtures it slices; an attic opening trimmed under the slope just gets a shorter frame.
                    bool cut = clamped && h.o.sill + h.o.height > yt;
                    if (!cut) BuildFixture(result, li, w, h, P, d3, p3);
                }

                // Top cap.
                if (!attic)
                {
                    var top = new List<Vector2> { ea.left, eb.left };
                    if (eb.joined) top.Add(eb.apex);
                    top.Add(eb.right); top.Add(ea.right);
                    if (ea.joined) top.Add(ea.apex);
                    mesh.Flat(ArchKeys.WallTop, top, elev + yt, true);
                }
                else
                {
                    // Sloped cap following the roof, segment by segment along the centre line.
                    ArchRoofMath.Breaks(data, elev, w.a, d, 0, len, brk);
                    float xa = 0;
                    for (int k = 0; k <= brk.Count; k++)
                    {
                        float xb = k < brk.Count ? brk[k] : len;
                        float l0 = Top(xa, -ht), l1 = Top(xb, -ht), r0 = Top(xa, ht), r1 = Top(xb, ht);
                        if (Mathf.Max(Mathf.Max(l0, l1), Mathf.Max(r0, r1)) > yb + 0.01f)
                            mesh.Quad(ArchKeys.WallTop, P(xa, Mathf.Max(yb, l0), -ht), P(xb, Mathf.Max(yb, l1), -ht), P(xb, Mathf.Max(yb, r1), ht), P(xa, Mathf.Max(yb, r0), ht), Vector3.up);
                        xa = xb;
                    }
                }

                // End caps on free ends.
                string capKey = SideMaterial(level, w, 1);
                if (ea.cap)
                {
                    float tl = TopP(ea.left), tr = TopP(ea.right);
                    if (Mathf.Max(tl, tr) > yb)
                        mesh.Quad(capKey, ArchGeometry.To3(ea.left, elev + yb), ArchGeometry.To3(ea.left, elev + Mathf.Max(yb, tl)),
                            ArchGeometry.To3(ea.right, elev + Mathf.Max(yb, tr)), ArchGeometry.To3(ea.right, elev + yb), -d3);
                }
                if (eb.cap)
                {
                    float tl = TopP(eb.left), tr = TopP(eb.right);
                    if (Mathf.Max(tl, tr) > yb)
                        mesh.Quad(capKey, ArchGeometry.To3(eb.left, elev + yb), ArchGeometry.To3(eb.left, elev + Mathf.Max(yb, tl)),
                            ArchGeometry.To3(eb.right, elev + Mathf.Max(yb, tr)), ArchGeometry.To3(eb.right, elev + yb), d3);
                }
            }
        }

        /// <summary>
        /// Wall face from <paramref name="yLow"/> up to Top(x) between x0 and x1, split at the roof break points.
        /// With a constant top this is a single quad.
        /// </summary>
        static void Strip(ArchMeshData mesh, string key, System.Func<float, float, float, Vector3> P, System.Func<float, float, float> Top,
            List<float> brk, float x0, float x1, float yLow, float z, Vector3 facing)
        {
            if (x1 - x0 < 1e-4f) return;
            float xa = x0, ta = Top(x0, z);
            int k = 0;
            while (k < brk.Count && brk[k] <= x0) k++;
            while (true)
            {
                float xb = k < brk.Count && brk[k] < x1 ? brk[k] : x1;
                float tb = Top(xb, z);
                if (ta > yLow || tb > yLow)
                {
                    if (ta >= yLow && tb >= yLow)
                        mesh.Quad(key, P(xa, yLow, z), P(xa, ta, z), P(xb, tb, z), P(xb, yLow, z), facing);
                    else
                    {
                        // The top dips below yLow inside this segment: keep only the part above it (a triangle).
                        float xm = Mathf.Lerp(xa, xb, (yLow - ta) / (tb - ta));
                        if (ta > yLow) mesh.Quad(key, P(xa, yLow, z), P(xa, ta, z), P(xm, yLow, z), P(xm, yLow, z), facing);
                        else mesh.Quad(key, P(xm, yLow, z), P(xm, yLow, z), P(xb, tb, z), P(xb, yLow, z), facing);
                    }
                }
                if (xb >= x1) break;
                xa = xb; ta = tb; k++;
            }
        }

        static void BuildFixture(ArchGenResult result, int li, ArchWall w, Hole h,
            System.Func<float, float, float, Vector3> P, Vector3 d3, Vector3 p3)
        {
            var o = h.o;
            if (o.type == OpeningType.Passage) return;
            float cx = (h.x0 + h.x1) * 0.5f, W = h.x1 - h.x0, H = h.y1 - h.y0;
            if (o.prefab != null)
            {
                result.prefabs.Add(new ArchPrefabPlacement
                {
                    prefab = o.prefab, position = P(cx, h.y0, 0), rotation = Quaternion.LookRotation(p3, Vector3.up),
                    level = li, name = o.id
                });
                return;
            }
            if (!o.generateFill) return;

            var fix = result.Get(li, ArchCategory.Fixtures);
            string fk = string.IsNullOrEmpty(o.frameMaterial) ? ArchKeys.Trim : o.frameMaterial;
            const float fw = 0.05f;
            float depth = w.thickness * 0.5f + 0.02f;
            Vector3 up = Vector3.up;
            bool window = o.type == OpeningType.Window;

            fix.Box(fk, P(h.x0 + fw * 0.5f, h.y0 + H * 0.5f, 0), d3 * (fw * 0.5f), up * (H * 0.5f), p3 * depth);
            fix.Box(fk, P(h.x1 - fw * 0.5f, h.y0 + H * 0.5f, 0), d3 * (fw * 0.5f), up * (H * 0.5f), p3 * depth);
            fix.Box(fk, P(cx, h.y1 - fw * 0.5f, 0), d3 * (W * 0.5f - fw), up * (fw * 0.5f), p3 * depth);

            if (window)
            {
                fix.Box(fk, P(cx, h.y0 + fw * 0.5f, 0), d3 * (W * 0.5f + 0.03f), up * (fw * 0.5f), p3 * (depth + 0.03f));
                float gx0 = h.x0 + fw, gx1 = h.x1 - fw, gy0 = h.y0 + fw, gy1 = h.y1 - fw;
                string gk = string.IsNullOrEmpty(o.fillMaterial) ? ArchKeys.Glass : o.fillMaterial;
                var glass = result.Get(li, ArchCategory.Glass);
                glass.Quad(gk, P(gx0, gy0, 0.005f), P(gx0, gy1, 0.005f), P(gx1, gy1, 0.005f), P(gx1, gy0, 0.005f), p3);
                glass.Quad(gk, P(gx0, gy0, -0.005f), P(gx0, gy1, -0.005f), P(gx1, gy1, -0.005f), P(gx1, gy0, -0.005f), -p3);
                const float mw = 0.015f, md = 0.025f;
                for (int i = 1; i < Mathf.Max(1, o.panesX); i++)
                {
                    float x = Mathf.Lerp(gx0, gx1, i / (float)o.panesX);
                    fix.Box(fk, P(x, (gy0 + gy1) * 0.5f, 0), d3 * mw, up * ((gy1 - gy0) * 0.5f), p3 * md);
                }
                for (int i = 1; i < Mathf.Max(1, o.panesY); i++)
                {
                    float y = Mathf.Lerp(gy0, gy1, i / (float)o.panesY);
                    fix.Box(fk, P(cx, y, 0), d3 * ((gx1 - gx0) * 0.5f), up * mw, p3 * md);
                }
            }
            else
            {
                string dk = string.IsNullOrEmpty(o.fillMaterial) ? ArchKeys.Door : o.fillMaterial;
                float lh = H - fw - 0.01f;
                fix.Box(dk, P(cx, h.y0 + 0.01f + lh * 0.5f, 0), d3 * (W * 0.5f - fw), up * (lh * 0.5f), p3 * 0.02f);
                // Handles on both faces.
                float kx = h.x1 - fw - 0.08f, ky = h.y0 + 1.0f;
                if (ky < h.y1)
                {
                    fix.Box(fk, P(kx, ky, 0.035f), d3 * 0.015f, up * 0.06f, p3 * 0.015f);
                    fix.Box(fk, P(kx, ky, -0.035f), d3 * 0.015f, up * 0.06f, p3 * 0.015f);
                }
            }
        }

        // ------------------------------------------------------------------ rooms

        /// <summary>The lowest storey that is not an attic (the one standing on the ground), or -1.</summary>
        static int BaseLevel(ArchBuildingData data)
        {
            int best = -1;
            for (int i = 0; i < data.levels.Count; i++)
                if (!data.levels[i].attic && (best < 0 || data.levels[i].elevation < data.levels[best].elevation)) best = i;
            return best;
        }

        /// <summary>Bottom of the foundation in building space: foundationDepth below the origin, never above the floor.</summary>
        static float FoundationBottom(ArchBuildingData data, ArchLevel level) =>
            Mathf.Min(-data.foundationDepth, level.elevation - 0.05f);

        /// <summary>
        /// A plinth under every wall of the base storey that has open ground on one side: from the floor down to the
        /// foundation bottom, standing out a little from the outer face. Sides that look onto a slab (a porch) are left
        /// to that slab, whose sides reach just as deep.
        /// </summary>
        static void BuildFoundation(ArchMeshData mesh, ArchBuildingData data, ArchLevel level)
        {
            int n = level.walls.Count;
            if (n == 0) return;
            float top = level.elevation, bottom = FoundationBottom(data, level);
            if (top - bottom < 0.01f) return;
            var endA = new WallEnd[n]; var endB = new WallEnd[n];
            ComputeEnds(level, endA, endB);
            float outset = data.foundationOutset;
            for (int wi = 0; wi < n; wi++)
            {
                var w = level.walls[wi];
                float len = w.Length;
                if (len < ArchGeometry.Eps || w.baseOffset < -0.01f) continue;   // wall already goes down by itself
                Vector2 d = w.Dir, perp = w.Perp, mid = (w.a + w.b) * 0.5f;
                float ht = w.thickness * 0.5f;
                for (int side = 1; side >= -1; side -= 2)
                {
                    Vector2 probe = mid + perp * (side * (ht + 0.05f));
                    if (OnGroundFloor(level, probe)) continue;
                    // Outer face corners at each end: past the wall end on an outside corner, so the plinths meet there.
                    float xa = Vector2.Dot((side > 0 ? endA[wi].left : endA[wi].right) - w.a, d);
                    float xb = Vector2.Dot((side > 0 ? endB[wi].left : endB[wi].right) - w.a, d);
                    float x0 = xa < -0.001f ? xa - outset : Mathf.Min(xa, 0f);
                    float x1 = xb > len + 0.001f ? xb + outset : Mathf.Max(xb, len);
                    if (x1 - x0 < 0.01f) continue;
                    // From the wall centre line out past the outer face.
                    float z0 = 0f, z1 = side * (ht + outset);
                    Vector2 c2 = w.a + d * ((x0 + x1) * 0.5f) + perp * ((z0 + z1) * 0.5f);
                    Vector3 c = ArchGeometry.To3(c2, (top + bottom) * 0.5f);
                    mesh.Box(ArchKeys.Foundation, c,
                        new Vector3(d.x, 0, d.y) * ((x1 - x0) * 0.5f),
                        Vector3.up * ((top - bottom) * 0.5f),
                        new Vector3(perp.x, 0, perp.y) * (Mathf.Abs(z1 - z0) * 0.5f), false);
                }
            }
        }

        /// <summary>True where the base storey has a floor that covers the ground: an indoor room, or a slab (porch).</summary>
        static bool OnGroundFloor(ArchLevel level, Vector2 p)
        {
            foreach (var room in level.rooms)
                if (room.floor && room.points.Count >= 3 && (!room.outdoor || room.slabThickness > 0) &&
                    ArchGeometry.PointInPolygon(p, room.points))
                    return true;
            return false;
        }

        static void BuildRooms(ArchGenResult result, ArchBuildingData data, ArchLevel level, int li, bool isBase)
        {
            foreach (var room in level.rooms)
            {
                if (room.points.Count < 3) continue;
                if (room.floor)
                {
                    var floors = result.Get(li, ArchCategory.Floors);
                    string fk = string.IsNullOrEmpty(room.floorMaterial) ? ArchKeys.Floor : room.floorMaterial;
                    floors.Flat(fk, room.points, level.elevation, true);
                    if (room.slabThickness > 0)
                    {
                        // A slab on the ground goes down as far as the foundation, so it never floats on a slope.
                        float slabBottom = level.elevation - room.slabThickness;
                        if (isBase && data.foundation) slabBottom = Mathf.Min(slabBottom, FoundationBottom(data, level));
                        Vector2 c = ArchGeometry.Centroid(room.points);
                        float sign = ArchGeometry.SignedArea(room.points) > 0 ? 1 : -1;
                        for (int i = 0; i < room.points.Count; i++)
                        {
                            Vector2 a = room.points[i], b = room.points[(i + 1) % room.points.Count];
                            Vector2 e = (b - a).normalized;
                            Vector2 outward = new Vector2(e.y, -e.x) * sign;
                            floors.Quad(ArchKeys.Foundation,
                                ArchGeometry.To3(a, slabBottom), ArchGeometry.To3(a, level.elevation),
                                ArchGeometry.To3(b, level.elevation), ArchGeometry.To3(b, slabBottom),
                                new Vector3(outward.x, 0, outward.y));
                        }
                    }
                }
                if (!room.ceiling && !room.outdoor && !level.attic) LineSlabOpening(result, data, level, li, room);
                if (room.ceiling)
                {
                    string ck = string.IsNullOrEmpty(room.ceilingMaterial) ? ArchKeys.Ceiling : room.ceilingMaterial;
                    float cy = level.elevation + level.height;
                    var ceilings = result.Get(li, ArchCategory.Ceilings);
                    if (!level.attic) { ceilings.Flat(ck, room.points, cy, false); continue; }
                    // Attic: a flat ceiling only where the roof is above that height; elsewhere the roof underside is the ceiling.
                    Vector2 c = ArchGeometry.Centroid(room.points);
                    ArchRoof over = null; float lowest = float.MaxValue;
                    foreach (var r in data.roofs)
                        if (ArchRoofMath.Covers(r, level.elevation) && ArchRoofMath.Underside(r, c, out float ry) && ry < lowest) { lowest = ry; over = r; }
                    if (over == null) { ceilings.Flat(ck, room.points, cy, false); continue; }
                    var region = ArchRoofMath.RegionAbove(over, cy);
                    if (region == null) continue;
                    var clipped = ArchRoofMath.ClipConvex(room.points, region);
                    if (clipped.Count >= 3 && Mathf.Abs(ArchGeometry.SignedArea(clipped)) > 0.01f) ceilings.Flat(ck, clipped, cy, false);
                }
            }
        }

        /// <summary>
        /// A room open above (a stairwell) under a higher storey: the slab gap between this ceiling and the next floor
        /// gets sides facing into the opening, so you don't see into the gap (or out through it) where a flight comes
        /// up through the floor. Sides along a wall end up inside the wall, which already runs up to the next floor.
        /// </summary>
        static void LineSlabOpening(ArchGenResult result, ArchBuildingData data, ArchLevel level, int li, ArchRoom room)
        {
            float bottom = level.elevation + level.height;
            float top = float.MaxValue;
            foreach (var other in data.levels)
                if (other != level && other.elevation > bottom + 0.01f && other.elevation < top) top = other.elevation;
            if (top == float.MaxValue || top - bottom > 1.5f) return;

            string key = string.IsNullOrEmpty(room.ceilingMaterial) ? ArchKeys.Ceiling : room.ceilingMaterial;
            var ceilings = result.Get(li, ArchCategory.Ceilings);
            float sign = ArchGeometry.SignedArea(room.points) > 0 ? 1 : -1;
            for (int i = 0; i < room.points.Count; i++)
            {
                Vector2 a = room.points[i], b = room.points[(i + 1) % room.points.Count];
                Vector2 e = (b - a).normalized;
                Vector2 inward = -new Vector2(e.y, -e.x) * sign;
                ceilings.Quad(key,
                    ArchGeometry.To3(a, bottom), ArchGeometry.To3(a, top),
                    ArchGeometry.To3(b, top), ArchGeometry.To3(b, bottom),
                    new Vector3(inward.x, 0, inward.y));
            }
        }

        // ------------------------------------------------------------------ structure

        static void BuildColumn(ArchMeshData mesh, ArchLevel level, ArchColumn c)
        {
            float y0 = level.elevation + c.baseOffset;
            float y1 = level.elevation + (c.height > 0 ? c.height : level.height);
            if (y1 <= y0) return;
            float r = c.size * 0.5f;
            if (!c.round)
            {
                mesh.Box(c.material, ArchGeometry.To3(c.position, (y0 + y1) * 0.5f),
                    Vector3.right * r, Vector3.up * ((y1 - y0) * 0.5f), Vector3.forward * r);
                return;
            }
            const int seg = 12;
            var cap = new List<Vector3>();
            for (int i = 0; i < seg; i++)
            {
                float a0 = i * Mathf.PI * 2 / seg, a1 = (i + 1) * Mathf.PI * 2 / seg;
                Vector2 p0 = c.position + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r;
                Vector2 p1 = c.position + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r;
                Vector2 mid = (p0 + p1) * 0.5f - c.position;
                mesh.Quad(c.material, ArchGeometry.To3(p0, y0), ArchGeometry.To3(p0, y1), ArchGeometry.To3(p1, y1),
                    ArchGeometry.To3(p1, y0), new Vector3(mid.x, 0, mid.y));
                cap.Add(ArchGeometry.To3(p0, y1));
            }
            mesh.Fan(c.material, cap, Vector3.up);
        }

        static void BuildStairs(ArchMeshData mesh, ArchLevel level, ArchStairs s)
        {
            int n = Mathf.Max(1, s.steps);
            Vector2 f = ArchGeometry.Forward(s.rotation), r = ArchGeometry.Right(s.rotation);
            Vector3 f3 = new Vector3(f.x, 0, f.y), r3 = new Vector3(r.x, 0, r.y);
            float tread = s.run / n, riser = s.rise / n, y0 = level.elevation + s.baseOffset;
            for (int i = 0; i < n; i++)
            {
                float h = (i + 1) * riser;
                Vector2 c = s.position + f * ((i + 0.5f) * tread);
                mesh.Box(s.material, ArchGeometry.To3(c, y0 + h * 0.5f), r3 * (s.width * 0.5f), Vector3.up * (h * 0.5f), f3 * (tread * 0.5f), false);
            }
        }

        // ------------------------------------------------------------------ roofs

        /// <summary>True if an attic under this roof has a wall along the footprint edge a-b (that wall closes the gable instead).</summary>
        static bool AtticWallAlong(ArchBuildingData data, ArchRoof roof, Vector3 a3, Vector3 b3)
        {
            Vector2 a = new Vector2(a3.x, a3.z), b = new Vector2(b3.x, b3.z);
            float len = Vector2.Distance(a, b);
            if (len < 0.1f) return false;
            Vector2 dir = (b - a) / len;
            foreach (var l in data.levels)
            {
                if (!l.attic || Mathf.Abs(l.elevation - roof.baseHeight) > 0.6f) continue;
                float covered = 0;
                foreach (var w in l.walls)
                {
                    float tol = w.thickness * 0.5f + roof.infillOutset + 0.05f;
                    if (Mathf.Abs(ArchGeometry.Cross(dir, w.a - a)) > tol || Mathf.Abs(ArchGeometry.Cross(dir, w.b - a)) > tol) continue;
                    float t0 = Mathf.Clamp(Vector2.Dot(w.a - a, dir), 0, len), t1 = Mathf.Clamp(Vector2.Dot(w.b - a, dir), 0, len);
                    covered += Mathf.Abs(t1 - t0);
                }
                if (covered >= len * 0.6f) return true;
            }
            return false;
        }

        static void BuildRoof(ArchMeshData mesh, ArchBuildingData data, ArchRoof roof)
        {
            Vector2 size = roof.size;
            float rot = roof.rotation;
            // A hip roof always runs its ridge along the longer side.
            if (roof.type == RoofType.Hip && size.x > size.y) { size = new Vector2(size.y, size.x); rot += 90f; }
            Vector2 rx = ArchGeometry.Right(rot), rz = ArchGeometry.Forward(rot);
            System.Func<float, float, float, Vector3> L = (x, y, z) => ArchGeometry.To3(roof.center + rx * x + rz * z, y);

            float hx = size.x * 0.5f, hz = size.y * 0.5f, o = roof.overhang;
            float ex = hx + o, ez = hz + o;
            float tan = Mathf.Tan(Mathf.Clamp(roof.pitch, 0, 80) * Mathf.Deg2Rad);
            float top = roof.baseHeight + roof.thickness;
            Vector3 centre = L(0, top, 0);

            switch (roof.type)
            {
                case RoofType.Flat:
                    Panel(mesh, roof, centre, new[] { L(-ex, top, -ez), L(-ex, top, ez), L(ex, top, ez), L(ex, top, -ez) }, 0b1111);
                    break;

                case RoofType.Shed:
                {
                    float lo = top - tan * o, hi = top + tan * (size.x + o);
                    Panel(mesh, roof, centre, new[] { L(-ex, lo, -ez), L(-ex, lo, ez), L(ex, hi, ez), L(ex, hi, -ez) }, 0b1111);
                    if (roof.infill)
                    {
                        float b = roof.baseHeight, peak = b + tan * size.x, iz = hz + roof.infillOutset, ix = hx + roof.infillOutset;
                        for (int s = -1; s <= 1; s += 2)
                            if (!AtticWallAlong(data, roof, L(-hx, 0, s * hz), L(hx, 0, s * hz)))
                                Infill(mesh, roof, new[] { L(-hx, b, s * iz), L(hx, b, s * iz), L(hx, peak, s * iz) }, L(0, 0, s) - L(0, 0, 0));
                        if (!AtticWallAlong(data, roof, L(hx, 0, -hz), L(hx, 0, hz)))
                            Infill(mesh, roof, new[] { L(ix, b, -hz), L(ix, b, hz), L(ix, peak, hz), L(ix, peak, -hz) }, L(1, 0, 0) - L(0, 0, 0));
                    }
                    break;
                }

                case RoofType.Gable:
                {
                    float eave = top - tan * o, ridge = top + tan * hx;
                    for (int s = -1; s <= 1; s += 2)
                        Panel(mesh, roof, centre, new[] { L(s * ex, eave, -ez), L(s * ex, eave, ez), L(0, ridge, ez), L(0, ridge, -ez) }, 0b1011);
                    if (roof.infill)
                    {
                        float b = roof.baseHeight, peak = b + tan * hx, iz = hz + roof.infillOutset;
                        for (int s = -1; s <= 1; s += 2)
                            if (!AtticWallAlong(data, roof, L(-hx, 0, s * hz), L(hx, 0, s * hz)))
                                Infill(mesh, roof, new[] { L(-hx - roof.infillOutset, b, s * iz), L(hx + roof.infillOutset, b, s * iz), L(0, peak + tan * roof.infillOutset, s * iz) }, L(0, 0, s) - L(0, 0, 0));
                    }
                    break;
                }

                case RoofType.Hip:
                {
                    float eave = top - tan * o, ridge = eave + tan * ex;
                    float r = Mathf.Max(0, ez - ex);
                    for (int s = -1; s <= 1; s += 2)
                    {
                        Panel(mesh, roof, centre, new[] { L(s * ex, eave, -ez), L(s * ex, eave, ez), L(0, ridge, r), L(0, ridge, -r) }, 0b0001);
                        Panel(mesh, roof, centre, new[] { L(-ex, eave, s * ez), L(ex, eave, s * ez), L(0, ridge, s * r) }, 0b001);
                    }
                    break;
                }
            }
        }

        // One roof plane: top surface, underside and fascia on the edges flagged in outerMask (bit i = edge i -> i+1).
        static void Panel(ArchMeshData mesh, ArchRoof roof, Vector3 roofCentre, Vector3[] pts, int outerMask)
        {
            Vector3 down = Vector3.down * roof.thickness;
            mesh.Fan(roof.material, pts, Vector3.up);
            var under = new Vector3[pts.Length];
            for (int i = 0; i < pts.Length; i++) under[i] = pts[i] + down;
            mesh.Fan(roof.soffitMaterial, under, Vector3.down);
            for (int i = 0; i < pts.Length; i++)
            {
                if ((outerMask & (1 << i)) == 0) continue;
                Vector3 a = pts[i], b = pts[(i + 1) % pts.Length];
                if ((a - b).sqrMagnitude < 1e-8f) continue;
                Vector3 outward = (a + b) * 0.5f - roofCentre; outward.y = 0;
                mesh.Quad(roof.soffitMaterial, a + down, a, b, b + down, outward);
            }
        }

        static void Infill(ArchMeshData mesh, ArchRoof roof, Vector3[] pts, Vector3 outward)
        {
            mesh.Fan(string.IsNullOrEmpty(roof.infillMaterial) ? ArchKeys.Exterior : roof.infillMaterial, pts, outward);
            mesh.Fan(ArchKeys.Interior, pts, -outward);
        }
    }
}
