using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ArchDesigner.Editor
{
    /// <summary>
    /// "Build mode": takes over the Scene view with a plan grid, a tool palette and view toggles
    /// (roof / ceilings / cutaway walls / current floor) so designing feels like a building game.
    /// </summary>
    [InitializeOnLoad]
    public static class ArchDesignMode
    {
        public enum Tool { Select, Wall, Room, Door, Window, Column, Stairs, Roof, Paint, Erase }

        public static ArchBuilding Target { get; private set; }
        public static bool Active { get; private set; }

        static Tool tool = Tool.Select;
        static int levelIndex;
        static float snap = 1f;   // Unity's default 1-unit grid
        // Lives on an undo-recorded object (see ArchEdit.Mutate) so undo/redo restores it with the geometry.
        static List<Vector2> selPoints => ArchSelectionState.Instance.points;
        static bool marquee; static Vector2 marqueeStart, marqueeEnd;
        static bool showRoof = true, showCeilings, cutaway;
        static string selectedId;
        static string paintKey = ArchKeys.Interior;
        static RoofType roofType = RoofType.Gable;
        static float wallThickness = 0.2f;
        static bool outdoorRoom;

        static bool chain; static Vector2 chainPoint;
        static bool dragging; static Vector2 dragStart;
        static Vector2 mouse; static bool mouseValid;

        const float CutawayHeight = 0.9f;

        static ArchDesignMode()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Exit;
            EditorApplication.playModeStateChanged += _ => Exit();
        }

        static ArchLevel Level => Target.GetLevel(levelIndex);

        /// <summary>The Roof level sits above the top floor (index == levels.Count). Only roofs are edited there.</summary>
        static bool OnRoof => Target != null && levelIndex >= Target.data.levels.Count;
        static ArchLevel TopLevel => Target.data.levels[Target.data.levels.Count - 1];
        /// <summary>Height of the editing plane: the current floor, or the top of the top floor on the Roof level.</summary>
        static float PlaneElevation => OnRoof ? LevelTop(TopLevel) : Level.elevation;

        /// <summary>Where a roof over this level sits: the top of a normal floor, or the floor of an attic (the roof is its ceiling).</summary>
        static float LevelTop(ArchLevel l) => l.attic ? l.elevation : l.elevation + l.height;

        static bool ToolAllowed(Tool t) => OnRoof
            ? t == Tool.Select || t == Tool.Roof || t == Tool.Paint || t == Tool.Erase
            : t != Tool.Roof;

        // ------------------------------------------------------------------ lifecycle

        public static void Enter(ArchBuilding b)
        {
            if (b == null) return;
            if (Active) Exit();
            Target = b; Active = true;
            levelIndex = Mathf.Clamp(levelIndex, 0, Mathf.Max(0, b.data.levels.Count - 1));
            selectedId = null; chain = false; dragging = false; marquee = false; selPoints.Clear();
            showRoof = false; showCeilings = false; cutaway = false;
            Tools.hidden = true;
            SceneView.duringSceneGui += OnScene;
            ApplyView(true);
            var sv = SceneView.lastActiveSceneView;
            if (sv != null)
            {
                Bounds bounds = PlanBounds();
                sv.LookAt(b.transform.TransformPoint(bounds.center), Quaternion.Euler(55, b.transform.eulerAngles.y, 0), Mathf.Max(8, bounds.extents.magnitude * 1.4f), false);
                sv.Repaint();
            }
        }

        public static void Exit()
        {
            if (!Active) return;
            SceneView.duringSceneGui -= OnScene;
            Tools.hidden = false;
            Active = false;
            if (Target != null)
            {
                showRoof = true; showCeilings = true; cutaway = false; levelIndex = int.MaxValue;
                ApplyView(true);
                levelIndex = 0;
            }
            Target = null;
            SceneView.RepaintAll();
        }

        public static void AfterRebuild(ArchBuilding b)
        {
            if (Active && b == Target) ApplyView(false);
        }

        static Bounds PlanBounds()
        {
            var bounds = new Bounds(Vector3.zero, Vector3.zero);
            bool any = false;
            foreach (var l in Target.data.levels)
            {
                foreach (var w in l.walls)
                {
                    foreach (var p in new[] { w.a, w.b })
                    {
                        var v = new Vector3(p.x, l.elevation, p.y);
                        if (!any) { bounds = new Bounds(v, Vector3.zero); any = true; } else bounds.Encapsulate(v);
                    }
                }
                foreach (var r in l.rooms)
                    foreach (var p in r.points)
                    {
                        var v = new Vector3(p.x, l.elevation, p.y);
                        if (!any) { bounds = new Bounds(v, Vector3.zero); any = true; } else bounds.Encapsulate(v);
                    }
            }
            return bounds;
        }

        // Hides roof / ceilings / upper floors and applies the cutaway wall height.
        static void ApplyView(bool allowRebuild)
        {
            if (Target == null) return;
            float clamp = cutaway ? CutawayHeight : 0;
            if (allowRebuild && !Mathf.Approximately(Target.previewWallClamp, clamp))
            {
                Target.previewWallClamp = clamp;
                Target.Rebuild();
            }
            foreach (Transform child in Target.GeneratedRoot)
            {
                var r = child.GetComponent<Renderer>();
                if (r == null || !ArchBuilding.ParsePartName(child.name, out int lvl, out var cat)) continue;
                bool visible = true;
                if (lvl < 0) visible = showRoof || OnRoof;
                else if (lvl > levelIndex) visible = false;
                else if (cat == ArchCategory.Ceilings) visible = showCeilings && (lvl < levelIndex || showRoof || showCeilings);
                r.enabled = visible;
            }
        }

        // ------------------------------------------------------------------ scene gui

        static void OnScene(SceneView sv)
        {
            if (Target == null) { Exit(); return; }
            Event e = Event.current;
            int id = GUIUtility.GetControlID("ArchDesignMode".GetHashCode(), FocusType.Passive);

            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(id);

            mouseValid = MousePlan(e, out Vector2 raw);
            if (mouseValid) mouse = Snap(raw, e);

            using (new Handles.DrawingScope(Target.transform.localToWorldMatrix))
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                DrawPlan();
                if (tool == Tool.Select) SelectionHandles();
                if (mouseValid) DrawPreview(raw);
            }

            if (marquee)
            {
                Handles.BeginGUI();
                Rect mr = MarqueeRect();
                EditorGUI.DrawRect(mr, new Color(0.3f, 0.7f, 1f, 0.15f));
                Handles.color = new Color(0.3f, 0.7f, 1f, 0.9f);
                Handles.DrawSolidRectangleWithOutline(mr, Color.clear, new Color(0.3f, 0.7f, 1f, 0.9f));
                Handles.EndGUI();
            }

            if (e.type == EventType.KeyDown) Keys(e);
            if (marquee) MarqueeEvents(e, raw);
            else if (mouseValid && !e.alt) Mouse(e, id, raw);
            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag) sv.Repaint();
        }

        static bool MousePlan(Event e, out Vector2 p)
        {
            p = default;
            var t = Target.transform;
            var plane = new Plane(t.up, t.TransformPoint(0, PlaneElevation, 0));
            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            if (!plane.Raycast(ray, out float d)) return false;
            Vector3 local = t.InverseTransformPoint(ray.GetPoint(d));
            p = new Vector2(local.x, local.z);
            return true;
        }

        static Vector2 Snap(Vector2 p, Event e = null)
        {
            if (e != null && e.control) return p;
            float best = Mathf.Max(0.15f, snap * 0.6f);
            Vector2 result = p; bool found = false;
            foreach (var w in Level.walls)
                foreach (var q in new[] { w.a, w.b })
                {
                    float d = Vector2.Distance(p, q);
                    if (d < best) { best = d; result = q; found = true; }
                }
            if (found || snap <= 0) return result;
            return new Vector2(Mathf.Round(p.x / snap) * snap, Mathf.Round(p.y / snap) * snap);
        }

        static Vector3 Y(Vector2 p, float lift = 0.03f) => new Vector3(p.x, PlaneElevation + lift, p.y);

        // ------------------------------------------------------------------ input

        static void Keys(Event e)
        {
            if (e.keyCode == KeyCode.Escape)
            {
                if (chain || dragging || marquee) { chain = false; dragging = false; marquee = false; GUIUtility.hotControl = 0; }
                else if (selPoints.Count > 0) selPoints.Clear();
                else if (selectedId != null) selectedId = null;
                else tool = Tool.Select;
                e.Use();
            }
            else if ((e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) && selectedId != null && GUIUtility.keyboardControl == 0)
            {
                string idToRemove = selectedId; selectedId = null;
                ArchEdit.Mutate(Target, "Delete Element", () => ArchOps.Remove(Target, idToRemove));
                e.Use();
            }
            else if (e.keyCode == KeyCode.PageUp) { SetLevel(levelIndex + 1); e.Use(); }
            else if (e.keyCode == KeyCode.PageDown) { SetLevel(levelIndex - 1); e.Use(); }
        }

        static void SetLevel(int i)
        {
            levelIndex = Mathf.Clamp(i, 0, Target.data.levels.Count);   // Count = Roof level
            if (!ToolAllowed(tool)) tool = OnRoof ? Tool.Roof : Tool.Select;
            dragging = false; marquee = false;
            selectedId = null; chain = false; selPoints.Clear();
            ApplyView(false);
        }

        // ---- point selection (Select tool): click, shift-click, or drag a box over wall ends / room corners

        static Rect MarqueeRect()
        {
            Vector2 min = Vector2.Min(marqueeStart, marqueeEnd), max = Vector2.Max(marqueeStart, marqueeEnd);
            return new Rect(min, max - min);
        }

        static Vector2 GuiPoint(Vector2 planPoint) => HandleUtility.WorldToGUIPoint(Target.transform.TransformPoint(Y(planPoint)));

        static int IndexOfSelected(Vector2 p)
        {
            for (int i = 0; i < selPoints.Count; i++) if ((selPoints[i] - p).sqrMagnitude < 1e-5f) return i;
            return -1;
        }

        /// <summary>The door / window whose outline (on either wall face) is under a GUI point; the nearest one wins.</summary>
        static ArchOpening PickOpening(Vector2 gui)
        {
            if (OnRoof || Target == null) return null;
            var level = Level; var t = Target.transform;
            Vector3 eye = HandleUtility.GUIPointToWorldRay(gui).origin;
            ArchOpening best = null; float bestD = float.MaxValue;
            var quad = new List<Vector2>(4);
            foreach (var w in level.walls)
                foreach (var o in w.openings)
                {
                    Vector2 dir = w.Dir, m = w.a + dir * o.position, h = dir * (o.width * 0.5f);
                    float y0 = level.elevation + o.sill, y1 = y0 + o.height;
                    for (int side = -1; side <= 1; side++)
                    {
                        Vector2 off = w.Perp * (side * w.thickness * 0.5f);
                        quad.Clear();
                        quad.Add(HandleUtility.WorldToGUIPoint(t.TransformPoint(ArchGeometry.To3(m - h + off, y0))));
                        quad.Add(HandleUtility.WorldToGUIPoint(t.TransformPoint(ArchGeometry.To3(m + h + off, y0))));
                        quad.Add(HandleUtility.WorldToGUIPoint(t.TransformPoint(ArchGeometry.To3(m + h + off, y1))));
                        quad.Add(HandleUtility.WorldToGUIPoint(t.TransformPoint(ArchGeometry.To3(m - h + off, y1))));
                        if (!ArchGeometry.PointInPolygon(gui, quad)) continue;
                        float d = (t.TransformPoint(ArchGeometry.To3(m, (y0 + y1) * 0.5f)) - eye).sqrMagnitude;
                        if (d < bestD) { bestD = d; best = o; }
                        break;
                    }
                }
            return best;
        }

        static void MarqueeEvents(Event e, Vector2 raw)
        {
            if (e.type == EventType.MouseDrag) { marqueeEnd = e.mousePosition; e.Use(); return; }
            if (e.rawType != EventType.MouseUp) return;
            marquee = false; GUIUtility.hotControl = 0;
            bool add = e.shift;
            if (e.type == EventType.MouseUp) e.Use();

            if ((marqueeEnd - marqueeStart).magnitude < 5f)
            {
                // Plain click: a point if one is under the cursor, otherwise an element.
                Vector2 best = default; float bestD = 12f; bool found = false;
                foreach (var p in OnRoof ? new List<Vector2>() : ArchOps.DistinctPoints(Level))
                {
                    float d = Vector2.Distance(GuiPoint(p), marqueeStart);
                    if (d < bestD) { bestD = d; best = p; found = true; }
                }
                ArchOpening clickedOpening = found ? null : PickOpening(marqueeStart);
                if (clickedOpening != null)
                {
                    selPoints.Clear();
                    selectedId = clickedOpening.id;
                }
                else if (found)
                {
                    selectedId = null;
                    int i = IndexOfSelected(best);
                    if (!add) { selPoints.Clear(); selPoints.Add(best); }
                    else if (i >= 0) selPoints.RemoveAt(i);
                    else selPoints.Add(best);
                }
                else
                {
                    if (!add) selPoints.Clear();
                    selectedId = mouseValid ? Pick(raw) : null;
                }
                return;
            }

            Rect r = MarqueeRect();
            if (!add) selPoints.Clear();
            selectedId = null;
            if (!OnRoof)
                foreach (var p in ArchOps.DistinctPoints(Level))
                    if (r.Contains(GuiPoint(p)) && IndexOfSelected(p) < 0) selPoints.Add(p);
        }

        static void Mouse(Event e, int id, Vector2 raw)
        {
            if (!ToolAllowed(tool)) return;
            bool down = e.type == EventType.MouseDown && e.button == 0 && HandleUtility.nearestControl == id;
            bool dragTool = tool == Tool.Room || tool == Tool.Roof || tool == Tool.Stairs;

            if (tool == Tool.Select)
            {
                if (down) { marquee = true; marqueeStart = marqueeEnd = e.mousePosition; GUIUtility.hotControl = id; e.Use(); }
                return;
            }

            if (e.type == EventType.MouseDown && e.button == 1 && chain) { chain = false; e.Use(); return; }

            if (dragTool)
            {
                if (down) { dragging = true; dragStart = mouse; GUIUtility.hotControl = id; e.Use(); }
                else if (dragging && e.type == EventType.MouseDrag) e.Use();
                else if (dragging && e.type == EventType.MouseUp)
                {
                    dragging = false; GUIUtility.hotControl = 0; e.Use();
                    CommitDrag(dragStart, mouse);
                }
                return;
            }
            if (!down) return;
            e.Use();
            var b = Target; int li = levelIndex;
            switch (tool)
            {
                case Tool.Erase:
                {
                    string hit = Pick(raw);
                    if (hit != null) ArchEdit.Mutate(b, "Erase", () => ArchOps.Remove(b, hit));
                    break;
                }
                case Tool.Wall:
                    if (!chain) { chain = true; chainPoint = mouse; }
                    else if (Vector2.Distance(chainPoint, mouse) > 0.05f)
                    {
                        Vector2 a = chainPoint, c = mouse;
                        ArchEdit.Mutate(b, "Add Wall", () => ArchOps.AddWall(b, li, a, c, wallThickness));
                        chainPoint = mouse;
                    }
                    break;
                case Tool.Door:
                case Tool.Window:
                {
                    var type = tool == Tool.Door ? OpeningType.Door : OpeningType.Window;
                    var wall = ArchOps.FindWallNear(Level, raw, 0.6f, out float along);
                    if (wall == null) break;
                    float width = DefaultOpeningWidth(tool);
                    float pos = OpeningPos(wall, along, width, e.control);
                    if (!OpeningFits(wall, null, pos, width)) break;
                    ArchOpening made = null;
                    ArchEdit.Mutate(b, "Add " + type, () => made = ArchOps.AddOpening(b, wall, type, pos));
                    selectedId = made?.id;
                    break;
                }
                case Tool.Column:
                {
                    Vector2 p = mouse;
                    ArchEdit.Mutate(b, "Add Column", () => ArchOps.AddColumn(b, li, p));
                    break;
                }
                case Tool.Paint:
                    Paint(raw, e.shift);
                    break;
            }
        }

        static void CommitDrag(Vector2 a, Vector2 c)
        {
            var b = Target; int li = levelIndex;
            Vector2 min = Vector2.Min(a, c), max = Vector2.Max(a, c), size = max - min;
            if (tool == Tool.Room && size.x > 0.3f && size.y > 0.3f)
            {
                bool outdoor = outdoorRoom; float thick = wallThickness;
                ArchRoom room = null;
                ArchEdit.Mutate(b, "Add Room", () =>
                {
                    room = ArchOps.AddRoomRect(b, li, outdoor ? "Porch" : "Room", min.x, min.y, max.x, max.y, !outdoor, thick);
                    if (outdoor) { room.outdoor = true; room.ceiling = false; room.slabThickness = Mathf.Max(0.1f, Level.elevation); room.floorMaterial = ArchKeys.Foundation; }
                });
                selectedId = room.id;
            }
            else if (tool == Tool.Roof && size.x > 0.5f && size.y > 0.5f)
            {
                var type = roofType; float top = RoofBaseFor((min + max) * 0.5f);
                ArchRoof roof = null;
                ArchEdit.Mutate(b, "Add Roof", () => roof = ArchOps.AddRoof(b, type, (min + max) * 0.5f, size, top));
                selectedId = roof.id;
            }
            else if (tool == Tool.Stairs && Vector2.Distance(a, c) > 0.3f)
            {
                Vector2 d = c - a;
                float rot = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg, rise = Level.height;
                int steps = Mathf.Max(1, Mathf.RoundToInt(rise / 0.18f));
                ArchStairs s = null;
                ArchEdit.Mutate(b, "Add Stairs", () => s = ArchOps.AddStairs(b, li, a, rot, 1.2f, steps, rise, d.magnitude));
                selectedId = s.id;
            }
        }

        /// <summary>Top of the highest floor that has a room under <paramref name="p"/> (so a garage roof sits on the garage).</summary>
        static float RoofBaseFor(Vector2 p)
        {
            for (int i = Target.data.levels.Count - 1; i >= 0; i--)
            {
                var l = Target.data.levels[i];
                if (ArchGenerator.FindRoom(l, p, true) != null) return LevelTop(l);
            }
            return LevelTop(TopLevel);
        }

        static ArchRoof RoofAt(Vector2 p)
        {
            ArchRoof best = null; float bestArea = float.MaxValue;
            foreach (var r in Target.data.roofs)
            {
                if (!InRoof(r, p, r.overhang)) continue;
                float a = r.size.x * r.size.y;
                if (a < bestArea) { bestArea = a; best = r; }   // smallest wins, so nested / overlapping roofs stay reachable
            }
            return best;
        }

        static void Paint(Vector2 p, bool ceiling)
        {
            if (OnRoof)
            {
                var hit = RoofAt(p); string k = paintKey;
                if (hit != null) ArchEdit.Mutate(Target, "Paint Roof", () => hit.material = k);
                return;
            }
            var b = Target; var level = Level; string key = paintKey;
            var wall = ArchOps.FindWallNear(level, p, 0.35f, out float along);
            if (wall != null)
            {
                Vector2 closest = wall.a + wall.Dir * along;
                bool left = Vector2.Dot(p - closest, wall.Perp) >= 0;
                ArchEdit.Mutate(b, "Paint Wall", () => { if (left) wall.leftMaterial = key; else wall.rightMaterial = key; });
                return;
            }
            var room = ArchGenerator.FindRoom(level, p, true);
            if (room != null)
            {
                ArchEdit.Mutate(b, "Paint Room", () => { if (ceiling) room.ceilingMaterial = key; else room.floorMaterial = key; });
                return;
            }
        }

        static bool InRoof(ArchRoof r, Vector2 p, float grow = 0)
        {
            Vector2 rel = p - r.center;
            return Mathf.Abs(Vector2.Dot(rel, ArchGeometry.Right(r.rotation))) < r.size.x * 0.5f + grow
                && Mathf.Abs(Vector2.Dot(rel, ArchGeometry.Forward(r.rotation))) < r.size.y * 0.5f + grow;
        }

        static string Pick(Vector2 p)
        {
            if (OnRoof) return RoofAt(p)?.id;
            var level = Level;
            var w = ArchOps.FindWallNear(level, p, 0.3f, out float along);

            if (w != null)
            {
                foreach (var o in w.openings)
                    if (Mathf.Abs(along - o.position) <= o.width * 0.5f) return o.id;
                return w.id;
            }
            foreach (var c in level.columns)
                if (Vector2.Distance(c.position, p) < Mathf.Max(c.size, 0.3f)) return c.id;
            foreach (var s in level.stairs)
            {
                Vector2 rel = p - s.position;
                float z = Vector2.Dot(rel, ArchGeometry.Forward(s.rotation)), x = Vector2.Dot(rel, ArchGeometry.Right(s.rotation));
                if (z >= 0 && z <= s.run && Mathf.Abs(x) <= s.width * 0.5f) return s.id;
            }
            return ArchGenerator.FindRoom(level, p, true)?.id;
        }

        // ------------------------------------------------------------------ drawing

        static void DrawPlan()
        {
            var level = Level;
            Bounds bb = PlanBounds();
            float ext = Mathf.Max(12, Mathf.Max(bb.extents.x, bb.extents.z) + 8);
            Vector2 c = new Vector2(Mathf.Round(bb.center.x), Mathf.Round(bb.center.z));
            Handles.color = new Color(1, 1, 1, 0.10f);
            for (float g = -ext; g <= ext; g += 1f)
            {
                Handles.DrawLine(Y(c + new Vector2(g, -ext), 0.01f), Y(c + new Vector2(g, ext), 0.01f));
                Handles.DrawLine(Y(c + new Vector2(-ext, g), 0.01f), Y(c + new Vector2(ext, g), 0.01f));
            }

            if (OnRoof) { DrawRoofLevel(); return; }

            foreach (var room in level.rooms)
            {
                if (room.points.Count < 3) continue;
                bool sel = room.id == selectedId;
                if (sel)
                {
                    Handles.color = new Color(1f, 0.8f, 0.2f, 1);
                    for (int i = 0; i < room.points.Count; i++)
                        Handles.DrawAAPolyLine(4, Y(room.points[i]), Y(room.points[(i + 1) % room.points.Count]));
                }
                Handles.Label(Y(ArchGeometry.Centroid(room.points)),
                    room.name + "\n" + Mathf.Abs(ArchGeometry.SignedArea(room.points)).ToString("0.0") + " m²", EditorStyles.whiteBoldLabel);
            }
            foreach (var w in level.walls)
            {
                bool sel = w.id == selectedId;
                Handles.color = sel ? new Color(1f, 0.8f, 0.2f) : new Color(1, 1, 1, 0.75f);
                Handles.DrawAAPolyLine(sel ? 5 : 2.5f, Y(w.a), Y(w.b));
                foreach (var o in w.openings)
                {
                    Vector2 m = w.a + w.Dir * o.position, h = w.Dir * (o.width * 0.5f);
                    Handles.color = o.id == selectedId ? new Color(1f, 0.8f, 0.2f) : (o.type == OpeningType.Window ? new Color(0.3f, 0.8f, 1f) : new Color(0.5f, 1f, 0.5f));
                    Handles.DrawAAPolyLine(7, Y(m - h, 0.04f), Y(m + h, 0.04f));
                }
            }
        }

        static void DrawRoofLevel()
        {
            // Every floor's walls, faint, so footprints can be traced (upper floors brighter).
            int n = Target.data.levels.Count;
            for (int i = 0; i < n; i++)
            {
                Handles.color = new Color(1, 1, 1, 0.15f + 0.35f * (i + 1) / n);
                foreach (var w in Target.data.levels[i].walls) Handles.DrawAAPolyLine(2f, Y(w.a), Y(w.b));
            }
            foreach (var r in Target.data.roofs)
            {
                bool sel = r.id == selectedId;
                Vector2 ax = ArchGeometry.Right(r.rotation), az = ArchGeometry.Forward(r.rotation);
                Vector2 fx = ax * (r.size.x * 0.5f), fz = az * (r.size.y * 0.5f);
                Vector2 ex = ax * (r.size.x * 0.5f + r.overhang), ez = az * (r.size.y * 0.5f + r.overhang);
                Color col = sel ? new Color(1f, 0.8f, 0.2f) : new Color(1f, 0.55f, 0.45f, 0.9f);
                Vector3[] eaves = { Y(r.center - ex - ez, 0.06f), Y(r.center + ex - ez, 0.06f), Y(r.center + ex + ez, 0.06f), Y(r.center - ex + ez, 0.06f) };
                Handles.color = new Color(col.r, col.g, col.b, sel ? 0.18f : 0.08f);
                Handles.DrawAAConvexPolygon(eaves);
                Handles.color = col;
                Handles.DrawAAPolyLine(sel ? 4 : 2.5f, eaves[0], eaves[1], eaves[2], eaves[3], eaves[0]);
                Handles.DrawDottedLines(new[] { Y(r.center - fx - fz, 0.06f), Y(r.center + fx - fz, 0.06f), Y(r.center + fx - fz, 0.06f), Y(r.center + fx + fz, 0.06f),
                    Y(r.center + fx + fz, 0.06f), Y(r.center - fx + fz, 0.06f), Y(r.center - fx + fz, 0.06f), Y(r.center - fx - fz, 0.06f) }, 3f);
                if (r.type == RoofType.Gable || r.type == RoofType.Hip)
                {
                    float ridge = r.type == RoofType.Hip ? Mathf.Max(0, r.size.y - r.size.x) * 0.5f : r.size.y * 0.5f + r.overhang;
                    Handles.DrawAAPolyLine(sel ? 3 : 2f, Y(r.center - az * ridge, 0.06f), Y(r.center + az * ridge, 0.06f));
                }
                Handles.Label(Y(r.center, 0.06f), r.type + " roof\n" + r.pitch.ToString("0") + "°", EditorStyles.whiteBoldLabel);
            }
        }

        static void DrawPreview(Vector2 raw)
        {
            Handles.color = new Color(0.3f, 1f, 0.6f);
            float hs = HandleUtility.GetHandleSize(Y(mouse)) * 0.05f;
            switch (tool)
            {
                case Tool.Wall:
                    Handles.DotHandleCap(0, Y(mouse), Quaternion.identity, hs, EventType.Repaint);
                    if (chain)
                    {
                        Handles.DrawAAPolyLine(4, Y(chainPoint), Y(mouse));
                        Handles.Label(Y((chainPoint + mouse) * 0.5f), Vector2.Distance(chainPoint, mouse).ToString("0.00") + " m", EditorStyles.whiteBoldLabel);
                    }
                    break;
                case Tool.Room:
                case Tool.Roof:
                    Handles.DotHandleCap(0, Y(mouse), Quaternion.identity, hs, EventType.Repaint);
                    if (dragging)
                    {
                        Vector2 a = dragStart, c = mouse;
                        Handles.DrawAAPolyLine(4, Y(a), Y(new Vector2(c.x, a.y)), Y(c), Y(new Vector2(a.x, c.y)), Y(a));
                        Handles.Label(Y((a + c) * 0.5f), Mathf.Abs(c.x - a.x).ToString("0.00") + " x " + Mathf.Abs(c.y - a.y).ToString("0.00") + " m", EditorStyles.whiteBoldLabel);
                    }
                    break;
                case Tool.Stairs:
                    if (dragging) Handles.DrawAAPolyLine(4, Y(dragStart), Y(mouse));
                    Handles.DotHandleCap(0, Y(mouse), Quaternion.identity, hs, EventType.Repaint);
                    break;
                case Tool.Column:
                    Handles.DrawWireDisc(Y(mouse), Vector3.up, 0.1f);
                    break;
                case Tool.Door:
                case Tool.Window:
                {
                    var w = ArchOps.FindWallNear(Level, raw, 0.6f, out float along);
                    if (w == null) break;
                    float width = DefaultOpeningWidth(tool);
                    float pos = OpeningPos(w, along, width, Event.current.control);
                    DrawOpeningSpan(w, pos, width, OpeningFits(w, null, pos, width));
                    break;
                }
            }
        }

        // ---- doors / windows: free placement along any wall

        const float OpeningStep = 0.1f;   // along-wall snap for openings (Ctrl = none)

        static float DefaultOpeningWidth(Tool t) => t == Tool.Door ? 0.9f : 1.2f;

        /// <summary>Opening centre on a wall: 10 cm steps, a magnet to the wall's middle, kept clear of the wall ends.</summary>
        static float OpeningPos(ArchWall w, float along, float width, bool free)
        {
            float half = width * 0.5f + 0.05f, len = w.Length;
            ArchGenerator.ClearSpan(Level, w, out float c0, out float c1);
            if (c1 - c0 <= 2 * half) return (c0 + c1) * 0.5f;
            if (!free)
            {
                along = Mathf.Round(along / OpeningStep) * OpeningStep;
                if (Mathf.Abs(along - len * 0.5f) < 0.15f) along = len * 0.5f;
            }
            return Mathf.Clamp(along, c0 + half, c1 - half);
        }

        /// <summary>
        /// Openings on one wall may not overlap (the generator would drop one of them) and must fit between the
        /// walls joining at either end (the generator would cut them short).
        /// </summary>
        static bool OpeningFits(ArchWall w, ArchOpening self, float pos, float width)
        {
            ArchGenerator.ClearSpan(Level, w, out float c0, out float c1);
            if (pos - width * 0.5f < c0 + 0.05f - 1e-4f || pos + width * 0.5f > c1 - 0.05f + 1e-4f) return false;
            foreach (var o in w.openings)
                if (o != self && Mathf.Abs(o.position - pos) < (o.width + width) * 0.5f + 0.02f) return false;
            return true;
        }

        /// <summary>The opening's span on the wall plus its distances to both wall ends.</summary>
        static void DrawOpeningSpan(ArchWall w, float pos, float width, bool ok)
        {
            Vector2 m = w.a + w.Dir * pos, h = w.Dir * (width * 0.5f);
            Color c = ok ? new Color(0.3f, 1f, 0.6f) : new Color(1f, 0.35f, 0.3f);
            Handles.color = c;
            Handles.DrawAAPolyLine(8, Y(m - h, 0.05f), Y(m + h, 0.05f));
            Handles.color = new Color(c.r, c.g, c.b, 0.6f);
            Handles.DrawDottedLine(Y(w.a, 0.05f), Y(m - h, 0.05f), 3f);
            Handles.DrawDottedLine(Y(m + h, 0.05f), Y(w.b, 0.05f), 3f);
            float left = pos - width * 0.5f, right = w.Length - pos - width * 0.5f;
            Vector2 off = w.Perp * (w.thickness * 0.5f + 0.35f);
            Handles.Label(Y((w.a + m - h) * 0.5f + off, 0.05f), left.ToString("0.00") + " m", EditorStyles.whiteMiniLabel);
            Handles.Label(Y((m + h + w.b) * 0.5f + off, 0.05f), right.ToString("0.00") + " m", EditorStyles.whiteMiniLabel);
        }

        /// <summary>
        /// Gizmo on a selected door / window: arrows along the wall (red) and up (green) at its centre, cube handles on
        /// its left / right edges (width) and top edge (height). Returns true if it changed the opening this event.
        /// </summary>
        static bool OpeningGizmo(ArchBuilding b, ArchLevel level, ArchWall owner, ArchOpening o)
        {
            Vector2 dir = owner.Dir;
            Vector3 d3 = new Vector3(dir.x, 0, dir.y);
            float elev = level.elevation, len = owner.Length;
            float wallTop = level.attic ? 50f : (owner.height > 0 ? owner.height : level.height);
            System.Func<float, float, Vector3> At = (along, y) => ArchGeometry.To3(owner.a + dir * along, elev + y);
            float x0 = o.position - o.width * 0.5f, x1 = o.position + o.width * 0.5f, y0 = o.sill, y1 = o.sill + o.height;
            Vector3 c = At(o.position, (y0 + y1) * 0.5f);
            float s = HandleUtility.GetHandleSize(c);
            bool free = Event.current.control;
            float Step(float v, float step) => free ? v : Mathf.Round(v / step) * step;

            // Outline on the wall, span + distances on the plan, and a guide down to the floor square.
            Handles.color = new Color(1f, 0.8f, 0.2f);
            Handles.DrawAAPolyLine(4, At(x0, y0), At(x0, y1), At(x1, y1), At(x1, y0), At(x0, y0));
            DrawOpeningSpan(owner, o.position, o.width, true);
            Handles.DrawDottedLine(Y(owner.a + dir * o.position, 0.05f), At(o.position, y0), 3f);
            Handles.Label(At(x1, y1) + Vector3.up * 0.1f, o.width.ToString("0.00") + " x " + o.height.ToString("0.00") + " m" + (o.sill > 0.001f ? "  sill " + o.sill.ToString("0.00") : ""), EditorStyles.whiteMiniLabel);

            // Slide along the wall (both directions).
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                int id = GUIUtility.GetControlID(FocusType.Passive);
                Handles.color = GizmoColor(id, Handles.xAxisColor);
                EditorGUI.BeginChangeCheck();
                Vector3 n = Handles.Slider(id, c, d3 * sgn, s * 0.7f, Handles.ArrowHandleCap, 0f);
                if (!EditorGUI.EndChangeCheck()) continue;
                float pos = OpeningPos(owner, o.position + Vector3.Dot(n - c, d3), o.width, free);
                if (Mathf.Abs(pos - o.position) > 1e-4f && OpeningFits(owner, o, pos, o.width))
                    ArchEdit.Mutate(b, "Move Opening", () => o.position = pos);
                return true;
            }

            // Raise / lower (sill), keeping the size.
            {
                int id = GUIUtility.GetControlID(FocusType.Passive);
                Handles.color = GizmoColor(id, Handles.yAxisColor);
                EditorGUI.BeginChangeCheck();
                Vector3 n = Handles.Slider(id, c, Vector3.up, s * 0.7f, Handles.ArrowHandleCap, 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    float sill = Mathf.Clamp(Step(o.sill + (n.y - c.y), 0.05f), 0, Mathf.Max(0, wallTop - o.height));
                    if (Mathf.Abs(sill - o.sill) > 1e-4f) ArchEdit.Mutate(b, "Move Opening", () => o.sill = sill);
                    return true;
                }
            }

            // Width: drag the left or right edge; the other edge stays put.
            for (int side = -1; side <= 1; side += 2)
            {
                float edge = side < 0 ? x0 : x1, other = side < 0 ? x1 : x0;
                Vector3 e3 = At(edge, (y0 + y1) * 0.5f);
                int id = GUIUtility.GetControlID(FocusType.Passive);
                Handles.color = GizmoColor(id, new Color(1f, 0.8f, 0.2f));
                EditorGUI.BeginChangeCheck();
                Vector3 n = Handles.Slider(id, e3, d3 * side, s * 0.08f, Handles.CubeHandleCap, 0f);
                if (!EditorGUI.EndChangeCheck()) continue;
                float width = Mathf.Max(0.3f, Step(Mathf.Abs(edge + Vector3.Dot(n - e3, d3) - other), 0.05f));
                float pos = side < 0 ? other - width * 0.5f : other + width * 0.5f;
                if (OpeningFits(owner, o, pos, width)
                    && (Mathf.Abs(width - o.width) > 1e-4f))
                    ArchEdit.Mutate(b, "Resize Opening", () => { o.width = width; o.position = pos; });
                return true;
            }

            // Height: drag the top edge.
            {
                Vector3 t3 = At(o.position, y1);
                int id = GUIUtility.GetControlID(FocusType.Passive);
                Handles.color = GizmoColor(id, new Color(1f, 0.8f, 0.2f));
                EditorGUI.BeginChangeCheck();
                Vector3 n = Handles.Slider(id, t3, Vector3.up, s * 0.08f, Handles.CubeHandleCap, 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    float height = Mathf.Clamp(Step(o.height + (n.y - t3.y), 0.05f), 0.3f, Mathf.Max(0.3f, wallTop - o.sill));
                    if (Mathf.Abs(height - o.height) > 1e-4f) ArchEdit.Mutate(b, "Resize Opening", () => o.height = height);
                    return true;
                }
            }
            return false;
        }

        static bool PlanHandle(ref Vector2 p, Handles.CapFunction cap, float size = 0.08f)
        {
            Vector3 w = Y(p, 0.05f);
            EditorGUI.BeginChangeCheck();
            Vector3 n = Handles.Slider2D(w, Vector3.up, Vector3.right, Vector3.forward, HandleUtility.GetHandleSize(w) * size, cap, 0f);
            if (!EditorGUI.EndChangeCheck()) return false;
            Vector2 q = Snap(new Vector2(n.x, n.z), Event.current);
            if ((q - p).sqrMagnitude < 1e-8f) return false;
            p = q;
            return true;
        }

        static Color GizmoColor(int id, Color baseColor)
        {
            if (GUIUtility.hotControl == id) return Handles.selectedColor;
            if (GUIUtility.hotControl == 0 && HandleUtility.nearestControl == id) return Handles.preselectionColor;
            return baseColor;
        }

        /// <summary>
        /// Plan-space move gizmo: X arrow, Z arrow and a free-move square at the pivot.
        /// Returns the snapped plan delta. With <paramref name="snapPivot"/> the pivot itself lands on the
        /// grid / nearby wall ends (single point or object); otherwise the delta is snapped so a group keeps its shape.
        /// </summary>
        static bool MoveGizmo(Vector2 pivot, out Vector2 delta, bool snapPivot = false)
        {
            delta = default;
            Vector3 w = Y(pivot, 0.05f);
            float s = HandleUtility.GetHandleSize(w);
            Color old = Handles.color;
            Vector2 moved = pivot; int axis = -1;

            int idX = GUIUtility.GetControlID(FocusType.Passive);
            Handles.color = GizmoColor(idX, Handles.xAxisColor);
            EditorGUI.BeginChangeCheck();
            Vector3 nx = Handles.Slider(idX, w, Vector3.right, s * 0.85f, Handles.ArrowHandleCap, 0f);
            if (EditorGUI.EndChangeCheck()) { moved = new Vector2(nx.x, nx.z); axis = 0; }

            int idZ = GUIUtility.GetControlID(FocusType.Passive);
            Handles.color = GizmoColor(idZ, Handles.zAxisColor);
            EditorGUI.BeginChangeCheck();
            Vector3 nz = Handles.Slider(idZ, w, Vector3.forward, s * 0.85f, Handles.ArrowHandleCap, 0f);
            if (EditorGUI.EndChangeCheck()) { moved = new Vector2(nz.x, nz.z); axis = 1; }

            int idP = GUIUtility.GetControlID(FocusType.Passive);
            Handles.color = GizmoColor(idP, Handles.yAxisColor);
            EditorGUI.BeginChangeCheck();
            Vector3 np = Handles.Slider2D(idP, w, Vector3.up, Vector3.right, Vector3.forward, s * 0.12f, Handles.RectangleHandleCap, Vector2.zero);
            if (EditorGUI.EndChangeCheck()) { moved = new Vector2(np.x, np.z); axis = 2; }

            Handles.color = old;
            if (axis < 0) return false;

            Event e = Event.current;
            bool free = (e != null && e.control) || snap <= 0;
            if (axis == 2 && snapPivot) moved = Snap(moved, e);
            else if (!free && snapPivot) moved = new Vector2(Mathf.Round(moved.x / snap) * snap, Mathf.Round(moved.y / snap) * snap);

            delta = moved - pivot;
            if (!free && !snapPivot) delta = new Vector2(Mathf.Round(delta.x / snap) * snap, Mathf.Round(delta.y / snap) * snap);
            if (axis == 0) delta.y = 0;
            else if (axis == 1) delta.x = 0;
            return delta.sqrMagnitude > 1e-8f;
        }

        static void SelectionHandles()
        {
            var b = Target;
            // All editable points, so there is something to click / box-select.
            float dot = HandleUtility.GetHandleSize(Y(Vector2.zero)) * 0.035f;
            Handles.color = new Color(1, 1, 1, 0.9f);
            if (!OnRoof)
            foreach (var p in ArchOps.DistinctPoints(Level))
                if (IndexOfSelected(p) < 0) Handles.DotHandleCap(0, Y(p, 0.05f), Quaternion.identity, dot, EventType.Repaint);

            if (selPoints.Count > 0)
            {
                // Move gizmo on the point (or at the centre of a multi-point selection) moves them all.
                Vector2 pivot = Vector2.zero;
                foreach (var p in selPoints) pivot += p;
                pivot /= selPoints.Count;
                Vector2 d = default;
                bool moved = MoveGizmo(pivot, out d, selPoints.Count == 1);
                if (!moved && selPoints.Count > 1)
                {
                    // Dragging any selected point still moves the whole selection by the same snapped delta.
                    Handles.color = new Color(1f, 0.8f, 0.2f);
                    for (int i = 0; i < selPoints.Count; i++)
                    {
                        Vector2 p = selPoints[i];
                        if (!PlanHandle(ref p, Handles.DotHandleCap, 0.07f)) continue;
                        d = p - selPoints[i]; moved = true;
                        break;
                    }
                }
                else if (selPoints.Count == 1)
                {
                    Handles.color = new Color(1f, 0.8f, 0.2f);
                    Handles.DotHandleCap(0, Y(selPoints[0], 0.05f), Quaternion.identity, dot * 1.6f, EventType.Repaint);
                }
                if (moved)
                {
                    var pts = new List<Vector2>(selPoints);
                    var lvl = Level; Vector2 delta = d;
                    // Porch / patio corners (with at least one not shared with the house) move without the house.
                    if (ArchOps.IsOutdoorOnlySelection(lvl, pts)) ArchEdit.Mutate(b, "Move Porch Points", () => ArchOps.MoveOutdoorPoints(lvl, pts, delta));
                    else ArchEdit.Mutate(b, "Move Points", () => ArchOps.MovePoints(lvl, pts, delta));
                    for (int k = 0; k < selPoints.Count; k++) selPoints[k] += d;
                }
                return;
            }
            if (selectedId == null) return;
            object sel = ArchOps.Find(b, selectedId, out var level, out var owner);
            if (sel == null) { selectedId = null; return; }
            if (sel is ArchRoof ? !OnRoof : (OnRoof || (level != null && level != Level))) return;
            Handles.color = new Color(1f, 0.8f, 0.2f);

            switch (sel)
            {
                case ArchWall w:
                {
                    Vector2 a = w.a, c = w.b;
                    if (PlanHandle(ref a, Handles.DotHandleCap)) { Vector2 from = w.a; ArchEdit.Mutate(b, "Move Corner", () => ArchOps.MovePoint(level, from, a)); }
                    else if (PlanHandle(ref c, Handles.DotHandleCap)) { Vector2 from = w.b; ArchEdit.Mutate(b, "Move Corner", () => ArchOps.MovePoint(level, from, c)); }
                    else if (MoveGizmo((w.a + w.b) * 0.5f, out Vector2 d))
                    {
                        var pts = new List<Vector2> { w.a, w.b };
                        ArchEdit.Mutate(b, "Move Wall", () => ArchOps.MovePoints(level, pts, d));
                    }
                    break;
                }
                case ArchOpening o:
                {
                    if (OpeningGizmo(b, level, owner, o)) break;
                    // Floor square: drag along the wall, or onto any other wall (the opening follows the wall nearest the cursor).
                    Vector3 w3 = Y(owner.a + owner.Dir * o.position, 0.05f);
                    Handles.color = new Color(1f, 0.8f, 0.2f);
                    EditorGUI.BeginChangeCheck();
                    Vector3 n = Handles.Slider2D(w3, Vector3.up, Vector3.right, Vector3.forward, HandleUtility.GetHandleSize(w3) * 0.1f, Handles.RectangleHandleCap, 0f);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Vector2 q = new Vector2(n.x, n.z);
                        var target = ArchOps.FindWallNear(level, q, 0.5f, out float along);
                        if (target == null) { target = owner; along = Vector2.Dot(q - owner.a, owner.Dir); }
                        float pos = OpeningPos(target, along, o.width, Event.current.control);
                        if ((target != owner || Mathf.Abs(pos - o.position) > 1e-4f) && OpeningFits(target, o, pos, o.width))
                        {
                            var from = owner;
                            ArchEdit.Mutate(b, target == from ? "Move Opening" : "Move Opening To Wall", () =>
                            {
                                if (target != from) { from.openings.Remove(o); target.openings.Add(o); }
                                o.position = pos;
                            });
                        }
                    }
                    break;
                }
                case ArchRoom r:
                {
                    bool done = false;
                    for (int i = 0; i < r.points.Count; i++)
                    {
                        Vector2 p = r.points[i];
                        if (!PlanHandle(ref p, Handles.DotHandleCap)) continue;
                        Vector2 from = r.points[i]; int ci = i;
                        // Outdoor rooms (porches, patios) move on their own; indoor corners are shared with the walls.
                        if (r.outdoor) ArchEdit.Mutate(b, "Move Corner", () => ArchOps.MoveOutdoorRoomPoints(level, r, new[] { ci }, p - from));
                        else ArchEdit.Mutate(b, "Move Corner", () => ArchOps.MovePoint(level, from, p));
                        done = true;
                        break;
                    }
                    if (!done && r.points.Count >= 3 && MoveGizmo(ArchGeometry.Centroid(r.points), out Vector2 d))
                    {
                        var pts = new List<Vector2>(r.points);
                        if (r.outdoor)
                        {
                            var all = new List<int>(); for (int i = 0; i < r.points.Count; i++) all.Add(i);
                            ArchEdit.Mutate(b, "Move Room", () => ArchOps.MoveOutdoorRoomPoints(level, r, all, d));
                        }
                        else ArchEdit.Mutate(b, "Move Room", () => ArchOps.MovePoints(level, pts, d));
                    }
                    break;
                }
                case ArchColumn col:
                {
                    if (MoveGizmo(col.position, out Vector2 d, true)) ArchEdit.Mutate(b, "Move Column", () => col.position += d);
                    break;
                }
                case ArchStairs s:
                {
                    if (MoveGizmo(s.position, out Vector2 d, true)) ArchEdit.Mutate(b, "Move Stairs", () => s.position += d);
                    break;
                }
                case ArchRoof roof:
                {
                    if (MoveGizmo(roof.center, out Vector2 rd)) { ArchEdit.Mutate(b, "Move Roof", () => roof.center += rd); break; }

                    // One dot per footprint edge: dragging it moves only that edge (the opposite edge stays put).
                    Vector2 rx = ArchGeometry.Right(roof.rotation), rz = ArchGeometry.Forward(roof.rotation);
                    bool resized = false;
                    for (int side = 0; side < 4 && !resized; side++)
                    {
                        bool alongX = side < 2; float sign = side % 2 == 0 ? 1 : -1;
                        Vector2 axis = (alongX ? rx : rz) * sign;
                        float half = (alongX ? roof.size.x : roof.size.y) * 0.5f;
                        Vector2 edge = roof.center + axis * half, opposite = roof.center - axis * half;
                        if (!PlanHandle(ref edge, Handles.DotHandleCap, 0.07f)) continue;
                        float len = Mathf.Max(0.5f, Vector2.Dot(edge - opposite, axis));
                        Vector2 c = opposite + axis * (len * 0.5f);
                        ArchEdit.Mutate(b, "Resize Roof", () => { if (alongX) roof.size.x = len; else roof.size.y = len; roof.center = c; });
                        resized = true;
                    }
                    if (resized) break;

                    // Rotation ring around the eaves (15 degree steps; Ctrl for free rotation).
                    float ring = new Vector2(roof.size.x * 0.5f + roof.overhang, roof.size.y * 0.5f + roof.overhang).magnitude + 0.3f;
                    Handles.color = new Color(0.4f, 0.8f, 1f, 0.8f);
                    EditorGUI.BeginChangeCheck();
                    Quaternion q = Handles.Disc(Quaternion.Euler(0, roof.rotation, 0), Y(roof.center, 0.05f), Vector3.up, ring, false, Event.current.control ? 0 : 15);
                    if (EditorGUI.EndChangeCheck())
                    {
                        float rot = Mathf.Repeat(Mathf.Round(q.eulerAngles.y * 100f) / 100f, 360f);
                        ArchEdit.Mutate(b, "Rotate Roof", () => roof.rotation = rot);
                    }
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ panels

        static string PathOf(string id)
        {
            var d = Target.data;
            for (int i = 0; i < d.roofs.Count; i++) if (d.roofs[i].id == id) return "data.roofs.Array.data[" + i + "]";
            for (int li = 0; li < d.levels.Count; li++)
            {
                var l = d.levels[li];
                string lp = "data.levels.Array.data[" + li + "]";
                if (l.id == id) return lp;
                for (int i = 0; i < l.walls.Count; i++)
                {
                    string wp = lp + ".walls.Array.data[" + i + "]";
                    if (l.walls[i].id == id) return wp;
                    for (int k = 0; k < l.walls[i].openings.Count; k++)
                        if (l.walls[i].openings[k].id == id) return wp + ".openings.Array.data[" + k + "]";
                }
                for (int i = 0; i < l.rooms.Count; i++) if (l.rooms[i].id == id) return lp + ".rooms.Array.data[" + i + "]";
                for (int i = 0; i < l.columns.Count; i++) if (l.columns[i].id == id) return lp + ".columns.Array.data[" + i + "]";
                for (int i = 0; i < l.stairs.Count; i++) if (l.stairs[i].id == id) return lp + ".stairs.Array.data[" + i + "]";
            }
            return null;
        }

        static void PropertyPanel(string path)
        {
            var so = new SerializedObject(Target);
            var prop = so.FindProperty(path);
            if (prop == null) return;
            var end = prop.GetEndProperty();
            EditorGUI.BeginChangeCheck();
            if (prop.NextVisible(true))
                while (!SerializedProperty.EqualContents(prop, end))
                {
                    bool list = prop.isArray && prop.propertyType != SerializedPropertyType.String;
                    if (!list && prop.name != "id") EditorGUILayout.PropertyField(prop, true);
                    if (!prop.NextVisible(false)) break;
                }
            if (EditorGUI.EndChangeCheck())
            {
                so.ApplyModifiedProperties();
                ArchEdit.Rebuild(Target);
            }
        }

        // ------------------------------------------------------------------ overlay API (see ArchDesignOverlays.cs)

        internal static Tool CurrentTool
        {
            get => tool;
            set { if (tool == value || !ToolAllowed(value)) return; tool = value; chain = false; dragging = false; marquee = false; SceneView.RepaintAll(); }
        }
        internal static int LevelIndex => levelIndex;
        internal static bool IsRoofLevel => OnRoof;
        internal static string LevelLabel => OnRoof ? "Roof" : levelIndex + ": " + Level.name;
        internal static bool IsToolAllowed(Tool t) => ToolAllowed(t);
        internal static ArchLevel CurrentLevel => Level;
        internal static void StepLevel(int delta) { SetLevel(levelIndex + delta); SceneView.RepaintAll(); }
        internal static void AddFloor()
        {
            var b = Target;
            int index = 0;
            ArchEdit.Mutate(b, "Add Floor", () => index = ArchOps.AddFloor(b));
            SetLevel(index);
            SceneView.RepaintAll();
        }

        internal static bool HasAttic => Target != null && TopLevel.attic;

        internal static void AddAttic()
        {
            var b = Target;
            if (TopLevel.attic) return;
            ArchEdit.Mutate(b, "Add Attic", () => ArchOps.AddAttic(b));
            SetLevel(b.data.levels.Count - 1);
            SceneView.RepaintAll();
        }
        internal static bool ShowRoof { get => showRoof; set { if (showRoof == value) return; showRoof = value; ApplyView(true); SceneView.RepaintAll(); } }
        internal static bool ShowCeilings { get => showCeilings; set { if (showCeilings == value) return; showCeilings = value; ApplyView(true); SceneView.RepaintAll(); } }
        internal static bool Cutaway { get => cutaway; set { if (cutaway == value) return; cutaway = value; ApplyView(true); SceneView.RepaintAll(); } }
        internal static float SnapSize { get => snap; set => snap = Mathf.Max(0, value); }
        internal static void SnapAll()
        {
            if (snap <= 0) return;
            var sb = Target; float g = snap;
            ArchEdit.Mutate(sb, "Snap To Grid", () => ArchOps.SnapToGrid(sb, g));
            selPoints.Clear();
            SceneView.RepaintAll();
        }
        internal static float WallThickness { get => wallThickness; set => wallThickness = Mathf.Max(0.02f, value); }
        internal static bool OutdoorRoom { get => outdoorRoom; set => outdoorRoom = value; }
        internal static RoofType RoofKind { get => roofType; set => roofType = value; }
        internal static string PaintKey { get => paintKey; set => paintKey = value; }
        internal static string SelectedId => selectedId;
        internal static void SelectElement(string id)
        {
            if (Target.data.roofs.Exists(r => r.id == id)) levelIndex = Target.data.levels.Count;
            tool = Tool.Select; chain = false; dragging = false; marquee = false;
            selPoints.Clear(); selectedId = id;
            ApplyView(false);
            SceneView.RepaintAll();
        }
        internal static int SelectedPointCount => selPoints.Count;
        internal static bool PointSelectionIsOutdoorOnly => Target != null && !OnRoof && selPoints.Count > 0 && ArchOps.IsOutdoorOnlySelection(Level, selPoints);

        /// <summary>Inspector for the selected element (or the current floor), drawn inside an IMGUIContainer.</summary>
        internal static void DrawProperties()
        {
            if (Target == null) return;
            string path = selectedId != null ? PathOf(selectedId) : OnRoof ? null : PathOf(Level.id);
            if (path != null) PropertyPanel(path);
        }

        internal static string Hint()
        {
            switch (tool)
            {
                case Tool.Select: return "Click an element (doors and windows can be clicked directly), or click a corner point. A selected door / window has arrows to slide it along the wall (red) or raise it (green), cubes on its edges to resize, and a floor square to drag it onto another wall. Drag a box to select several points (Shift adds to the selection). Use the move gizmo (X / Z arrows, centre square for free move) to move the selection; Ctrl disables snapping. Delete removes an element. PgUp/PgDn change floor.";
                case Tool.Wall: return "Click to start, click again to place walls in a chain. Right-click or Esc ends. Ctrl disables snapping.";
                case Tool.Room: return "Drag a rectangle. Walls shared with existing rooms are merged.";
                case Tool.Door: return "Click anywhere on a wall to place a door (10 cm steps, snaps to the wall's middle; Ctrl = free). Red means it would overlap another opening. Move it with Select: drag along the wall or onto another wall.";
                case Tool.Window: return "Click anywhere on a wall to place a window (10 cm steps, snaps to the wall's middle; Ctrl = free). Red means it would overlap another opening. Move it with Select: drag along the wall or onto another wall.";
                case Tool.Column: return "Click to place a column.";
                case Tool.Stairs: return "Drag from the bottom step towards the top.";
                case Tool.Roof: return "Drag a roof footprint along the wall lines (shown faintly). It sits on top of the highest floor under it (on an attic's floor). Use Select to click a roof and move, resize (edge dots) or rotate (blue ring) it.";
                case Tool.Paint: return "Pick a material, then click a wall side or a floor. Shift-click paints the ceiling. Add materials on the building's Palette.";
                case Tool.Erase: return "Click an element to delete it.";
            }
            return "";
        }
    }

    [CustomEditor(typeof(ArchBuilding))]
    public class ArchBuildingEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var b = (ArchBuilding)target;
            bool active = ArchDesignMode.Active && ArchDesignMode.Target == b;
            GUI.backgroundColor = active ? new Color(1f, 0.6f, 0.4f) : new Color(0.5f, 0.9f, 0.6f);
            if (GUILayout.Button(active ? "Exit Build Mode" : "Enter Build Mode", GUILayout.Height(30)))
            {
                if (active) ArchDesignMode.Exit(); else ArchDesignMode.Enter(b);
                GUIUtility.ExitGUI();
            }
            GUI.backgroundColor = Color.white;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Rebuild")) ArchEdit.Rebuild(b);
            if (GUILayout.Button("Bake to Prefab")) { ArchDesignMode.Exit(); ArchEdit.Bake(b); GUIUtility.ExitGUI(); }
            if (GUILayout.Button("Copy JSON")) EditorGUIUtility.systemCopyBuffer = ArchEdit.ToJson(b);
            GUILayout.EndHorizontal();
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                ArchEdit.Rebuild(b);
            }
        }
    }
}
