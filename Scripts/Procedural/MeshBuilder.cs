using System.Collections.Generic;
using Godot;

namespace Banknote.Procedural;

/// <summary>
/// Tiny flat-shaded, vertex-coloured mesh builder for stylized low-poly placeholder art.
/// Every triangle gets its own vertices so normals stay faceted.
/// Input triangles are counter-clockwise when seen from the front; Godot wants clockwise, so we flip on emit.
/// </summary>
public sealed class MeshBuilder
{
    readonly List<Vector3> _verts = new();
    readonly List<Vector3> _normals = new();
    readonly List<Color> _colors = new();

    public int VertexCount => _verts.Count;

    public void Tri(Vector3 a, Vector3 b, Vector3 c, Color col)
    {
        var n = (b - a).Cross(c - a);
        if (n.LengthSquared() < 1e-14f) return;
        n = n.Normalized();
        Emit(a, n, col);
        Emit(c, n, col);
        Emit(b, n, col);
    }

    /// <summary>Triangle whose normal is forced to point away from <paramref name="inside"/>.</summary>
    public void TriOutward(Vector3 a, Vector3 b, Vector3 c, Color col, Vector3 inside)
    {
        var n = (b - a).Cross(c - a);
        var center = (a + b + c) / 3f;
        if (n.Dot(center - inside) < 0f) Tri(a, c, b, col);
        else Tri(a, b, c, col);
    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col)
    {
        Tri(a, b, c, col);
        Tri(a, c, d, col);
    }

    public void QuadOutward(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, Vector3 inside)
    {
        TriOutward(a, b, c, col, inside);
        TriOutward(a, c, d, col, inside);
    }

    /// <summary>Axis-aligned (in its own basis) box.</summary>
    public void Box(Vector3 center, Vector3 size, Color col, Basis? basis = null)
    {
        var b = basis ?? Basis.Identity;
        var h = size * 0.5f;
        Vector3 P(float x, float y, float z) => center + b * new Vector3(x * h.X, y * h.Y, z * h.Z);
        var p = new[]
        {
            P(-1, -1, -1), P(1, -1, -1), P(1, 1, -1), P(-1, 1, -1),
            P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1),
        };
        QuadOutward(p[0], p[1], p[2], p[3], col, center); // -Z
        QuadOutward(p[4], p[5], p[6], p[7], col, center); // +Z
        QuadOutward(p[0], p[4], p[7], p[3], col, center); // -X
        QuadOutward(p[1], p[5], p[6], p[2], col, center); // +X
        QuadOutward(p[3], p[2], p[6], p[7], col, center); // +Y
        QuadOutward(p[0], p[1], p[5], p[4], col, center); // -Y
    }

    /// <summary>Cylinder from a to b.</summary>
    public void Cylinder(Vector3 a, Vector3 b, float radius, int segments, Color col, bool caps = true, float radiusB = -1f)
    {
        if (radiusB < 0f) radiusB = radius;
        var axis = (b - a).Normalized();
        var u = Mathf.Abs(axis.Y) < 0.95f ? axis.Cross(Vector3.Up).Normalized() : axis.Cross(Vector3.Right).Normalized();
        var v = axis.Cross(u).Normalized();
        var mid = (a + b) * 0.5f;
        for (int i = 0; i < segments; i++)
        {
            float t0 = Mathf.Tau * i / segments, t1 = Mathf.Tau * (i + 1) / segments;
            var d0 = u * Mathf.Cos(t0) + v * Mathf.Sin(t0);
            var d1 = u * Mathf.Cos(t1) + v * Mathf.Sin(t1);
            var a0 = a + d0 * radius; var a1 = a + d1 * radius;
            var b0 = b + d0 * radiusB; var b1 = b + d1 * radiusB;
            QuadOutward(a0, a1, b1, b0, col, mid);
            if (caps)
            {
                if (radius > 0f) TriOutward(a, a1, a0, col, mid);
                if (radiusB > 0f) TriOutward(b, b0, b1, col, mid);
            }
        }
    }

    /// <summary>Gable roof prism: base rectangle centered at <paramref name="baseCenter"/>, ridge along local X.</summary>
    public void Gable(Vector3 baseCenter, Vector3 size, Color roof, Color gable, Basis? basis = null)
    {
        var b = basis ?? Basis.Identity;
        var h = size * 0.5f;
        Vector3 P(float x, float y, float z) => baseCenter + b * new Vector3(x, y, z);
        var f0 = P(-h.X, 0, -h.Z); var f1 = P(h.X, 0, -h.Z);
        var k0 = P(-h.X, 0, h.Z); var k1 = P(h.X, 0, h.Z);
        var r0 = P(-h.X, size.Y, 0); var r1 = P(h.X, size.Y, 0);
        var inside = P(0, size.Y * 0.3f, 0);
        QuadOutward(f0, f1, r1, r0, roof, inside);
        QuadOutward(k0, k1, r1, r0, roof, inside);
        TriOutward(f0, k0, r0, gable, inside);
        TriOutward(f1, k1, r1, gable, inside);
        QuadOutward(f0, f1, k1, k0, gable, inside);
    }

    void Emit(Vector3 p, Vector3 n, Color c)
    {
        _verts.Add(p);
        _normals.Add(n);
        _colors.Add(c);
    }

    public ArrayMesh Build(ArrayMesh into = null)
    {
        if (_verts.Count == 0) return into;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
        var mesh = into ?? new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>Default material for vertex-coloured low-poly meshes.</summary>
    public static StandardMaterial3D VertexColorMaterial(bool doubleSided = false, float roughness = 0.85f)
    {
        return new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true,
            Roughness = roughness,
            CullMode = doubleSided ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Back,
        };
    }

    public static StandardMaterial3D Glass(Color tint)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = tint,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = 0.05f,
            Metallic = 0.2f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
    }

    public static StandardMaterial3D Emissive(Color color, float energy = 2f)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = color,
            EmissionEnabled = true,
            Emission = color,
            EmissionEnergyMultiplier = energy,
        };
    }
}
