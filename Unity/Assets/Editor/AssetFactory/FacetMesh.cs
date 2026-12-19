using System;
using System.Collections.Generic;
using UnityEngine;

namespace ReWorld.Art.Editor
{
    /// <summary>Flat, vertex-colored geometry. A model's static parts share one renderer.</summary>
    internal sealed class FacetMesh
    {
        private readonly List<Vector3> positions = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Color32> colors = new List<Color32>();
        private readonly List<int> indices = new List<int>();
        private readonly List<Vector4> surfaceCoordinates = new List<Vector4>();
        private Func<Vector3, Vector4> surface;
        private bool hasSurface;
        private Matrix4x4 frame = Matrix4x4.identity;

        internal static Color Hex(string rgb)
        {
            if (!ColorUtility.TryParseHtmlString("#" + rgb.TrimStart('#'), out var color))
                throw new ArgumentException("Invalid color " + rgb);
            return color;
        }

        internal void At(Vector3 offset, float yaw, Action action)
        {
            var previous = frame;
            frame *= Matrix4x4.TRS(offset, Quaternion.Euler(0, yaw, 0), Vector3.one);
            try { action(); }
            finally { frame = previous; }
        }

        // Water fields use coordinates from the current model space, even inside a rotated sub-model.
        internal void OnSurface(Func<Vector3, Vector4> coordinates, Action draw)
        {
            var previous = surface;
            surface = coordinates;
            hasSurface = true;
            try { draw(); }
            finally { surface = previous; }
        }

        internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Color color)
        {
            var uvA = surface?.Invoke(a) ?? Vector4.zero;
            var uvB = surface?.Invoke(b) ?? Vector4.zero;
            var uvC = surface?.Invoke(c) ?? Vector4.zero;
            a = frame.MultiplyPoint3x4(a);
            b = frame.MultiplyPoint3x4(b);
            c = frame.MultiplyPoint3x4(c);
            var normal = Vector3.Cross(b - a, c - a);
            if (normal.sqrMagnitude < 0.0000000001f) return;
            normal.Normalize();
            Color32 encoded = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
            Vertex(a, uvA); Vertex(b, uvB); Vertex(c, uvC);
            void Vertex(Vector3 point, Vector4 coordinates)
            {
                indices.Add(positions.Count);
                positions.Add(point); normals.Add(normal); colors.Add(encoded); surfaceCoordinates.Add(coordinates);
            }
        }

        internal void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
        {
            Triangle(a, b, c, color); Triangle(a, c, d, color);
        }

        // All helpers orient exterior faces consistently for correct backface culling and light.
        internal void Out(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, Color color)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) >= 0) Triangle(a, b, c, color);
            else Triangle(a, c, b, color);
        }

        internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward, Color color)
        {
            Out(a, b, c, outward, color); Out(a, c, d, outward, color);
        }

        internal void Box(Vector3 center, Vector3 size, Color color)
        {
            var h = size * .5f;
            var a = center + new Vector3(-h.x, -h.y, -h.z);
            var b = center + new Vector3(h.x, -h.y, -h.z);
            var c = center + new Vector3(h.x, -h.y, h.z);
            var d = center + new Vector3(-h.x, -h.y, h.z);
            var up = Vector3.up * size.y;
            Quad(a, b, c, d, Vector3.down, color); Quad(a + up, b + up, c + up, d + up, Vector3.up, color);
            Quad(a, b, b + up, a + up, Vector3.back, color); Quad(b, c, c + up, b + up, Vector3.right, color);
            Quad(c, d, d + up, c + up, Vector3.forward, color); Quad(d, a, a + up, d + up, Vector3.left, color);
        }

        internal void Tube(Vector3 start, Vector3 end, float bottom, float top, Color color, int sides = 7)
        {
            var axis = (end - start).normalized;
            var u = Vector3.Cross(axis, Mathf.Abs(axis.y) < .95f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(axis, u);
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2 / sides, b = (i + 1) * Mathf.PI * 2 / sides;
                var da = u * Mathf.Cos(a) + v * Mathf.Sin(a);
                var db = u * Mathf.Cos(b) + v * Mathf.Sin(b);
                var baseA = start + da * bottom;
                var baseB = start + db * bottom;
                var capA = end + da * top;
                var capB = end + db * top;
                Quad(baseA, baseB, capB, capA, da + db, color);
                if (bottom > 0) Out(baseA, baseB, start, -axis, color);
                if (top > 0) Out(capA, capB, end, axis, color);
            }
        }

        internal void Orb(Vector3 center, Vector3 radius, Color color, int sides = 8, int bands = 4, System.Random noise = null)
        {
            var rings = new Vector3[bands + 1, sides];
            for (int r = 0; r <= bands; r++)
            {
                float lat = r * Mathf.PI / bands;
                for (int i = 0; i < sides; i++)
                {
                    float a = (i + (r % 2) * .38f) * Mathf.PI * 2 / sides;
                    float variance = noise == null || r == 0 || r == bands ? 1f : .86f + (float)noise.NextDouble() * .24f;
                    var point = new Vector3(Mathf.Cos(a) * Mathf.Sin(lat), Mathf.Cos(lat), Mathf.Sin(a) * Mathf.Sin(lat));
                    rings[r, i] = center + Vector3.Scale(point * variance, radius);
                }
            }
            for (int r = 0; r < bands; r++)
                for (int i = 0; i < sides; i++)
                {
                    int j = (i + 1) % sides;
                    var a = rings[r, i]; var b = rings[r, j]; var c = rings[r + 1, j]; var d = rings[r + 1, i];
                    Quad(a, b, c, d, (a + b + c + d) * .25f - center, color);
                }
        }

        internal void Ring(Vector3 center, float x, float z, float width, Color color, int sides = 16, int first = 0, int? count = null)
        {
            for (int i = first; i < first + (count ?? sides); i++)
            {
                float a = i * Mathf.PI * 2 / sides, b = (i + 1) * Mathf.PI * 2 / sides;
                Vector3 Point(float angle, float inset) =>
                    center + new Vector3((x - inset) * Mathf.Cos(angle), 0, (z - inset) * Mathf.Sin(angle));
                Quad(Point(a, 0), Point(b, 0), Point(b, width), Point(a, width), Vector3.up, color);
            }
        }

        internal Mesh Build(string name)
        {
            var model = new Mesh { name = name };
            if (positions.Count > 65535) model.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            model.SetVertices(positions); model.SetNormals(normals); model.SetColors(colors);
            if (hasSurface) model.SetUVs(1, surfaceCoordinates);
            model.SetTriangles(indices, 0);
            model.RecalculateBounds();
            return model;
        }
    }
}
