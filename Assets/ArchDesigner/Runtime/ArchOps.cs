using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>
    /// Every edit the design tool, the CLI commands and agents make goes through these operations.
    /// They only touch data; call ArchBuilding.Rebuild() afterwards to regenerate meshes.
    /// </summary>
    public static class ArchOps
    {
        // ------------------------------------------------------------------ walls

        public static ArchWall AddWall(ArchBuilding b, int levelIndex, Vector2 p0, Vector2 p1, float thickness = 0.2f, float height = 0, float baseOffset = 0)
        {
            var level = b.GetLevel(levelIndex);
            var w = new ArchWall { id = b.NextId("w"), a = p0, b = p1, thickness = thickness, height = height, baseOffset = baseOffset };
            level.walls.Add(w);
            Normalize(b, level);
            return w;
        }

        /// <summary>
        /// Splits walls where another wall's end lands on them and removes duplicates, so every junction is a
        /// shared endpoint. Openings stay where they are in plan.
        /// </summary>
        public static void Normalize(ArchBuilding b, ArchLevel level)
        {
            var walls = level.walls;
            walls.RemoveAll(w => w.Length < 0.01f);
            int guard = 0;
            bool changed = true;
            while (changed && guard++ < 2000)
            {
                changed = false;
                for (int i = 0; i < walls.Count && !changed; i++)
                {
                    var w = walls[i];
                    float len = w.Length;
                    for (int j = 0; j < walls.Count && !changed; j++)
                    {
                        if (i == j) continue;
                        for (int e = 0; e < 2 && !changed; e++)
                        {
                            Vector2 p = e == 0 ? walls[j].a : walls[j].b;
                            float d = ArchGeometry.DistanceToSegment(p, w.a, w.b, out float t);
                            if (d > ArchGeometry.Eps || t * len < 0.01f || (1 - t) * len < 0.01f) continue;
                            Split(b, level, w, p);
                            changed = true;
                        }
                    }
                }
            }
            // Duplicates: keep the older wall, adopt the newer wall's openings.
            for (int i = 0; i < walls.Count; i++)
                for (int j = walls.Count - 1; j > i; j--)
                {
                    ArchWall x = walls[i], y = walls[j];
                    bool same = Near(x.a, y.a) && Near(x.b, y.b), flipped = Near(x.a, y.b) && Near(x.b, y.a);
                    if (!same && !flipped) continue;
                    foreach (var o in y.openings)
                    {
                        if (flipped) o.position = y.Length - o.position;
                        x.openings.Add(o);
                    }
                    walls.RemoveAt(j);
                }
        }

        static bool Near(Vector2 a, Vector2 b) => (a - b).sqrMagnitude < ArchGeometry.Eps * ArchGeometry.Eps * 4;

        static void Split(ArchBuilding b, ArchLevel level, ArchWall w, Vector2 p)
        {
            float s = Vector2.Distance(w.a, p);
            var tail = new ArchWall
            {
                id = b.NextId("w"), a = p, b = w.b, thickness = w.thickness, height = w.height, baseOffset = w.baseOffset,
                leftMaterial = w.leftMaterial, rightMaterial = w.rightMaterial
            };
            for (int i = w.openings.Count - 1; i >= 0; i--)
            {
                var o = w.openings[i];
                if (o.position < s) continue;
                o.position -= s;
                tail.openings.Add(o);
                w.openings.RemoveAt(i);
            }
            w.b = p;
            level.walls.Insert(level.walls.IndexOf(w) + 1, tail);
        }

        public static ArchWall FindWallNear(ArchLevel level, Vector2 p, float maxDistance, out float along)
        {
            ArchWall best = null; float bestD = maxDistance; along = 0;
            foreach (var w in level.walls)
            {
                float d = ArchGeometry.DistanceToSegment(p, w.a, w.b, out float t);
                if (d > bestD) continue;
                bestD = d; best = w; along = t * w.Length;
            }
            return best;
        }

        // ------------------------------------------------------------------ rooms

        public static ArchRoom AddRoom(ArchBuilding b, int levelIndex, string name, IList<Vector2> points, bool createWalls = true, float wallThickness = 0.2f)
        {
            var level = b.GetLevel(levelIndex);
            var room = new ArchRoom { id = b.NextId("r"), name = name, points = new List<Vector2>(points) };
            level.rooms.Add(room);
            if (createWalls)
            {
                for (int i = 0; i < points.Count; i++)
                    level.walls.Add(new ArchWall { id = b.NextId("w"), a = points[i], b = points[(i + 1) % points.Count], thickness = wallThickness });
                Normalize(b, level);
            }
            return room;
        }

        public static ArchRoom AddRoomRect(ArchBuilding b, int levelIndex, string name, float xMin, float zMin, float xMax, float zMax, bool createWalls = true, float wallThickness = 0.2f)
        {
            var pts = new[] { new Vector2(xMin, zMin), new Vector2(xMax, zMin), new Vector2(xMax, zMax), new Vector2(xMin, zMax) };
            return AddRoom(b, levelIndex, name, pts, createWalls, wallThickness);
        }

        // ------------------------------------------------------------------ openings

        public static ArchOpening AddOpening(ArchBuilding b, ArchWall wall, OpeningType type, float position, float width = 0, float height = 0, float sill = -1)
        {
            var o = new ArchOpening { id = b.NextId(type == OpeningType.Window ? "win" : "door"), type = type, position = position };
            bool window = type == OpeningType.Window;
            o.width = width > 0 ? width : (window ? 1.2f : 0.9f);
            o.height = height > 0 ? height : (window ? 1.2f : 2.05f);
            o.sill = sill >= 0 ? sill : (window ? 0.9f : 0f);
            // Keep clear of the walls joining at either end (they cover part of this wall's length).
            float c0 = 0, c1 = wall.Length;
            foreach (var l in b.data.levels)
                if (l.walls.Contains(wall)) { ArchGenerator.ClearSpan(l, wall, out c0, out c1); break; }
            float half = o.width * 0.5f + 0.05f;
            o.position = c1 - c0 <= 2 * half ? (c0 + c1) * 0.5f : Mathf.Clamp(position, c0 + half, c1 - half);
            wall.openings.Add(o);
            return o;
        }

        /// <summary>Adds an opening on the wall nearest to a plan point. Returns null if no wall is within maxDistance.</summary>
        public static ArchOpening AddOpeningAt(ArchBuilding b, int levelIndex, OpeningType type, Vector2 point, float width = 0, float height = 0, float sill = -1, float maxDistance = 0.6f)
        {
            var wall = FindWallNear(b.GetLevel(levelIndex), point, maxDistance, out float along);
            return wall == null ? null : AddOpening(b, wall, type, along, width, height, sill);
        }

        // ------------------------------------------------------------------ other elements

        public static ArchLevel AddLevel(ArchBuilding b, string name, float elevation, float height = 2.7f)
        {
            var l = new ArchLevel { id = b.NextId("L"), name = name, elevation = elevation, height = height };
            b.data.levels.Add(l);
            return l;
        }

        /// <summary>
        /// Adds a storey on top (0.3 slab gap, same height as the floor below) and lifts the roofs sitting on the old top.
        /// If the top level is an attic, the floor goes in under it and the attic and its roofs move up. Returns the new index.
        /// </summary>
        public static int AddFloor(ArchBuilding b, float height = 0)
        {
            var levels = b.data.levels;
            if (levels.Count == 0) { AddLevel(b, "Ground Floor", 0, height > 0 ? height : 2.7f); return 0; }
            var top = levels[levels.Count - 1];
            bool attic = top.attic;
            ArchLevel below = attic ? (levels.Count > 1 ? levels[levels.Count - 2] : null) : top;
            float h = height > 0 ? height : below != null ? below.height : 2.7f;
            float oldTop = below != null ? below.elevation + below.height : top.elevation;
            float lift = 0.3f + h;
            var l = new ArchLevel { id = b.NextId("L"), name = "Floor " + (attic ? levels.Count - 1 : levels.Count), elevation = oldTop + 0.3f, height = h };
            foreach (var r in b.data.roofs)
                if (attic ? r.baseHeight >= top.elevation - 0.05f : Mathf.Abs(r.baseHeight - oldTop) < 0.05f) r.baseHeight += lift;
            if (attic) { top.elevation += lift; levels.Insert(levels.Count - 1, l); return levels.Count - 2; }
            levels.Add(l);
            return levels.Count - 1;
        }

        /// <summary>
        /// Adds an attic on top of the highest floor, at the roof's base. Its walls are cut to the roof underside;
        /// <paramref name="ceilingHeight"/> is the flat ceiling height where the roof is higher.
        /// </summary>
        public static ArchLevel AddAttic(ArchBuilding b, float ceilingHeight = 2.4f)
        {
            var levels = b.data.levels;
            if (levels.Count > 0 && levels[levels.Count - 1].attic) return levels[levels.Count - 1];
            float e = 0;
            if (levels.Count > 0) { var top = levels[levels.Count - 1]; e = top.elevation + top.height; }
            var l = new ArchLevel { id = b.NextId("L"), name = "Attic", elevation = e, height = ceilingHeight, attic = true };
            levels.Add(l);
            return l;
        }

        public static ArchColumn AddColumn(ArchBuilding b, int levelIndex, Vector2 position, float size = 0.15f, float height = 0, float baseOffset = 0, bool round = false)
        {
            var c = new ArchColumn { id = b.NextId("col"), position = position, size = size, height = height, baseOffset = baseOffset, round = round };
            b.GetLevel(levelIndex).columns.Add(c);
            return c;
        }

        public static ArchStairs AddStairs(ArchBuilding b, int levelIndex, Vector2 position, float rotation, float width, int steps, float rise, float run, float baseOffset = 0)
        {
            var s = new ArchStairs { id = b.NextId("st"), position = position, rotation = rotation, width = width, steps = steps, rise = rise, run = run, baseOffset = baseOffset };
            b.GetLevel(levelIndex).stairs.Add(s);
            return s;
        }

        public static ArchRoof AddRoof(ArchBuilding b, RoofType type, Vector2 center, Vector2 size, float baseHeight, float pitch = 30, float overhang = 0.4f, float rotation = 0)
        {
            var r = new ArchRoof { id = b.NextId("roof"), type = type, center = center, size = size, baseHeight = baseHeight, pitch = pitch, overhang = overhang, rotation = rotation };
            b.data.roofs.Add(r);
            return r;
        }

        // ------------------------------------------------------------------ lookup / edit

        /// <summary>Finds any element by id. Returns the element (ArchLevel, ArchWall, ArchOpening, ArchRoom, ArchColumn, ArchStairs, ArchRoof) or null.</summary>
        public static object Find(ArchBuilding b, string id, out ArchLevel level, out ArchWall ownerWall)
        {
            level = null; ownerWall = null;
            foreach (var r in b.data.roofs) if (r.id == id) return r;
            foreach (var l in b.data.levels)
            {
                level = l;
                if (l.id == id) return l;
                foreach (var w in l.walls)
                {
                    if (w.id == id) return w;
                    foreach (var o in w.openings) if (o.id == id) { ownerWall = w; return o; }
                }
                foreach (var r in l.rooms) if (r.id == id) return r;
                foreach (var c in l.columns) if (c.id == id) return c;
                foreach (var s in l.stairs) if (s.id == id) return s;
            }
            level = null;
            return null;
        }

        public static bool Remove(ArchBuilding b, string id)
        {
            object o = Find(b, id, out var level, out var wall);
            switch (o)
            {
                case ArchRoof r: return b.data.roofs.Remove(r);
                case ArchLevel l: return b.data.levels.Remove(l);
                case ArchWall w: return level.walls.Remove(w);
                case ArchOpening op: return wall.openings.Remove(op);
                case ArchRoom rm: return level.rooms.Remove(rm);
                case ArchColumn c: return level.columns.Remove(c);
                case ArchStairs s: return level.stairs.Remove(s);
            }
            return false;
        }

        /// <summary>
        /// Assigns a palette key. slot: wall -> left | right | both; room -> floor | ceiling | walls;
        /// roof -> roof | soffit | infill; opening -> frame | fill; column / stairs -> any.
        /// </summary>
        public static bool SetMaterial(ArchBuilding b, string id, string slot, string key)
        {
            object o = Find(b, id, out _, out _);
            slot = (slot ?? "").ToLowerInvariant();
            switch (o)
            {
                case ArchWall w:
                    if (slot != "right") w.leftMaterial = key;
                    if (slot != "left") w.rightMaterial = key;
                    return true;
                case ArchRoom r:
                    if (slot == "ceiling") r.ceilingMaterial = key;
                    else if (slot == "walls" || slot == "wall") r.wallMaterial = key;
                    else r.floorMaterial = key;
                    return true;
                case ArchRoof rf:
                    if (slot == "soffit") rf.soffitMaterial = key;
                    else if (slot == "infill") rf.infillMaterial = key;
                    else rf.material = key;
                    return true;
                case ArchOpening op:
                    if (slot == "fill") op.fillMaterial = key; else op.frameMaterial = key;
                    return true;
                case ArchColumn c: c.material = key; return true;
                case ArchStairs s: s.material = key; return true;
            }
            return false;
        }

        /// <summary>Moves a plan point and everything welded to it (wall ends, room corners).</summary>
        public static void MovePoint(ArchLevel level, Vector2 from, Vector2 to)
        {
            foreach (var w in level.walls)
            {
                float oldLen = w.Length;
                if (Near(w.a, from))
                {
                    w.a = to;
                    foreach (var o in w.openings) o.position += w.Length - oldLen; // keep openings anchored to the fixed end
                }
                else if (Near(w.b, from)) w.b = to;
            }
            foreach (var r in level.rooms)
                for (int i = 0; i < r.points.Count; i++)
                    if (Near(r.points[i], from)) r.points[i] = to;
        }

        static bool OnRoomEdge(ArchRoom r, Vector2 a, Vector2 b)
        {
            for (int i = 0; i < r.points.Count; i++)
            {
                Vector2 p = r.points[i], q = r.points[(i + 1) % r.points.Count];
                if (ArchGeometry.DistanceToSegment(a, p, q, out _) < 0.02f && ArchGeometry.DistanceToSegment(b, p, q, out _) < 0.02f) return true;
            }
            return false;
        }

        /// <summary>
        /// Moves corners of an outdoor room (porch, patio, deck) without touching the house: only the room's own
        /// corners move, plus walls lying on its edges that no indoor room uses (railings, low walls).
        /// </summary>
        public static void MoveOutdoorRoomPoints(ArchLevel level, ArchRoom room, IList<int> corners, Vector2 delta)
        {
            var from = new List<Vector2>();
            foreach (int i in corners) from.Add(room.points[i]);
            var own = new List<ArchWall>();
            foreach (var w in level.walls)
            {
                if (!OnRoomEdge(room, w.a, w.b)) continue;
                bool indoor = false;
                foreach (var r in level.rooms) if (r != room && !r.outdoor && r.points.Count >= 3 && OnRoomEdge(r, w.a, w.b)) { indoor = true; break; }
                if (!indoor) own.Add(w);
            }
            foreach (var w in own)
            {
                float oldLen = w.Length;
                bool ma = false, mb = false;
                foreach (var f in from) { ma |= Near(w.a, f); mb |= Near(w.b, f); }
                if (ma) w.a += delta;
                if (mb) w.b += delta;
                if (ma && !mb) foreach (var o in w.openings) o.position += w.Length - oldLen;
            }
            foreach (int i in corners) room.points[i] += delta;
        }

        /// <summary>True if p is part of the house: a corner of an indoor room, or an end of a wall on an indoor room's edge.</summary>
        public static bool IsHousePoint(ArchLevel level, Vector2 p)
        {
            foreach (var r in level.rooms)
                if (!r.outdoor) foreach (var q in r.points) if (Near(q, p)) return true;
            foreach (var w in level.walls)
            {
                if (!Near(w.a, p) && !Near(w.b, p)) continue;
                foreach (var r in level.rooms) if (!r.outdoor && r.points.Count >= 3 && OnRoomEdge(r, w.a, w.b)) return true;
            }
            return false;
        }

        /// <summary>
        /// A point selection that only edits outdoor rooms: every point is an outdoor-room corner and at least one
        /// of them is not part of the house. Shared corners then move only the outdoor room's corner, not the house.
        /// </summary>
        public static bool IsOutdoorOnlySelection(ArchLevel level, IList<Vector2> points)
        {
            bool exclusive = false;
            foreach (var p in points)
            {
                bool onOutdoor = false;
                foreach (var r in level.rooms)
                    if (r.outdoor) foreach (var q in r.points) if (Near(q, p)) { onOutdoor = true; break; }
                if (!onOutdoor) return false;
                if (!IsHousePoint(level, p)) exclusive = true;
            }
            return exclusive;
        }

        /// <summary>Moves the selected corners of every outdoor room (and their own walls) without touching the house.</summary>
        public static void MoveOutdoorPoints(ArchLevel level, IList<Vector2> points, Vector2 delta)
        {
            foreach (var r in level.rooms)
            {
                if (!r.outdoor) continue;
                var idx = new List<int>();
                for (int i = 0; i < r.points.Count; i++)
                    foreach (var p in points) if (Near(r.points[i], p)) { idx.Add(i); break; }
                if (idx.Count > 0) MoveOutdoorRoomPoints(level, r, idx, delta);
            }
        }

        /// <summary>Moves several plan points by the same delta in one pass (wall ends and room corners welded to them follow).</summary>
        public static void MovePoints(ArchLevel level, IList<Vector2> points, Vector2 delta)
        {
            System.Func<Vector2, bool> hit = p =>
            {
                for (int i = 0; i < points.Count; i++) if (Near(p, points[i])) return true;
                return false;
            };
            foreach (var w in level.walls)
            {
                float oldLen = w.Length;
                bool ma = hit(w.a), mb = hit(w.b);
                if (ma) w.a += delta;
                if (mb) w.b += delta;
                if (ma && !mb)
                    foreach (var o in w.openings) o.position += w.Length - oldLen;
            }
            foreach (var r in level.rooms)
                for (int i = 0; i < r.points.Count; i++)
                    if (hit(r.points[i])) r.points[i] += delta;
        }

        /// <summary>Every distinct wall end / room corner on a level.</summary>
        public static List<Vector2> DistinctPoints(ArchLevel level)
        {
            var list = new List<Vector2>();
            System.Action<Vector2> add = p =>
            {
                for (int i = 0; i < list.Count; i++) if (Near(list[i], p)) return;
                list.Add(p);
            };
            foreach (var w in level.walls) { add(w.a); add(w.b); }
            foreach (var r in level.rooms) foreach (var p in r.points) add(p);
            return list;
        }

        static float RoundTo(float v, float grid) => Mathf.Round(v / grid) * grid;
        static Vector2 RoundTo(Vector2 v, float grid) => new Vector2(RoundTo(v.x, grid), RoundTo(v.y, grid));

        /// <summary>
        /// Snaps every wall end and room corner (and axis-aligned roof footprints) to a grid in building space.
        /// Openings keep their place in plan. Returns how many points moved.
        /// </summary>
        public static int SnapToGrid(ArchBuilding b, float grid = 1f)
        {
            if (grid <= 0) return 0;
            int moved = 0;
            foreach (var level in b.data.levels)
            {
                foreach (var w in level.walls)
                {
                    Vector2 a = RoundTo(w.a, grid), c = RoundTo(w.b, grid);
                    if (!Near(a, w.a) || !Near(c, w.b)) moved++;
                    Vector2 dir = w.Dir, oldA = w.a;
                    w.a = a; w.b = c;
                    foreach (var o in w.openings)
                        o.position = Mathf.Clamp(Vector2.Dot(oldA + dir * o.position - w.a, w.Dir), 0, w.Length);
                }
                foreach (var r in level.rooms)
                    for (int i = 0; i < r.points.Count; i++) r.points[i] = RoundTo(r.points[i], grid);
                Normalize(b, level);
            }
            foreach (var roof in b.data.roofs)
            {
                float rot = Mathf.Repeat(roof.rotation, 180f);
                bool straight = rot < 0.5f || rot > 179.5f, turned = Mathf.Abs(rot - 90f) < 0.5f;
                if (!straight && !turned) continue;
                Vector2 half = (turned ? new Vector2(roof.size.y, roof.size.x) : roof.size) * 0.5f;
                Vector2 min = RoundTo(roof.center - half, grid), max = RoundTo(roof.center + half, grid);
                roof.center = (min + max) * 0.5f;
                Vector2 size = max - min;
                roof.size = turned ? new Vector2(size.y, size.x) : size;
            }
            return moved;
        }

        /// <summary>Lists wall ends that are not on the grid (empty = everything is aligned).</summary>
        public static List<string> OffGrid(ArchBuilding b, float grid = 1f)
        {
            var off = new List<string>();
            foreach (var level in b.data.levels)
                foreach (var w in level.walls)
                    if (!Near(w.a, RoundTo(w.a, grid)) || !Near(w.b, RoundTo(w.b, grid)))
                        off.Add(w.id + " " + V(w.a) + " -> " + V(w.b));
            return off;
        }

        // ------------------------------------------------------------------ description

        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static string V(Vector2 v) => "(" + F(v.x) + ", " + F(v.y) + ")";

        /// <summary>Compact human / agent readable listing of the building with all ids.</summary>
        public static string Describe(ArchBuilding b)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Building \"" + b.name + "\"  (plan coordinates are local X,Z in metres)");
            sb.Append("Palette keys:");
            foreach (var s in b.palette) sb.Append(" " + s.key);
            sb.AppendLine();
            for (int li = 0; li < b.data.levels.Count; li++)
            {
                var l = b.data.levels[li];
                sb.AppendLine("Level " + li + " [" + l.id + "] \"" + l.name + "\" elevation " + F(l.elevation) + " height " + F(l.height));
                foreach (var r in l.rooms)
                {
                    sb.Append("  room [" + r.id + "] \"" + r.name + "\" area " + F(Mathf.Abs(ArchGeometry.SignedArea(r.points))) + "m2" + (r.outdoor ? " outdoor" : "") + " pts");
                    foreach (var p in r.points) sb.Append(" " + V(p));
                    sb.AppendLine();
                }
                foreach (var w in l.walls)
                {
                    sb.AppendLine("  wall [" + w.id + "] " + V(w.a) + " -> " + V(w.b) + " len " + F(w.Length) + " thick " + F(w.thickness)
                        + " left=" + ArchGenerator.SideMaterial(l, w, 1) + " right=" + ArchGenerator.SideMaterial(l, w, -1));
                    foreach (var o in w.openings)
                        sb.AppendLine("    " + o.type.ToString().ToLowerInvariant() + " [" + o.id + "] at " + F(o.position) + " w " + F(o.width) + " h " + F(o.height) + " sill " + F(o.sill));
                }
                foreach (var c in l.columns) sb.AppendLine("  column [" + c.id + "] " + V(c.position) + " size " + F(c.size));
                foreach (var s in l.stairs) sb.AppendLine("  stairs [" + s.id + "] " + V(s.position) + " rot " + F(s.rotation) + " steps " + s.steps);
            }
            foreach (var r in b.data.roofs)
                sb.AppendLine("Roof [" + r.id + "] " + r.type + " centre " + V(r.center) + " size " + V(r.size) + " rot " + F(r.rotation) + " base " + F(r.baseHeight) + " pitch " + F(r.pitch));
            return sb.ToString();
        }
    }
}
