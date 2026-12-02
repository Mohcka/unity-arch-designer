using System;
using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    // The whole building is plain serializable data. Plan coordinates are Vector2 (x = local X, y = local Z),
    // in metres, relative to the ArchBuilding transform. Every element carries a stable string id so tools
    // and agents can refer to it. Materials are referenced by palette key, never directly.

    public enum OpeningType { Door, Window, Passage }
    public enum RoofType { Gable, Hip, Shed, Flat }
    public enum MeshGrouping { PerLevelAndCategory, SingleMesh }

    /// <summary>Well-known palette keys. Any other string is allowed too.</summary>
    public static class ArchKeys
    {
        public const string Exterior = "exterior";
        public const string Interior = "interior";
        public const string Floor = "floor";
        public const string Ceiling = "ceiling";
        public const string Roof = "roof";
        public const string Trim = "trim";
        public const string Glass = "glass";
        public const string Door = "door";
        public const string Foundation = "foundation";
        public const string WallTop = "wallTop";
        public const string StairCarpet = "stairCarpet";
        public const string StairWood = "stairWood";
        public const string StairPaint = "stairPaint";
        public static readonly string[] All = { Exterior, Interior, Floor, Ceiling, Roof, Trim, Glass, Door, Foundation, WallTop, StairCarpet, StairWood, StairPaint };
    }

    public enum StairStyle
    {
        [Tooltip("Stacked solid blocks.")] Solid,
        [Tooltip("An open wooden stair (the Blender Stair Generator): carpeted steps, side boards, balusters and a handrail.")] Wood,
    }

    public enum StairSide { Left, Right }

    [Serializable]
    public class ArchMaterialSlot
    {
        public string key;
        public Material material;
    }

    [Serializable]
    public class ArchOpening
    {
        public string id;
        public OpeningType type = OpeningType.Door;
        [Tooltip("Distance of the opening centre from the wall start (point a), along the wall.")]
        public float position;
        public float width = 0.9f;
        public float height = 2.05f;
        [Tooltip("Height of the opening bottom above the level floor.")]
        public float sill;
        [Tooltip("Optional prefab placed in the opening instead of the procedural frame/glass/door.")]
        public GameObject prefab;
        public bool generateFill = true;
        public int panesX = 2;
        public int panesY = 1;
        public string frameMaterial = ArchKeys.Trim;
        public string fillMaterial = "";
    }

    [Serializable]
    public class ArchWall
    {
        public string id;
        public Vector2 a;
        public Vector2 b;
        public float thickness = 0.2f;
        [Tooltip("0 = use the level height.")]
        public float height;
        [Tooltip("Offset of the wall bottom from the level floor (negative extends down, e.g. to the ground).")]
        public float baseOffset;
        [Tooltip("Palette key for the left side (left of a->b). Empty = automatic interior/exterior.")]
        public string leftMaterial = "";
        public string rightMaterial = "";
        public List<ArchOpening> openings = new List<ArchOpening>();

        public float Length => Vector2.Distance(a, b);
        public Vector2 Dir => (b - a).normalized;
        public Vector2 Perp { get { var d = Dir; return new Vector2(-d.y, d.x); } }
    }

    [Serializable]
    public class ArchRoom
    {
        public string id;
        public string name = "Room";
        public List<Vector2> points = new List<Vector2>();
        public bool floor = true;
        public bool ceiling = true;
        [Tooltip("Outdoor areas (porch, patio, balcony): walls facing them stay exterior.")]
        public bool outdoor;
        public string floorMaterial = "";
        public string ceilingMaterial = "";
        [Tooltip("Palette key applied to wall sides facing this room (unless the wall overrides it).")]
        public string wallMaterial = "";
        [Tooltip("If > 0 the floor becomes a slab with visible sides going down this far (porches, foundations).")]
        public float slabThickness;
    }

    [Serializable]
    public class ArchColumn
    {
        public string id;
        public Vector2 position;
        public float size = 0.15f;
        [Tooltip("0 = use the level height.")]
        public float height;
        public float baseOffset;
        public bool round;
        public string material = ArchKeys.Trim;
    }

    [Serializable]
    public class ArchStairs
    {
        public string id;
        [Tooltip("Centre of the front edge of the first step.")]
        public Vector2 position;
        [Tooltip("Degrees around Y. 0 = climbing towards +Z.")]
        public float rotation;
        public float width = 1.2f;
        public int steps = 3;
        [Tooltip("Total height climbed.")]
        public float rise = 0.45f;
        [Tooltip("Total horizontal length.")]
        public float run = 0.9f;
        [Tooltip("Offset of the stair bottom from the level floor.")]
        public float baseOffset;
        [Tooltip("Solid style only: the palette key of the blocks.")]
        public string material = ArchKeys.Foundation;

        [Tooltip("Solid: stacked blocks. Wood: open wooden stair with stringers, balusters and a handrail.")]
        public StairStyle style = StairStyle.Solid;
        [Tooltip("Wood style: the baluster, newel post and handrail meshes. Without one, the railing is left out.")]
        public ArchStairKit kit;
        [Tooltip("Wood style: which side the railing is on, as you walk up. The wall-side board goes on the other side.")]
        public StairSide railSide = StairSide.Right;
        [Tooltip("Wood style: a side board on the wall side too.")]
        public bool wallStringer = true;
        [Tooltip("Wood style: thickness of each tread.")]
        public float treadThickness = 0.03f;
        [Tooltip("Wood style: how far each tread sticks out past the step below.")]
        public float nosing = 0.025f;
        [Tooltip("Wood style: thickness of the side boards (outside the stair's width).")]
        public float stringerThickness = 0.04f;
        [Tooltip("Wood style: how deep the side boards and the underside reach below the step line.")]
        public float stringerDepth = 0.28f;
        [Tooltip("Wood style: how far the side boards rise above the step corners.")]
        public float stringerAbove = 0.06f;
        [Tooltip("Wood style: height of the handrail's underside above the step line.")]
        public float railHeight = 0.9f;
        [Tooltip("Wood style: how far the balusters reach up into the handrail.")]
        public float balusterOverlap = 0.05f;
        [Tooltip("Wood style: how far in from the stair's edge the railing stands.")]
        public float railInset = 0.06f;
        [Tooltip("Wood style: how far the newel posts rise above the handrail.")]
        public float postExtra = 0.12f;
        public string carpetMaterial = ArchKeys.StairCarpet;
        public string woodMaterial = ArchKeys.StairWood;
        public string paintMaterial = ArchKeys.StairPaint;
    }

    [Serializable]
    public class ArchLevel
    {
        public string id;
        public string name = "Ground Floor";
        [Tooltip("Floor height of this level above the building origin.")]
        public float elevation;
        [Tooltip("Floor-to-ceiling height. On an attic: the flat ceiling height where the roof is higher (rooms with Ceiling off stay open to the roof).")]
        public float height = 2.7f;
        [Tooltip("Attic: sits on the floor below, under the roof. Walls are cut to the underside of the roofs above it.")]
        public bool attic;
        public List<ArchWall> walls = new List<ArchWall>();
        public List<ArchRoom> rooms = new List<ArchRoom>();
        public List<ArchColumn> columns = new List<ArchColumn>();
        public List<ArchStairs> stairs = new List<ArchStairs>();
        public List<ArchRailing> railings = new List<ArchRailing>();
    }

    /// <summary>
    /// A level railing (a balustrade) along a line on the floor, e.g. round a stair opening: a newel post at every
    /// point, turned balusters between them and a handrail on top, all from the stair kit, so it matches the wooden
    /// stairs. It also gets an invisible collision wall up to the handrail, so nobody walks or falls through it.
    /// </summary>
    [Serializable]
    public class ArchRailing
    {
        public string id;
        [Tooltip("The railing's line on the floor (plan x, z). Open: the ends get posts too.")]
        public List<Vector2> points = new List<Vector2>();
        public bool closed;
        [Tooltip("Height of the handrail's underside above the floor.")]
        public float height = 0.9f;
        [Tooltip("Baluster spacing along the rail, centre to centre.")]
        public float spacing = 0.2f;
        public float balusterOverlap = 0.05f;
        [Tooltip("How far the newel posts stand above the handrail.")]
        public float postExtra = 0.12f;
        [Tooltip("Offset of the railing bottom from the level floor.")]
        public float baseOffset;
        public ArchStairKit kit;
        public string material = ArchKeys.StairWood;
    }

    [Serializable]
    public class ArchRoof
    {
        public string id;
        public RoofType type = RoofType.Gable;
        public Vector2 center;
        [Tooltip("Footprint measured at the wall lines. x = across the slope, y = along the ridge (before rotation).")]
        public Vector2 size = new Vector2(6, 8);
        [Tooltip("Degrees around Y.")]
        public float rotation;
        [Tooltip("Height of the roof underside at the wall line, above the building origin.")]
        public float baseHeight = 2.7f;
        public float pitch = 30f;
        public float overhang = 0.4f;
        public float thickness = 0.15f;
        [Tooltip("Close the triangular gable / shed ends with wall.")]
        public bool infill = true;
        [Tooltip("Pushes the infill out from the footprint line so it sits flush with the outer wall face (half the wall thickness).")]
        public float infillOutset = 0.1f;
        public string material = ArchKeys.Roof;
        public string soffitMaterial = ArchKeys.Trim;
        public string infillMaterial = ArchKeys.Exterior;
    }

    [Serializable]
    public class ArchBuildingData
    {
        public List<ArchLevel> levels = new List<ArchLevel>();
        public List<ArchRoof> roofs = new List<ArchRoof>();
        [Tooltip("Stone plinth under the exterior walls of the lowest storey, from its floor down past the ground, so the " +
                 "building never shows a gap underneath. Ground-level slabs (porches) go down as far too.")]
        public bool foundation = true;
        [Tooltip("How far the foundation goes below the building origin (the ground). Deeper hides more slope.")]
        [Min(0f)] public float foundationDepth = 0.6f;
        [Tooltip("How far the plinth stands out from the outer wall face.")]
        [Min(0f)] public float foundationOutset = 0.05f;
    }
}
