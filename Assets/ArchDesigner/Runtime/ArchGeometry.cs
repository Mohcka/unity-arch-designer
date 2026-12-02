using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner
{
    /// <summary>2D plan helpers. Plan space: Vector2(x, y) == local (X, Z).</summary>
    public static class ArchGeometry
    {
        public const float Eps = 0.002f;

        public static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        public static Vector3 To3(Vector2 p, float y) => new Vector3(p.x, y, p.y);
        public static Vector2 To2(Vector3 p) => new Vector2(p.x, p.z);

        /// <summary>Plan direction of local +Z after rotating by degrees around Y.</summary>
        public static Vector2 Forward(float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
        }

        /// <summary>Plan direction of local +X after rotating by degrees around Y.</summary>
        public static Vector2 Right(float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(r), -Mathf.Sin(r));
        }

        public static float SignedArea(IList<Vector2> pts)
        {
            float a = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector2 p = pts[i], q = pts[(i + 1) % pts.Count];
                a += p.x * q.y - q.x * p.y;
            }
            return a * 0.5f;
        }

        public static Vector2 Centroid(IList<Vector2> pts)
        {
            Vector2 c = Vector2.zero;
            for (int i = 0; i < pts.Count; i++) c += pts[i];
            return pts.Count > 0 ? c / pts.Count : c;
        }

        public static bool PointInPolygon(Vector2 p, IList<Vector2> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 a = poly[i], b = poly[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>Distance from p to segment ab. t is the 0..1 parameter of the closest point.</summary>
        public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
        {
            Vector2 ab = b - a;
            float len2 = ab.sqrMagnitude;
            t = len2 < 1e-10f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
            return Vector2.Distance(p, a + ab * t);
        }

        static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(b - a, p - a), d2 = Cross(c - b, p - b), d3 = Cross(a - c, p - c);
            return d1 >= 0 && d2 >= 0 && d3 >= 0;
        }

        /// <summary>Ear clipping triangulation of a simple polygon. Returns indices into pts.</summary>
        public static List<int> Triangulate(IList<Vector2> pts)
        {
            var result = new List<int>();
            int n = pts.Count;
            if (n < 3) return result;
            var idx = new List<int>(n);
            if (SignedArea(pts) > 0) for (int i = 0; i < n; i++) idx.Add(i);
            else for (int i = n - 1; i >= 0; i--) idx.Add(i);

            int guard = 0;
            while (idx.Count > 3 && guard++ < 20000)
            {
                bool clipped = false;
                int m = idx.Count;
                for (int i = 0; i < m; i++)
                {
                    int i0 = idx[(i + m - 1) % m], i1 = idx[i], i2 = idx[(i + 1) % m];
                    Vector2 a = pts[i0], b = pts[i1], c = pts[i2];
                    if (Cross(b - a, c - b) <= 1e-7f) continue;
                    bool blocked = false;
                    for (int k = 0; k < m; k++)
                    {
                        int j = idx[k];
                        if (j == i0 || j == i1 || j == i2) continue;
                        Vector2 q = pts[j];
                        if ((q - a).sqrMagnitude < 1e-10f || (q - b).sqrMagnitude < 1e-10f || (q - c).sqrMagnitude < 1e-10f) continue;
                        if (PointInTriangle(q, a, b, c)) { blocked = true; break; }
                    }
                    if (blocked) continue;
                    result.Add(i0); result.Add(i1); result.Add(i2);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (clipped) continue;
                // No ear: drop a collinear / degenerate vertex and retry.
                bool removed = false;
                for (int i = 0; i < m; i++)
                {
                    Vector2 a = pts[idx[(i + m - 1) % m]], b = pts[idx[i]], c = pts[idx[(i + 1) % m]];
                    if (Mathf.Abs(Cross(b - a, c - b)) <= 1e-7f) { idx.RemoveAt(i); removed = true; break; }
                }
                if (!removed) break;
            }
            if (idx.Count == 3 && Mathf.Abs(Cross(pts[idx[1]] - pts[idx[0]], pts[idx[2]] - pts[idx[1]])) > 1e-7f)
            {
                result.Add(idx[0]); result.Add(idx[1]); result.Add(idx[2]);
            }
            return result;
        }
    }

    /// <summary>Accumulates geometry for one output mesh, split into submeshes by palette key.</summary>
    public class ArchMeshData
    {
        public readonly List<Vector3> verts = new List<Vector3>();
        public readonly List<Vector3> normals = new List<Vector3>();
        public readonly List<Vector2> uvs = new List<Vector2>();
        public readonly List<string> keys = new List<string>();
        readonly Dictionary<string, List<int>> tris = new Dictionary<string, List<int>>();

        public bool IsEmpty => verts.Count == 0;

        List<int> Tris(string key)
        {
            if (string.IsNullOrEmpty(key)) key = ArchKeys.Trim;
            if (!tris.TryGetValue(key, out var list))
            {
                list = new List<int>();
                tris[key] = list;
                keys.Add(key);
            }
            return list;
        }

        int Add(Vector3 p, Vector3 n)
        {
            // World-scale planar UVs: 1 UV unit = 1 metre, continuous across neighbouring faces.
            Vector2 uv;
            if (Mathf.Abs(n.y) > 0.999f) uv = new Vector2(p.x, p.z);
            else
            {
                Vector3 t = Vector3.Cross(Vector3.up, n).normalized;
                Vector3 b = Vector3.Cross(n, t);
                uv = new Vector2(Vector3.Dot(p, t), Vector3.Dot(p, b));
            }
            verts.Add(p); normals.Add(n); uvs.Add(uv);
            return verts.Count - 1;
        }

        public void Quad(string key, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 facing)
        {
            Vector3 n = Vector3.Cross(p1 - p0, p3 - p0);
            if (n.sqrMagnitude < 1e-12f) n = Vector3.Cross(p2 - p1, p3 - p1);
            if (n.sqrMagnitude < 1e-12f) return;
            n.Normalize();
            if (Vector3.Dot(n, facing) < 0) { var t = p1; p1 = p3; p3 = t; n = -n; }
            var list = Tris(key);
            int i = Add(p0, n); Add(p1, n); Add(p2, n); Add(p3, n);
            list.Add(i); list.Add(i + 1); list.Add(i + 2);
            list.Add(i); list.Add(i + 2); list.Add(i + 3);
        }

        /// <summary>Convex planar polygon.</summary>
        public void Fan(string key, IList<Vector3> pts, Vector3 facing)
        {
            if (pts.Count < 3) return;
            Vector3 n = Vector3.zero;
            for (int i = 1; i < pts.Count - 1; i++) n += Vector3.Cross(pts[i] - pts[0], pts[i + 1] - pts[0]);
            if (n.sqrMagnitude < 1e-12f) return;
            n.Normalize();
            bool flip = Vector3.Dot(n, facing) < 0;
            if (flip) n = -n;
            var list = Tris(key);
            int b = verts.Count;
            for (int i = 0; i < pts.Count; i++) Add(pts[i], n);
            for (int i = 1; i < pts.Count - 1; i++)
            {
                list.Add(b);
                if (flip) { list.Add(b + i + 1); list.Add(b + i); }
                else { list.Add(b + i); list.Add(b + i + 1); }
            }
        }

        /// <summary>Horizontal simple polygon (may be concave) at height y.</summary>
        public void Flat(string key, IList<Vector2> poly, float y, bool faceUp)
        {
            var t = ArchGeometry.Triangulate(poly);
            if (t.Count == 0) return;
            Vector3 n = faceUp ? Vector3.up : Vector3.down;
            var list = Tris(key);
            int b = verts.Count;
            for (int i = 0; i < poly.Count; i++) Add(ArchGeometry.To3(poly[i], y), n);
            // Triangulate returns counter-clockwise triangles in plan, which face down in Unity.
            for (int i = 0; i < t.Count; i += 3)
            {
                list.Add(b + t[i]);
                if (faceUp) { list.Add(b + t[i + 2]); list.Add(b + t[i + 1]); }
                else { list.Add(b + t[i + 1]); list.Add(b + t[i + 2]); }
            }
        }

        /// <summary>Oriented box. hx/hy/hz are half-extent vectors along the box axes.</summary>
        public void Box(string key, Vector3 c, Vector3 hx, Vector3 hy, Vector3 hz, bool bottom = true)
        {
            Quad(key, c + hx - hy - hz, c + hx + hy - hz, c + hx + hy + hz, c + hx - hy + hz, hx);
            Quad(key, c - hx - hy - hz, c - hx + hy - hz, c - hx + hy + hz, c - hx - hy + hz, -hx);
            Quad(key, c + hz - hy - hx, c + hz + hy - hx, c + hz + hy + hx, c + hz - hy + hx, hz);
            Quad(key, c - hz - hy - hx, c - hz + hy - hx, c - hz + hy + hx, c - hz - hy + hx, -hz);
            Quad(key, c + hy - hx - hz, c + hy + hx - hz, c + hy + hx + hz, c + hy - hx + hz, hy);
            if (bottom) Quad(key, c - hy - hx - hz, c - hy + hx - hz, c - hy + hx + hz, c - hy - hx + hz, -hy);
        }

        /// <summary>Adds ready-made triangles with their own normals and UVs (copied meshes, sloped boards).</summary>
        public void Append(string key, IList<Vector3> v, IList<Vector3> n, IList<Vector2> uv, IList<int> triangles)
        {
            var list = Tris(key);
            int b = verts.Count;
            for (int i = 0; i < v.Count; i++) { verts.Add(v[i]); normals.Add(n[i]); uvs.Add(uv[i]); }
            for (int i = 0; i < triangles.Count; i++) list.Add(b + triangles[i]);
        }

        public Mesh ToMesh(string name)
        {
            var mesh = new Mesh { name = name };
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = keys.Count;
            for (int i = 0; i < keys.Count; i++) mesh.SetTriangles(tris[keys[i]], i);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }
    }
}
