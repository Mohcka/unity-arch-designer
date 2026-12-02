using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>
    /// Places guard railings (<see cref="ArchRailing"/>) round stair openings: for every flight, the room on the
    /// level it arrives at whose floor is open (the stair pit) gets a railing on each edge that is neither against a
    /// wall nor the edge you step off the flight at. The railing stands on the floor just outside the opening, and
    /// runs of edges that meet at a corner become one railing with a shared corner post.
    /// </summary>
    public static class ArchRailings
    {
        const float Inset = 0.05f; // from the opening edge onto the floor

        /// <summary>Replaces the stair-opening railings of every level. Returns how many railings were made.</summary>
        public static int RailStairOpenings(ArchBuildingData data, ArchStairKit kit, float height = 0.9f, float spacing = 0.25f)
        {
            foreach (var level in data.levels)
            {
                if (level.railings == null) level.railings = new List<ArchRailing>();
                level.railings.RemoveAll(r => r.id != null && r.id.StartsWith("stairpit"));
            }

            int made = 0;
            foreach (var low in data.levels)
                foreach (var s in low.stairs)
                {
                    float topY = low.elevation + s.baseOffset + s.rise;
                    Vector2 top = s.position + ArchGeometry.Forward(s.rotation) * s.run;
                    foreach (var up in data.levels)
                    {
                        if (Mathf.Abs(up.elevation - topY) > 0.15f) continue;
                        foreach (var room in up.rooms)
                        {
                            if (room.floor || room.outdoor || room.points.Count < 3) continue;
                            foreach (var line in Lines(up, room, top))
                            {
                                up.railings.Add(new ArchRailing
                                {
                                    id = "stairpit" + made, points = line, height = height, spacing = spacing, kit = kit,
                                });
                                made++;
                            }
                        }
                    }
                }
            return made;
        }

        enum Edge { Wall, Arrival, Rail }

        static bool OnWall(ArchLevel level, Vector2 p, out float half)
        {
            foreach (var w in level.walls)
                if (ArchGeometry.DistanceToSegment(p, w.a, w.b, out _) < w.thickness * 0.5f + 0.02f) { half = w.thickness * 0.5f; return true; }
            half = 0;
            return false;
        }

        static List<List<Vector2>> Lines(ArchLevel level, ArchRoom room, Vector2 arrival)
        {
            var p = room.points;
            int n = p.Count;
            float sign = ArchGeometry.SignedArea(p) > 0 ? 1 : -1;
            var kind = new Edge[n];
            var wallHalf = new float[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % n];
                kind[i] = Edge.Rail;
                if (ArchGeometry.DistanceToSegment(arrival, a, b, out _) < 0.2f) kind[i] = Edge.Arrival;
                // Against a wall: both ends and the middle lie on walls (a long edge may span two wall pieces).
                if (OnWall(level, a, out float ha) && OnWall(level, b, out float hb) && OnWall(level, (a + b) * 0.5f, out float hm))
                { kind[i] = Edge.Wall; wallHalf[i] = Mathf.Max(ha, Mathf.Max(hb, hm)); }
            }

            var lines = new List<List<Vector2>>();
            int start = System.Array.FindIndex(kind, k => k != Edge.Rail);
            if (start < 0) start = 0; // a free-standing opening: rail all round, starting anywhere
            List<Vector2> cur = null;
            for (int j = 1; j <= n; j++)
            {
                int i = (start + j) % n;
                if (kind[i] != Edge.Rail) { cur = null; continue; }
                Vector2 a = p[i], b = p[(i + 1) % n];
                Vector2 d = (b - a).normalized;
                Vector2 outward = new Vector2(d.y, -d.x) * sign;
                int prev = (i - 1 + n) % n, next = (i + 1) % n;
                // Each end: meets the next railing edge at the offset corner, stops at a wall face, or stops at the
                // arrival edge's corner.
                Vector2 a2 = a + outward * Inset, b2 = b + outward * Inset;
                if (kind[prev] == Edge.Rail) a2 -= d * Inset; else if (kind[prev] == Edge.Wall) a2 += d * wallHalf[prev];
                if (kind[next] == Edge.Rail) b2 += d * Inset; else if (kind[next] == Edge.Wall) b2 -= d * wallHalf[next];
                if (cur == null) { cur = new List<Vector2> { a2 }; lines.Add(cur); }
                cur.Add(b2);
            }
            return lines;
        }
    }
}
