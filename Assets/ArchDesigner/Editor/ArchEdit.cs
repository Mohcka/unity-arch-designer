using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace ArchDesigner.Editor
{
    /// <summary>Editor entry points: creating buildings, undo-safe edits, default materials, JSON, baking.</summary>
    [InitializeOnLoad]
    public static class ArchEdit
    {
        public const string Root = "Assets/ArchDesigner";
        public const string MaterialFolder = Root + "/Materials";
        public const string BakedFolder = Root + "/Baked";

        static readonly Dictionary<string, Color> DefaultColors = new Dictionary<string, Color>
        {
            { ArchKeys.Exterior, new Color(0.84f, 0.80f, 0.71f) },
            { ArchKeys.Interior, new Color(0.93f, 0.92f, 0.88f) },
            { ArchKeys.Floor, new Color(0.56f, 0.41f, 0.27f) },
            { ArchKeys.Ceiling, new Color(0.96f, 0.96f, 0.96f) },
            { ArchKeys.Roof, new Color(0.27f, 0.22f, 0.22f) },
            { ArchKeys.Trim, new Color(0.97f, 0.97f, 0.96f) },
            { ArchKeys.Glass, new Color(0.62f, 0.80f, 0.90f, 0.3f) },
            { ArchKeys.Door, new Color(0.40f, 0.24f, 0.14f) },
            { ArchKeys.Foundation, new Color(0.55f, 0.55f, 0.54f) },
            { ArchKeys.WallTop, new Color(0.13f, 0.13f, 0.15f) },
            { ArchKeys.StairCarpet, new Color(0.45f, 0.08f, 0.10f) },
            { ArchKeys.StairWood, new Color(0.42f, 0.24f, 0.13f) },
            { ArchKeys.StairPaint, new Color(0.75f, 0.68f, 0.55f) },
        };

        static ArchEdit()
        {
            ArchBuilding.PaletteProvider = EnsurePalette;
            ArchBuilding.PrefabInstantiator = (prefab, parent) => PrefabUtility.InstantiatePrefab(prefab, parent) as GameObject;
            Undo.undoRedoPerformed += () =>
            {
                foreach (var b in UnityEngine.Object.FindObjectsByType<ArchBuilding>(FindObjectsSortMode.None))
                    Rebuild(b);
                SceneView.RepaintAll();
            };
        }

        // ------------------------------------------------------------------ edits

        /// <summary>Runs an edit with undo, then regenerates the building.</summary>
        public static void Mutate(ArchBuilding b, string label, Action edit)
        {
            Undo.RecordObjects(new UnityEngine.Object[] { b, ArchSelectionState.Instance }, label);
            edit();
            Rebuild(b);
            EditorUtility.SetDirty(b);
            if (!Application.isPlaying) EditorSceneManager.MarkSceneDirty(b.gameObject.scene);
        }

        public static void Rebuild(ArchBuilding b)
        {
            b.Rebuild();
            ArchDesignMode.AfterRebuild(b);
        }

        [MenuItem("GameObject/Arch Designer/Building", false, 10)]
        [MenuItem("Tools/Arch Designer/New Building")]
        static void CreateMenu()
        {
            var b = Create("Building", Vector3.zero);
            Selection.activeGameObject = b.gameObject;
            ArchDesignMode.Enter(b);
        }

        public static ArchBuilding Create(string name, Vector3 position)
        {
            var go = new GameObject(string.IsNullOrEmpty(name) ? "Building" : name);
            Undo.RegisterCreatedObjectUndo(go, "Create Building");
            go.transform.position = position;
            var b = go.AddComponent<ArchBuilding>();
            b.GetLevel(0);
            EnsurePalette(b);
            return b;
        }

        /// <summary>Picks a building: by name, else design-mode target, else selection, else the only one in the scene.</summary>
        public static ArchBuilding Resolve(string name = null)
        {
            var all = UnityEngine.Object.FindObjectsByType<ArchBuilding>(FindObjectsSortMode.None);
            if (!string.IsNullOrEmpty(name))
            {
                foreach (var b in all) if (b.name == name) return b;
                return null;
            }
            if (ArchDesignMode.Active && ArchDesignMode.Target != null) return ArchDesignMode.Target;
            if (Selection.activeGameObject != null)
            {
                var sel = Selection.activeGameObject.GetComponentInParent<ArchBuilding>();
                if (sel != null) return sel;
            }
            return all.Length > 0 ? all[0] : null;
        }

        // ------------------------------------------------------------------ materials

        static bool IsUrp => GraphicsSettings.currentRenderPipeline != null;

        public static Material CreateMaterial(string assetName, Color color, Texture2D texture = null)
        {
            Directory.CreateDirectory(MaterialFolder);
            string path = MaterialFolder + "/" + assetName + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool isNew = mat == null;
            if (isNew)
            {
                var shader = Shader.Find(IsUrp ? "Universal Render Pipeline/Lit" : "Standard");
                mat = new Material(shader != null ? shader : Shader.Find("Standard"));
            }
            mat.color = color;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (texture != null) mat.mainTexture = texture;
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", color.a < 1 ? 0.9f : 0.15f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", color.a < 1 ? 0.9f : 0.15f);
            if (color.a < 1f) MakeTransparent(mat);
            if (isNew) AssetDatabase.CreateAsset(mat, path); else EditorUtility.SetDirty(mat);
            return mat;
        }

        static void MakeTransparent(Material mat)
        {
            if (mat.HasProperty("_Surface"))
            {
                mat.SetFloat("_Surface", 1);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            if (mat.HasProperty("_Mode")) mat.SetFloat("_Mode", 3);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetInt("_SrcBlend", (int)BlendMode.One);
            mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.DisableKeyword("_ALPHABLEND_ON");
            mat.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.renderQueue = (int)RenderQueue.Transparent;
        }

        /// <summary>Gives every well-known palette key a material asset if it has none.</summary>
        public static void EnsurePalette(ArchBuilding b)
        {
            foreach (string key in ArchKeys.All)
            {
                bool has = false;
                foreach (var s in b.palette) if (s.key == key && s.material != null) { has = true; break; }
                if (has) continue;
                string path = MaterialFolder + "/Arch_" + key + ".mat";
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null) mat = CreateMaterial("Arch_" + key, DefaultColors[key]);
                b.SetMaterial(key, mat);
                EditorUtility.SetDirty(b);
            }
        }

        // ------------------------------------------------------------------ json

        public static string ToJson(ArchBuilding b) => JsonUtility.ToJson(b.data, true);

        public static void FromJson(ArchBuilding b, string json)
        {
            Mutate(b, "Import Building JSON", () =>
            {
                var d = new ArchBuildingData();
                JsonUtility.FromJsonOverwrite(json, d);
                b.data = d;
            });
        }

        // ------------------------------------------------------------------ baking

        /// <summary>
        /// Writes the generated meshes to assets (with lightmap UVs), builds a script-free prefab from them and
        /// swaps it into the scene. The parametric original is kept, deactivated and tagged EditorOnly.
        /// </summary>
        public static GameObject Bake(ArchBuilding b, bool lightmapUVs = true)
        {
            float clamp = b.previewWallClamp;
            b.previewWallClamp = 0;
            b.Rebuild();

            string folder = BakedFolder + "/" + b.name;
            Directory.CreateDirectory(folder);
            var baked = new GameObject(b.name + " (Baked)");
            baked.transform.SetPositionAndRotation(b.transform.position, b.transform.rotation);
            baked.transform.localScale = b.transform.lossyScale;

            foreach (Transform child in b.GeneratedRoot)
            {
                var copy = UnityEngine.Object.Instantiate(child.gameObject, baked.transform, false);
                copy.name = child.name;
                var mf = copy.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null && !AssetDatabase.Contains(mf.sharedMesh))
                {
                    var mesh = UnityEngine.Object.Instantiate(mf.sharedMesh);
                    mesh.name = child.name;
                    if (lightmapUVs) Unwrapping.GenerateSecondaryUVSet(mesh);
                    MeshUtility.Optimize(mesh);
                    string meshPath = folder + "/" + child.name + ".asset";
                    AssetDatabase.DeleteAsset(meshPath);
                    AssetDatabase.CreateAsset(mesh, meshPath);
                    mf.sharedMesh = mesh;
                    var mc = copy.GetComponent<MeshCollider>();
                    if (mc != null) mc.sharedMesh = mesh;
                }
                // Glass and fixtures should be culled by occluders but must not occlude themselves.
                var flags = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic;
                bool occluder = ArchBuilding.ParsePartName(child.name, out _, out var cat)
                    && (cat == ArchCategory.Walls || cat == ArchCategory.Floors || cat == ArchCategory.Ceilings || cat == ArchCategory.Roof);
                if (occluder) flags |= StaticEditorFlags.OccluderStatic;
                GameObjectUtility.SetStaticEditorFlags(copy, flags);
            }

            string prefabPath = folder + "/" + b.name + ".prefab";
            var prefab = PrefabUtility.SaveAsPrefabAssetAndConnect(baked, prefabPath, InteractionMode.AutomatedAction);
            Undo.RegisterCreatedObjectUndo(baked, "Bake Building");
            Undo.RecordObject(b.gameObject, "Bake Building");
            b.gameObject.tag = "EditorOnly";
            b.gameObject.SetActive(false);
            b.previewWallClamp = clamp;
            AssetDatabase.SaveAssets();
            EditorGUIUtility.PingObject(prefab);
            return baked;
        }
    }
}
