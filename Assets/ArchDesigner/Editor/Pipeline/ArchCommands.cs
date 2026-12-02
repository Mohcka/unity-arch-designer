using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEngine;

namespace ArchDesigner.Editor
{
    /// <summary>
    /// `unity command arch ...` — the agent-facing surface. Compiled only when com.unity.pipeline is installed.
    /// Coordinates are plan metres local to the building: "x,z". Lists of numbers are comma separated,
    /// lists of points are separated by ';'. Every command accepts --building (name); when omitted the
    /// build-mode target, the selection, or the only building in the scene is used.
    /// </summary>
    public static class ArchCommands
    {
        const string G = "arch";

        static float[] Nums(string s, int expected, string what)
        {
            var parts = (s ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != expected) throw new ArgumentException(what + " needs " + expected + " comma separated numbers, got \"" + s + "\"");
            var r = new float[expected];
            for (int i = 0; i < expected; i++) r[i] = float.Parse(parts[i], CultureInfo.InvariantCulture);
            return r;
        }

        static Vector2 Pt(string s, string what) { var n = Nums(s, 2, what); return new Vector2(n[0], n[1]); }

        static ArchBuilding B(string name)
        {
            var b = ArchEdit.Resolve(name);
            if (b == null) throw new InvalidOperationException(string.IsNullOrEmpty(name) ? "No ArchBuilding in the scene. Run: unity command arch new" : "No ArchBuilding named \"" + name + "\"");
            return b;
        }

        static T Enum<T>(string s) where T : struct
        {
            if (!System.Enum.TryParse(s, true, out T v)) throw new ArgumentException("\"" + s + "\" is not one of: " + string.Join(", ", System.Enum.GetNames(typeof(T))));
            return v;
        }

        [CliCommand(G, "new", "Create an empty ArchBuilding in the active scene. Returns its name.")]
        public static string New([CliArg("name", "GameObject name")] string name = "Building",
            [CliArg("position", "World position x,y,z")] string position = "0,0,0",
            [CliArg("floor-elevation", "Height of the ground floor above the building origin (0.3 gives a raised foundation)")] float floorElevation = 0f,
            [CliArg("floor-height", "Floor-to-ceiling height")] float floorHeight = 2.7f)
        {
            var p = Nums(position, 3, "position");
            var b = ArchEdit.Create(name, new Vector3(p[0], p[1], p[2]));
            b.GetLevel(0).elevation = floorElevation;
            b.GetLevel(0).height = floorHeight;
            ArchEdit.Rebuild(b);
            return b.name;
        }

        [CliCommand(G, "describe", "List every level, room, wall, opening, roof with ids, coordinates and materials.")]
        public static string Describe([CliArg("building", "Building name")] string building = "") => ArchOps.Describe(B(building));

        [CliCommand(G, "export_json", "Write the full building data as JSON (the complete, editable source of truth).")]
        public static string ExportJson([CliArg("path", "File to write. Empty = return the JSON.")] string path = "", [CliArg("building", "Building name")] string building = "")
        {
            string json = ArchEdit.ToJson(B(building));
            if (string.IsNullOrEmpty(path)) return json;
            File.WriteAllText(path, json);
            return "Wrote " + path;
        }

        [CliCommand(G, "import_json", "Replace the building data with JSON previously produced by export_json (edit it, then import).")]
        public static string ImportJson([CliArg("path", "JSON file", Required = true)] string path, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchEdit.FromJson(b, File.ReadAllText(path));
            return ArchOps.Describe(b);
        }

        [CliCommand(G, "add_level", "Add a floor above the existing ones. Returns the level index.")]
        public static string AddLevel([CliArg("name", "Level name")] string name = "Floor",
            [CliArg("elevation", "Floor elevation; -1 = stack on top of the highest level")] float elevation = -1,
            [CliArg("height", "Floor-to-ceiling height")] float height = 2.7f, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            var top = b.data.levels.Count > 0 ? b.data.levels[b.data.levels.Count - 1] : null;
            float e = elevation >= 0 || top == null ? Mathf.Max(0, elevation) : top.elevation + top.height + 0.3f;
            ArchEdit.Mutate(b, "Add Level", () => ArchOps.AddLevel(b, name, e, height));
            return "level " + (b.data.levels.Count - 1);
        }

