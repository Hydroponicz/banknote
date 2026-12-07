using Godot;
using Banknote.Core;
using Banknote.DebugTools;
using Banknote.Procedural;

namespace Banknote.World;

/// <summary>
/// Placeholder home port, "Port Kittiwake": a snowy Bering Strait coastline, a pier, a few houses, the fish market
/// and provisions store (future shop UIs), plus distant islands on the horizon.
/// Coast runs east-west along z = -100; land to the north (-Z), open sea to the south (+Z).
/// </summary>
public partial class PortBuilder : Node3D
{
    [Export] public int Seed = 1741;

    public const float PierTop = 1.6f;
    public static readonly Vector3 PlayerSpawn = new(0.5f, PierTop + 0.1f, -64f);

    FastNoiseLite _noise;

    static readonly Color Sand = new(0.38f, 0.35f, 0.31f);
    static readonly Color Tundra = new(0.36f, 0.4f, 0.27f);
    static readonly Color Moss = new(0.45f, 0.43f, 0.3f);
    static readonly Color Rock = new(0.4f, 0.4f, 0.42f);
    static readonly Color Snow = new(0.92f, 0.94f, 0.97f);
    static readonly Color Seabed = new(0.2f, 0.24f, 0.24f);
    static readonly Color Wood = new(0.42f, 0.32f, 0.22f);
    static readonly Color DarkWood = new(0.25f, 0.19f, 0.14f);

    public override void _Ready()
    {
        _noise = new FastNoiseLite
        {
            Seed = Seed,
            NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin,
            Frequency = 0.004f,
            FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
            FractalOctaves = 4,
        };

        BuildTerrain();
        BuildPier();
        BuildTown();
        BuildIsland(new Vector3(1900f, 0f, 2700f), 750f, 280f, 1);
        BuildIsland(new Vector3(2900f, 0f, 1300f), 420f, 160f, 2);
        BuildIsland(new Vector3(-2600f, 0f, 2100f), 520f, 120f, 3);

        DebugMenu.Register(this, "World", p =>
        {
            p.Toggle("Show port & islands", () => Visible, v => Visible = v);
            p.Info("Port", () => "Port Kittiwake (placeholder)");
        });
    }

    // ------------------------------------------------------------------ terrain

    public float TerrainHeight(float x, float z)
    {
        float coast = -100f - 25f * Mathf.Sin(x / 160f) - 12f * Mathf.Sin(x / 57f + 1.3f);
        float inland = coast - z; // > 0 on land
        // The harbour basin stays shallow-flat around the pier.
        float harbour = Mathf.Clamp(1f - Mathf.Abs(x) / 90f, 0f, 1f);
        inland -= harbour * 10f;

        float h = inland < 0f ? inland * 0.14f : inland * 0.05f;
        float hills = (_noise.GetNoise2D(x, z) * 0.5f + 0.5f) * 70f * Mathf.SmoothStep(30f, 320f, inland);
        float bumps = _noise.GetNoise2D(x * 4f, z * 4f) * 2.5f;
        return Mathf.Max(h + hills + bumps * Mathf.Clamp(inland / 30f, 0f, 1f), -14f);
    }

    void BuildTerrain()
    {
        const float cell = 10f;
        const float x0 = -800f, x1 = 800f, z0 = -900f, z1 = -10f;
        int nx = (int)((x1 - x0) / cell), nz = (int)((z1 - z0) / cell);
        var h = new float[nx + 1, nz + 1];
        for (int i = 0; i <= nx; i++)
        for (int j = 0; j <= nz; j++)
            h[i, j] = TerrainHeight(x0 + i * cell, z0 + j * cell);

        var mb = new MeshBuilder();
        for (int i = 0; i < nx; i++)
        for (int j = 0; j < nz; j++)
        {
            var a = new Vector3(x0 + i * cell, h[i, j], z0 + j * cell);
            var b = new Vector3(x0 + (i + 1) * cell, h[i + 1, j], z0 + j * cell);
            var c = new Vector3(x0 + (i + 1) * cell, h[i + 1, j + 1], z0 + (j + 1) * cell);
            var d = new Vector3(x0 + i * cell, h[i, j + 1], z0 + (j + 1) * cell);
            var up = (a + b + c + d) * 0.25f + Vector3.Down * 50f;
            mb.TriOutward(a, b, c, TerrainColor(a, b, c), up);
            mb.TriOutward(a, c, d, TerrainColor(a, c, d), up);
        }
        AddStatic("Terrain", mb.Build(), MeshBuilder.VertexColorMaterial(roughness: 0.95f), trimesh: true);
    }

