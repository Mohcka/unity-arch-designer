using System;
using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>
    /// A parametric building. Holds the design data and regenerates its meshes into a "Generated" child.
    /// The generated objects are plain MeshFilter/MeshRenderer/MeshCollider, so the building keeps working
    /// if this component is stripped (e.g. by a VRChat world upload) or the building is baked.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Arch Designer/Arch Building")]
    public class ArchBuilding : MonoBehaviour
    {
        public const string GeneratedName = "Generated";

        public ArchBuildingData data = new ArchBuildingData();
        public List<ArchMaterialSlot> palette = new List<ArchMaterialSlot>();
        public MeshGrouping grouping = MeshGrouping.PerLevelAndCategory;
        public bool generateColliders = true;
        [Tooltip("Mark generated objects static (batching, occlusion, lightmapping).")]
        public bool markStatic = true;
        [SerializeField] int idCounter;

        /// <summary>Editor-only cutaway: walls are cut at this height. Never serialized.</summary>
        [NonSerialized] public float previewWallClamp;

        /// <summary>Set by the editor so opening prefabs stay linked prefab instances.</summary>
        public static Func<GameObject, Transform, GameObject> PrefabInstantiator;
        /// <summary>Set by the editor to fill missing palette entries with material assets.</summary>
        public static Action<ArchBuilding> PaletteProvider;

        static Material fallback;

        public string NextId(string prefix) => prefix + (++idCounter);

        public ArchLevel GetLevel(int index)
        {
            if (data.levels.Count == 0) data.levels.Add(new ArchLevel { id = NextId("L") });
            return data.levels[Mathf.Clamp(index, 0, data.levels.Count - 1)];
        }

        public Material GetMaterial(string key)
        {
            foreach (var s in palette)
                if (s.key == key && s.material != null) return s.material;
            if (fallback == null)
            {
                var shader = Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
                fallback = new Material(shader) { name = "Arch Fallback", hideFlags = HideFlags.DontSave };
            }
            return fallback;
        }

        public void SetMaterial(string key, Material material)
        {
            foreach (var s in palette)
                if (s.key == key) { s.material = material; return; }
            palette.Add(new ArchMaterialSlot { key = key, material = material });
        }

        public Transform GeneratedRoot
        {
            get
            {
                var t = transform.Find(GeneratedName);
                if (t == null)
                {
                    t = new GameObject(GeneratedName).transform;
                    t.SetParent(transform, false);
                }
                return t;
            }
        }

        public static string PartName(int level, ArchCategory category) => level < 0 ? "Roof" : "L" + level + "_" + category;

        /// <summary>Parses a generated object's name back to (level, category). Level -1 = roof.</summary>
        public static bool ParsePartName(string name, out int level, out ArchCategory category)
        {
            level = -1; category = ArchCategory.Roof;
            if (name == "Roof") return true;
            int us = name.IndexOf('_');
            if (us < 2 || name[0] != 'L') return false;
            return int.TryParse(name.Substring(1, us - 1), out level) && Enum.TryParse(name.Substring(us + 1), out category);
        }

        static void Kill(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        public void ClearGenerated()
        {
            var root = GeneratedRoot;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                if (mf.sharedMesh != null && mf.sharedMesh.name.StartsWith("Arch_")) Kill(mf.sharedMesh);
            for (int i = root.childCount - 1; i >= 0; i--)
            {
                var child = root.GetChild(i).gameObject;
                if (Application.isPlaying) { child.transform.SetParent(null); Destroy(child); }
                else DestroyImmediate(child);
            }
        }

        /// <summary>Regenerates all meshes from the data.</summary>
        public void Rebuild()
        {
            PaletteProvider?.Invoke(this);
            ClearGenerated();
            var root = GeneratedRoot;
            var result = ArchGenerator.Generate(data, previewWallClamp);

            if (grouping == MeshGrouping.SingleMesh) result = Merge(result);

            foreach (var o in result.outputs)
            {
                if (o.data.IsEmpty) continue;
                string partName = o.category == ArchCategory.Collision ? PartName(o.level, o.category)
                    : grouping == MeshGrouping.SingleMesh ? "Building" : PartName(o.level, o.category);
                if (o.category == ArchCategory.Collision && !generateColliders) continue;
                var go = new GameObject(partName);
                go.transform.SetParent(root, false);
                go.layer = gameObject.layer;
                var mesh = o.data.ToMesh("Arch_" + name + "_" + partName);
                if (o.category == ArchCategory.Collision)
                {
                    // Collision only: no renderer, so it costs nothing to draw.
                    go.AddComponent<MeshCollider>().sharedMesh = mesh;
                    go.isStatic = markStatic;
                    continue;
                }
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mats = new Material[o.data.keys.Count];
                for (int i = 0; i < mats.Length; i++) mats[i] = GetMaterial(o.data.keys[i]);
                go.AddComponent<MeshRenderer>().sharedMaterials = mats;
                bool solid = o.category != ArchCategory.Fixtures;
                if (generateColliders && solid) go.AddComponent<MeshCollider>().sharedMesh = mesh;
                go.isStatic = markStatic;
            }

            foreach (var p in result.prefabs)
            {
                if (p.prefab == null) continue;
                GameObject inst = PrefabInstantiator != null ? PrefabInstantiator(p.prefab, root) : Instantiate(p.prefab, root);
                if (inst == null) continue;
                inst.name = "Fixture_" + p.name;
                inst.transform.SetParent(root, false);
                inst.transform.localPosition = p.position;
                inst.transform.localRotation = p.rotation;
            }
        }

        static ArchGenResult Merge(ArchGenResult src)
        {
            var merged = new ArchGenResult();
            merged.prefabs.AddRange(src.prefabs);
            var target = merged.Get(0, ArchCategory.Walls);
            var corner = new Vector3[4];
            foreach (var o in src.outputs)
            {
                if (o.category == ArchCategory.Collision) { merged.outputs.Add(o); continue; } // stays invisible
                // Re-emit every triangle; keeps the merge independent of ArchMeshData internals.
                var mesh = o.data.ToMesh("tmp");
                var v = mesh.vertices;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var t = mesh.GetTriangles(s);
                    for (int i = 0; i < t.Length; i += 3)
                    {
                        Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                        target.Fan(o.data.keys[s], new[] { a, b, c }, Vector3.Cross(b - a, c - a));
                    }
                }
                Kill(mesh);
            }
            return merged;
        }
    }
}