        [CliCommand(G, "add_attic", "Add an attic on top of the highest floor, under the roof. Its walls are cut to the roof underside; rooms get a flat ceiling at ceiling_height where the roof is higher. Returns the level index.")]
        public static string AddAttic([CliArg("ceiling_height", "Flat ceiling height above the attic floor")] float ceilingHeight = 2.4f,
            [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchEdit.Mutate(b, "Add Attic", () => ArchOps.AddAttic(b, ceilingHeight));
            return "level " + (b.data.levels.Count - 1);
        }

        [CliCommand(G, "add_floor", "Add a storey (same height as the one below). With an attic, it goes in under the attic and the attic and roofs move up. Returns the level index.")]
        public static string AddFloor([CliArg("height", "Floor-to-ceiling height; 0 = same as the floor below")] float height = 0,
            [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            int i = 0;
            ArchEdit.Mutate(b, "Add Floor", () => i = ArchOps.AddFloor(b, height));
            return "level " + i;
        }

        [CliCommand(G, "add_room", "Add a room. Walls are created on its edges and merged with existing walls. Returns the room id.")]
        public static string AddRoom([CliArg("name", "Room name")] string name = "Room",
            [CliArg("rect", "xMin,zMin,xMax,zMax")] string rect = "",
            [CliArg("points", "Polygon instead of rect: x,z;x,z;...")] string points = "",
            [CliArg("level", "Level index")] int level = 0,
            [CliArg("walls", "Create walls on the edges")] bool walls = true,
            [CliArg("thickness", "Wall thickness")] float thickness = 0.2f,
            [CliArg("outdoor", "Porch / patio: no ceiling, neighbouring walls stay exterior")] bool outdoor = false,
            [CliArg("slab", "Visible slab thickness below the floor (porches, foundations)")] float slab = 0f,
            [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            var pts = new List<Vector2>();
            if (!string.IsNullOrEmpty(points))
                foreach (var s in points.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) pts.Add(Pt(s, "point"));
            else
            {
                var r = Nums(rect, 4, "rect");
                pts.Add(new Vector2(r[0], r[1])); pts.Add(new Vector2(r[2], r[1])); pts.Add(new Vector2(r[2], r[3])); pts.Add(new Vector2(r[0], r[3]));
            }
            ArchRoom room = null;
            ArchEdit.Mutate(b, "Add Room", () =>
            {
                room = ArchOps.AddRoom(b, level, name, pts, walls, thickness);
                room.outdoor = outdoor; room.slabThickness = slab;
                if (outdoor) room.ceiling = false;
            });
            return room.id;
        }

        [CliCommand(G, "add_wall", "Add a wall between two plan points. Returns the wall id.")]
        public static string AddWall([CliArg("from", "x,z", Required = true)] string from, [CliArg("to", "x,z", Required = true)] string to,
            [CliArg("level", "Level index")] int level = 0, [CliArg("thickness", "Wall thickness")] float thickness = 0.2f,
            [CliArg("height", "0 = level height")] float height = 0f, [CliArg("base-offset", "Bottom offset from the floor, as text so it may be negative")] string baseOffset = "0",
            [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchWall w = null;
            ArchEdit.Mutate(b, "Add Wall", () => w = ArchOps.AddWall(b, level, Pt(from, "from"), Pt(to, "to"), thickness, height, float.Parse(baseOffset, CultureInfo.InvariantCulture)));
            return w.id;
        }

        [CliCommand(G, "add_opening", "Add a door, window or passage on the wall nearest to a plan point (or on a given wall). Returns the opening id.")]
        public static string AddOpening([CliArg("type", "door | window | passage")] string type = "door",
            [CliArg("at", "Plan point x,z near the wall")] string at = "",
            [CliArg("wall", "Wall id (alternative to --at)")] string wall = "",
            [CliArg("position", "Distance along the wall from its start, with --wall")] float position = 0f,
            [CliArg("width", "0 = default (door 0.9, window 1.2)")] float width = 0f,
            [CliArg("height", "0 = default (door 2.05, window 1.2)")] float height = 0f,
            [CliArg("sill", "Bottom above floor; -1 = default (door 0, window 0.9)")] float sill = -1f,
            [CliArg("level", "Level index")] int level = 0, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            var t = Enum<OpeningType>(type);
            ArchOpening o = null;
            ArchEdit.Mutate(b, "Add Opening", () =>
            {
                if (!string.IsNullOrEmpty(wall))
                {
                    if (!(ArchOps.Find(b, wall, out _, out _) is ArchWall w)) throw new ArgumentException("No wall with id " + wall);
                    o = ArchOps.AddOpening(b, w, t, position, width, height, sill);
                }
                else o = ArchOps.AddOpeningAt(b, level, t, Pt(at, "at"), width, height, sill);
            });
            if (o == null) throw new InvalidOperationException("No wall within 0.6 m of " + at);
            return o.id;
        }

        [CliCommand(G, "add_roof", "Add a roof over a rectangular footprint measured at the wall lines. Returns the roof id.")]
        public static string AddRoof([CliArg("type", "gable | hip | shed | flat")] string type = "gable",
            [CliArg("rect", "xMin,zMin,xMax,zMax of the footprint", Required = true)] string rect = "",
            [CliArg("base", "Height of the roof underside at the wall line; -1 = top of the highest level")] float baseHeight = -1f,
            [CliArg("pitch", "Degrees")] float pitch = 30f, [CliArg("overhang", "Eave overhang")] float overhang = 0.4f,
            [CliArg("rotation", "Degrees around Y. Gable/hip ridge runs along local Z; a shed roof rises towards local +X. With a rotation the rect is still the unrotated footprint size.")] float rotation = 0f,
            [CliArg("infill", "Close gable / shed ends with wall")] bool infill = true, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            var r = Nums(rect, 4, "rect");
            float baseY = baseHeight;
            if (baseY < 0) { var top = b.data.levels[b.data.levels.Count - 1]; baseY = top.attic ? top.elevation : top.elevation + top.height; }
            var centre = new Vector2((r[0] + r[2]) * 0.5f, (r[1] + r[3]) * 0.5f);
            var size = new Vector2(Mathf.Abs(r[2] - r[0]), Mathf.Abs(r[3] - r[1]));
            // The rect is given in plan axes; for 90/270 degree rotations swap so it still covers the same area.
            if (Mathf.Abs(Mathf.Abs(Mathf.DeltaAngle(0, rotation)) - 90) < 1) size = new Vector2(size.y, size.x);
            ArchRoof roof = null;
            ArchEdit.Mutate(b, "Add Roof", () => { roof = ArchOps.AddRoof(b, Enum<RoofType>(type), centre, size, baseY, pitch, overhang, rotation); roof.infill = infill; });
            return roof.id;
        }

        [CliCommand(G, "add_column", "Add a column / post. Returns its id.")]
        public static string AddColumn([CliArg("at", "x,z", Required = true)] string at, [CliArg("size", "Width")] float size = 0.15f,
            [CliArg("height", "0 = level height")] float height = 0f, [CliArg("base-offset", "Bottom offset from the floor (text, may be negative)")] string baseOffset = "0",
            [CliArg("round", "Round instead of square")] bool round = false,
            [CliArg("level", "Level index")] int level = 0, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchColumn c = null;
            ArchEdit.Mutate(b, "Add Column", () => c = ArchOps.AddColumn(b, level, Pt(at, "at"), size, height, float.Parse(baseOffset, CultureInfo.InvariantCulture), round));
            return c.id;
        }

        [CliCommand(G, "add_stairs", "Add straight solid stairs. Returns the id.")]
        public static string AddStairs([CliArg("at", "x,z centre of the first step's front edge", Required = true)] string at,
            [CliArg("rotation", "Degrees around Y; 0 climbs towards +Z, 90 towards +X")] float rotation = 0f,
            [CliArg("width", "Stair width")] float width = 1.2f, [CliArg("steps", "Number of steps")] int steps = 3,
            [CliArg("rise", "Total height climbed")] float rise = 0.45f, [CliArg("run", "Total horizontal length")] float run = 0.9f,
            [CliArg("base-offset", "Bottom offset from the floor (text, may be negative)")] string baseOffset = "0",
            [CliArg("level", "Level index")] int level = 0, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchStairs s = null;
            ArchEdit.Mutate(b, "Add Stairs", () => s = ArchOps.AddStairs(b, level, Pt(at, "at"), rotation, width, steps, rise, run, float.Parse(baseOffset, CultureInfo.InvariantCulture)));
            return s.id;
        }

        [CliCommand(G, "set_material", "Assign a palette key to an element. Slots: wall left|right|both, room floor|ceiling|walls, roof roof|soffit|infill, opening frame|fill.")]
        public static string SetMaterial([CliArg("id", "Element id", Required = true)] string id, [CliArg("key", "Palette key", Required = true)] string key,
            [CliArg("slot", "Which surface")] string slot = "", [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            bool ok = false;
            ArchEdit.Mutate(b, "Set Material", () => ok = ArchOps.SetMaterial(b, id, slot, key));
            if (!ok) throw new ArgumentException("No element with id " + id);
            return id + " " + slot + " = " + key;
        }

        [CliCommand(G, "set_palette", "Define or change a palette key: point it at a material asset, or create a material from a colour and optional texture.")]
        public static string SetPalette([CliArg("key", "Palette key, e.g. exterior, floor, brick, kitchenTile", Required = true)] string key,
            [CliArg("material", "Material asset path")] string material = "",
            [CliArg("tint", "Hex colour like c8b9a0 (creates/updates a material asset)")] string color = "",
            [CliArg("texture", "Texture asset path for the created material")] string texture = "",
            [CliArg("tiling", "Texture repeats per metre")] float tiling = 1f, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            Material mat;
            if (!string.IsNullOrEmpty(material))
            {
                mat = AssetDatabase.LoadAssetAtPath<Material>(material);
                if (mat == null) throw new ArgumentException("No material at " + material);
            }
            else
            {
                Color c = Color.white;
                if (!string.IsNullOrEmpty(color) && !ColorUtility.TryParseHtmlString(color.StartsWith("#") ? color : "#" + color, out c))
                    throw new ArgumentException("Bad colour " + color);
                Texture2D tex = string.IsNullOrEmpty(texture) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(texture);
                if (!string.IsNullOrEmpty(texture) && tex == null) throw new ArgumentException("No texture at " + texture);
                mat = ArchEdit.CreateMaterial(b.name + "_" + key, c, tex);
                mat.mainTextureScale = Vector2.one * tiling;
                AssetDatabase.SaveAssets();
            }
            ArchEdit.Mutate(b, "Set Palette", () => b.SetMaterial(key, mat));
            return key + " -> " + AssetDatabase.GetAssetPath(mat);
        }

        [CliCommand(G, "set", "Set any field of an element by id (see export_json for field names). Vector2 as x,z; prefab fields take an asset path. Id 'building' sets the building-wide fields (foundation, foundationDepth, foundationOutset).")]
        public static string Set([CliArg("id", "Element id, or 'building'", Required = true)] string id, [CliArg("field", "Field name", Required = true)] string field,
            [CliArg("value", "New value", Required = true)] string value, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            object o = string.Equals(id, "building", StringComparison.OrdinalIgnoreCase) ? b.data : ArchOps.Find(b, id, out _, out _);
            if (o == null) throw new ArgumentException("No element with id " + id);
            FieldInfo f = o.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (f == null) throw new ArgumentException(o.GetType().Name + " has no field " + field);
            object v;
            Type t = f.FieldType;
            if (t == typeof(float)) v = float.Parse(value, CultureInfo.InvariantCulture);
            else if (t == typeof(int)) v = int.Parse(value, CultureInfo.InvariantCulture);
            else if (t == typeof(bool)) v = bool.Parse(value);
            else if (t == typeof(string)) v = value;
            else if (t == typeof(Vector2)) v = Pt(value, field);
            else if (t.IsEnum) v = System.Enum.Parse(t, value, true);
            else if (t == typeof(GameObject)) v = string.IsNullOrEmpty(value) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(value);
            else throw new ArgumentException("Field " + field + " of type " + t.Name + " cannot be set from text; use export_json / import_json");
            ArchEdit.Mutate(b, "Set " + field, () => f.SetValue(o, v));
            return id + "." + f.Name + " = " + value;
        }

        [CliCommand(G, "move_point", "Move a corner; every wall end and room corner at that point follows.")]
        public static string MovePoint([CliArg("from", "x,z", Required = true)] string from, [CliArg("to", "x,z", Required = true)] string to,
            [CliArg("level", "Level index")] int level = 0, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchEdit.Mutate(b, "Move Point", () => ArchOps.MovePoint(b.GetLevel(level), Pt(from, "from"), Pt(to, "to")));
            return "moved";
        }

        [CliCommand(G, "snap_to_grid", "Snap every wall end, room corner and axis-aligned roof footprint to a grid (building space; keep the building at a whole-unit position to match Unity's world grid). Reports what is still off-grid.")]
        public static string SnapToGrid([CliArg("grid", "Grid size in metres")] float grid = 1f,
            [CliArg("check", "Only report off-grid walls, change nothing")] bool check = false, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            int moved = 0;
            if (!check) ArchEdit.Mutate(b, "Snap To Grid", () => moved = ArchOps.SnapToGrid(b, grid));
            var off = ArchOps.OffGrid(b, grid);
            return (check ? "" : moved + " walls moved. ") + (off.Count == 0 ? "All walls are on the " + grid.ToString(CultureInfo.InvariantCulture) + " m grid." : off.Count + " walls off-grid:\n" + string.Join("\n", off));
        }

        [CliCommand(G, "remove", "Delete an element by id.")]
        public static string Remove([CliArg("id", "Element id", Required = true)] string id, [CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            bool ok = false;
            ArchEdit.Mutate(b, "Remove", () => ok = ArchOps.Remove(b, id));
            if (!ok) throw new ArgumentException("No element with id " + id);
            return "removed " + id;
        }

        [CliCommand(G, "rebuild", "Regenerate the building's meshes.")]
        public static string Rebuild([CliArg("building", "Building name")] string building = "")
        {
            var b = B(building);
            ArchEdit.Rebuild(b);
            int tris = 0, parts = 0;
            foreach (var mf in b.GeneratedRoot.GetComponentsInChildren<MeshFilter>()) { tris += mf.sharedMesh.triangles.Length / 3; parts++; }
            return parts + " meshes, " + tris + " triangles";
        }

        [CliCommand(G, "bake", "Bake to mesh assets and a script-free prefab (lightmap UVs, static and occlusion flags). The parametric original is deactivated and tagged EditorOnly.")]
        public static string Bake([CliArg("building", "Building name")] string building = "", [CliArg("lightmap-uvs", "Generate UV2")] bool lightmapUVs = true)
        {
            var b = B(building);
            ArchDesignMode.Exit();
            var baked = ArchEdit.Bake(b, lightmapUVs);
            return baked.name + " -> " + ArchEdit.BakedFolder + "/" + b.name;
        }

        [CliCommand(G, "build_mode", "Enter or leave the interactive build mode in the Scene view.")]
        public static string BuildMode([CliArg("on", "true to enter, false to leave")] bool on = true, [CliArg("building", "Building name")] string building = "")
        {
            if (!on) { ArchDesignMode.Exit(); return "build mode off"; }
            var b = B(building);
            ArchDesignMode.Enter(b);
            return "build mode on: " + b.name;
        }
    }
}