    Color TerrainColor(Vector3 a, Vector3 b, Vector3 c)
    {
        float y = (a.Y + b.Y + c.Y) / 3f;
        var n = (b - a).Cross(c - a).Normalized();
        float slope = 1f - Mathf.Abs(n.Y);
        float jitter = _noise.GetNoise2D(a.X * 7f, a.Z * 7f) * 0.06f;
        Color col;
        if (y < -1.5f) col = Seabed;
        else if (y < 2.2f) col = Sand;
        else if (y > 38f + jitter * 80f) col = Snow;
        else if (slope > 0.45f) col = Rock;
        else col = Tundra.Lerp(Moss, Mathf.Clamp(0.5f + jitter * 6f, 0f, 1f));
        if (y > 20f && slope < 0.3f && col != Rock) col = col.Lerp(Snow, Mathf.Clamp((y - 20f) / 25f, 0f, 1f));
        return col.Lightened(jitter);
    }

    // ------------------------------------------------------------------ pier

    void BuildPier()
    {
        var mb = new MeshBuilder();
        var body = new StaticBody3D { Name = "Pier", CollisionLayer = Layers.World, CollisionMask = 0 };
        AddChild(body);

        const float xMin = -3f, xMax = 3.9f, zStart = -112f, zEnd = -36f, thick = 0.35f;
        float cx = (xMin + xMax) * 0.5f, w = xMax - xMin, len = zEnd - zStart;
        var deckCenter = new Vector3(cx, PierTop - thick * 0.5f, (zStart + zEnd) * 0.5f);
        mb.Box(deckCenter, new Vector3(w, thick, len), Wood);
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(w, thick, len) }, Position = deckCenter });

        // Plank seams for a bit of texture.
        for (float z = zStart + 0.6f; z < zEnd; z += 1.2f)
            mb.Box(new Vector3(cx, PierTop + 0.005f, z), new Vector3(w, 0.01f, 0.05f), DarkWood);

        // Pilings, bollards and fenders.
        for (float z = zStart + 2f; z <= zEnd; z += 4f)
        {
            foreach (var x in new[] { xMin + 0.25f, xMax - 0.25f })
                mb.Cylinder(new Vector3(x, -8f, z), new Vector3(x, PierTop - thick, z), 0.25f, 6, DarkWood);
            if (((int)z & 7) == 0)
            {
                var bollard = new Vector3(xMax - 0.45f, PierTop, z);
                mb.Cylinder(bollard, bollard + Vector3.Up * 0.55f, 0.16f, 6, new Color(0.15f, 0.15f, 0.16f));
                mb.Box(new Vector3(xMax + 0.05f, PierTop - 0.7f, z + 2f), new Vector3(0.25f, 1.0f, 0.6f), new Color(0.1f, 0.1f, 0.1f));
            }
        }

        // Rails on the west side, lamp posts.
        for (float z = zStart + 1f; z < zEnd; z += 3f)
            mb.Box(new Vector3(xMin + 0.08f, PierTop + 0.5f, z), new Vector3(0.1f, 1f, 0.1f), Wood);
        mb.Box(new Vector3(xMin + 0.08f, PierTop + 1f, (zStart + zEnd) * 0.5f), new Vector3(0.1f, 0.1f, len), Wood);
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.2f, 1.2f, len) }, Position = new Vector3(xMin + 0.08f, PierTop + 0.6f, (zStart + zEnd) * 0.5f) });

        for (float z = zStart + 10f; z < zEnd; z += 18f)
        {
            var post = new Vector3(xMin + 0.4f, PierTop, z);
            mb.Cylinder(post, post + Vector3.Up * 3.6f, 0.07f, 5, new Color(0.2f, 0.2f, 0.22f));
            var lamp = new OmniLight3D { Position = post + Vector3.Up * 3.5f + Vector3.Right * 0.3f, LightColor = new Color(1f, 0.82f, 0.55f), LightEnergy = 2f, OmniRange = 10f };
            AddChild(lamp);
            mb.Box(post + Vector3.Up * 3.6f + Vector3.Right * 0.25f, new Vector3(0.6f, 0.08f, 0.2f), new Color(0.2f, 0.2f, 0.22f));
        }

        body.AddChild(new MeshInstance3D { Mesh = mb.Build(), MaterialOverride = MeshBuilder.VertexColorMaterial() });

        AddSign("PORT KITTIWAKE", new Vector3(cx, PierTop + 3.2f, zEnd - 0.5f), 0f, 96);
    }

    // ------------------------------------------------------------------ town

    void BuildTown()
    {
        var mb = new MeshBuilder();
        var body = new StaticBody3D { Name = "Town", CollisionLayer = Layers.World, CollisionMask = 0 };
        AddChild(body);

        Building(mb, body, new Vector3(-16f, 0f, -124f), new Vector3(18f, 7f, 12f), new Color(0.2f, 0.38f, 0.55f), new Color(0.3f, 0.3f, 0.32f));
        AddSign("FISH MARKET", new Vector3(-16f, TerrainHeight(-16f, -124f) + 7.8f, -117.8f), 0f, 72, false);
        Building(mb, body, new Vector3(16f, 0f, -124f), new Vector3(14f, 6f, 10f), new Color(0.7f, 0.2f, 0.15f), new Color(0.25f, 0.25f, 0.27f));
        AddSign("PROVISIONS", new Vector3(16f, TerrainHeight(16f, -124f) + 6.8f, -118.8f), 0f, 72, false);
        Building(mb, body, new Vector3(42f, 0f, -128f), new Vector3(16f, 8f, 14f), new Color(0.55f, 0.55f, 0.5f), new Color(0.3f, 0.3f, 0.32f));
        AddSign("SHIPYARD", new Vector3(42f, TerrainHeight(42f, -128f) + 8.8f, -120.8f), 0f, 72, false);

        var rng = new RandomNumberGenerator { Seed = (ulong)Seed };
        Color[] walls =
        {
            new(0.85f, 0.75f, 0.35f), new(0.3f, 0.55f, 0.55f), new(0.85f, 0.85f, 0.8f), new(0.65f, 0.3f, 0.25f),
            new(0.35f, 0.45f, 0.6f), new(0.55f, 0.65f, 0.4f),
        };
        for (int i = 0; i < 16; i++)
        {
            float x = rng.RandfRange(-160f, 150f);
            if (Mathf.Abs(x) < 60f) x += Mathf.Sign(x == 0f ? 1f : x) * 60f;
            float z = rng.RandfRange(-190f, -140f);
            var size = new Vector3(rng.RandfRange(6f, 9f), rng.RandfRange(3.5f, 5f), rng.RandfRange(5f, 7f));
            Building(mb, body, new Vector3(x, 0f, z), size, walls[rng.RandiRange(0, walls.Length - 1)],
                new Color(0.22f, 0.22f, 0.25f), rng.RandfRange(-0.3f, 0.3f));
        }

        body.AddChild(new MeshInstance3D { Mesh = mb.Build(), MaterialOverride = MeshBuilder.VertexColorMaterial() });
    }

    void Building(MeshBuilder mb, StaticBody3D body, Vector3 pos, Vector3 size, Color wall, Color roof, float yaw = 0f)
    {
        var basis = new Basis(Vector3.Up, yaw);
        // Sit on the lowest corner so nothing floats; a dark foundation fills the gap.
        float ground = float.MaxValue;
        foreach (var sx in new[] { -0.5f, 0.5f })
        foreach (var sz in new[] { -0.5f, 0.5f })
        {
            var corner = pos + basis * new Vector3(size.X * sx, 0f, size.Z * sz);
            ground = Mathf.Min(ground, TerrainHeight(corner.X, corner.Z));
        }
        float top = Mathf.Max(TerrainHeight(pos.X, pos.Z), ground) + 0.4f;
        var foundation = new Vector3(pos.X, (ground - 2f + top) * 0.5f, pos.Z);
        mb.Box(foundation, new Vector3(size.X + 0.3f, top - ground + 2f, size.Z + 0.3f), new Color(0.3f, 0.3f, 0.3f), basis);

        var center = new Vector3(pos.X, top + size.Y * 0.5f, pos.Z);
        mb.Box(center, size, wall, basis);
        mb.Gable(new Vector3(pos.X, top + size.Y, pos.Z), new Vector3(size.X + 0.6f, size.Y * 0.45f, size.Z + 0.6f), roof, wall, basis);
        // Door and windows on the +Z (sea-facing) side.
        var front = basis * new Vector3(0f, 0f, size.Z * 0.5f + 0.02f);
        mb.Box(new Vector3(pos.X, top + 1.05f, pos.Z) + front, new Vector3(1.1f, 2.1f, 0.06f), new Color(0.25f, 0.18f, 0.12f), basis);
        foreach (var wx in new[] { -size.X * 0.3f, size.X * 0.3f })
            mb.Box(new Vector3(pos.X, top + size.Y * 0.6f, pos.Z) + front + basis * new Vector3(wx, 0f, 0f), new Vector3(1.2f, 1.0f, 0.06f), new Color(0.95f, 0.85f, 0.55f), basis);

        body.AddChild(new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = new Vector3(size.X, size.Y + top - ground + 2f, size.Z) },
            Transform = new Transform3D(basis, new Vector3(pos.X, (ground - 2f + top + size.Y) * 0.5f, pos.Z)),
        });
    }

    void AddSign(string text, Vector3 pos, float yaw, int fontSize, bool doubleSided = true)
    {
        if (doubleSided) AddSign(text, pos, yaw + Mathf.Pi, fontSize, false);
        AddChild(new Label3D
        {
            Text = text,
            Position = pos,
            Rotation = new Vector3(0f, yaw, 0f),
            DoubleSided = false,
            FontSize = fontSize,
            PixelSize = 0.01f,
            Modulate = new Color(0.98f, 0.95f, 0.85f),
            OutlineModulate = new Color(0.1f, 0.12f, 0.15f),
            OutlineSize = 18,
        });
    }

    // ------------------------------------------------------------------ islands

    void BuildIsland(Vector3 center, float radius, float height, int salt)
    {
        int n = 36;
        float cell = radius * 2.4f / n;
        var h = new float[n + 1, n + 1];
        for (int i = 0; i <= n; i++)
        for (int j = 0; j <= n; j++)
        {
            float x = center.X - radius * 1.2f + i * cell;
            float z = center.Z - radius * 1.2f + j * cell;
            float d = new Vector2(x - center.X, z - center.Z).Length() / radius;
            float shape = Mathf.Pow(Mathf.Clamp(1f - d, 0f, 1f), 0.7f);
            float n1 = _noise.GetNoise2D(x * 0.6f + salt * 1000f, z * 0.6f) * 0.5f + 0.5f;
            h[i, j] = Mathf.Lerp(-25f, height * (0.55f + 0.6f * n1), shape);
        }

        var mb = new MeshBuilder();
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
        {
            Vector3 P(int a, int b) => new(center.X - radius * 1.2f + a * cell, h[a, b], center.Z - radius * 1.2f + b * cell);
            var a0 = P(i, j); var b0 = P(i + 1, j); var c0 = P(i + 1, j + 1); var d0 = P(i, j + 1);
            if (a0.Y < -20f && b0.Y < -20f && c0.Y < -20f && d0.Y < -20f) continue;
            var below = (a0 + c0) * 0.5f + Vector3.Down * 200f;
            mb.TriOutward(a0, b0, c0, TerrainColor(a0, b0, c0), below);
            mb.TriOutward(a0, c0, d0, TerrainColor(a0, c0, d0), below);
        }
        AddStatic($"Island{salt}", mb.Build(), MeshBuilder.VertexColorMaterial(roughness: 0.95f), trimesh: true);
    }

    void AddStatic(string name, ArrayMesh mesh, Material mat, bool trimesh)
    {
        if (mesh == null) return;
        var body = new StaticBody3D { Name = name, CollisionLayer = Layers.World, CollisionMask = 0 };
        body.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat });
        if (trimesh) body.AddChild(new CollisionShape3D { Shape = mesh.CreateTrimeshShape() });
        AddChild(body);
    }
}
