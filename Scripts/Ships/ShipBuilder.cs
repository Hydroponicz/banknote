using System.Collections.Generic;
using Godot;
using Banknote.Core;
using Banknote.Procedural;
using Banknote.Water;

namespace Banknote.Ships;

/// <summary>Handles to the moving/interactive bits of a built ship.</summary>
public sealed class ShipParts
{
    public Node3D Wheel;
    public Node3D ThrottleLever;
    public Node3D Radar;
    public Helm Helm;
    public Transform3D HelmStand;
    public Vector3 BoardingPoint;
    public HullMaskShape Mask;
    public readonly List<Light3D> NightLights = new();
    public readonly List<GeometryInstance3D> NightGlow = new();
}

/// <summary>
/// Builds the placeholder starter boat: a ~24 m Bering Sea crabber with a forward wheelhouse and an open
/// working deck aft. Everything is generated low-poly geometry with matching box colliders, so it can be swapped
/// for a Meshy.ai model later without touching ship physics (keep the collider/probe layout).
///
/// Ship space: -Z is the bow, +X is starboard, deck surface at y = DeckY.
/// </summary>
public static class ShipBuilder
{
    // Hull stations from stern (+Z) to bow (-Z).
    static readonly float[] Z = { 12f, 8f, 4f, 0f, -4f, -7f, -9.5f, -11f, -12.2f };
    static readonly float[] W = { 3.4f, 3.75f, 3.85f, 3.85f, 3.65f, 3.1f, 2.2f, 1.15f, 0.05f };   // half width at hull top
    static readonly float[] CW = { 3.0f, 3.35f, 3.4f, 3.35f, 3.0f, 2.3f, 1.3f, 0.45f, 0.02f };   // chine half width
    static readonly float[] KY = { -1.5f, -2.0f, -2.1f, -2.1f, -2.0f, -1.8f, -1.35f, -0.7f, 0.4f }; // keel height
    static readonly float[] BT = { 1.85f, 1.85f, 1.85f, 1.9f, 1.95f, 2.0f, 2.1f, 2.2f, 2.25f };    // bulwark top

    public const float DeckY = 0.8f;
    public const float HullTop = 0.95f;
    public const float Waterline = -0.45f;
    public const float SternZ = 12f;
    public const float BowZ = -12.2f;
    public const float GateZMin = 0.4f, GateZMax = 1.7f;

    static readonly Color HullNavy = new(0.11f, 0.17f, 0.3f);
    static readonly Color BottomRed = new(0.55f, 0.13f, 0.1f);
    static readonly Color StripeWhite = new(0.93f, 0.93f, 0.9f);
    static readonly Color DeckGrey = new(0.43f, 0.41f, 0.37f);
    static readonly Color House = new(0.92f, 0.92f, 0.88f);
    static readonly Color Roof = new(0.6f, 0.62f, 0.62f);
    static readonly Color Trim = new(0.95f, 0.45f, 0.1f);
    static readonly Color Dark = new(0.14f, 0.15f, 0.16f);
    static readonly Color Yellow = new(0.95f, 0.75f, 0.15f);
    static readonly Color Steel = new(0.35f, 0.37f, 0.38f);

    public static int StationCount => Z.Length;
    public static float StationZ(int i) => Z[i];
    public static float StationKeel(int i) => KY[i];

    public static float HalfWidthAt(float z, float y)
    {
        z = Mathf.Clamp(z, BowZ, SternZ);
        for (int i = 0; i < Z.Length - 1; i++)
        {
            if (z <= Z[i] && z >= Z[i + 1])
            {
                float t = (Z[i] - z) / (Z[i] - Z[i + 1]);
                return Mathf.Lerp(SideX(i, y), SideX(i + 1, y), t);
            }
        }
        return 0f;
    }

    static float ChineY(int i) => Mathf.Min(KY[i] + 0.6f, HullTop - 0.1f);

    /// <summary>Half width of the hull side at height y for station i (linear flare from chine to top).</summary>
    static float SideX(int i, float y)
    {
        float cy = ChineY(i);
        if (y <= cy) return CW[i];
        float t = Mathf.Clamp((y - cy) / (HullTop - cy), 0f, 1f);
        return Mathf.Lerp(CW[i], W[i], t);
    }

    public static ShipParts Build(RigidBody3D ship)
    {
        var parts = new ShipParts();
        var hull = new MeshBuilder();
        var props = new MeshBuilder();
        var glass = new MeshBuilder();
        var nets = new MeshBuilder();

        BuildHull(hull);
        BuildDeck(ship, props);
        BuildBulwarks(ship, props);
        BuildWheelhouse(ship, props, glass, parts);
        BuildWorkDeck(ship, props, nets, parts);
        BuildLights(ship, props, parts);

        AddMesh(ship, "Hull", hull.Build(), MeshBuilder.VertexColorMaterial(doubleSided: true, roughness: 0.7f));
        AddMesh(ship, "Superstructure", props.Build(), MeshBuilder.VertexColorMaterial());
        AddMesh(ship, "Glass", glass.Build(), MeshBuilder.Glass(new Color(0.55f, 0.75f, 0.85f, 0.22f)), castShadow: false);
        var netMat = MeshBuilder.VertexColorMaterial(doubleSided: true);
        netMat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        AddMesh(ship, "Nets", nets.Build(), netMat);

        parts.Mask = new HullMaskShape
        {
            SternZ = SternZ - 0.05f,
            BowTipZ = BowZ + 0.15f,
            BowStartZ = -4f,
            HalfBeam = 3.75f,
            Top = 3.2f,
            Bottom = -2.6f,
        };
        parts.BoardingPoint = new Vector3(2.0f, DeckY + 0.1f, 10.2f);
        return parts;
    }

    static void AddMesh(Node3D parent, string name, ArrayMesh mesh, Material mat, bool castShadow = true)
    {
        if (mesh == null) return;
        parent.AddChild(new MeshInstance3D
        {
            Name = name,
            Mesh = mesh,
            MaterialOverride = mat,
            CastShadow = castShadow ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    static void Collider(Node3D parent, Vector3 center, Vector3 size, Basis? basis = null)
    {
        parent.AddChild(new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = size },
            Transform = new Transform3D(basis ?? Basis.Identity, center),
        });
    }

    /// <summary>Box that is both drawn and collidable.</summary>
    static void SolidBox(Node3D ship, MeshBuilder mb, Vector3 center, Vector3 size, Color col, Basis? basis = null)
    {
        mb.Box(center, size, col, basis);
        Collider(ship, center, size, basis);
    }

    // ------------------------------------------------------------------ hull

    static Vector3[] Section(int i, float side)
    {
        float cy = ChineY(i);
        float wl = Mathf.Max(Waterline, cy);
        float st = Mathf.Max(HullTop - 0.28f, cy);
        return new[]
        {
            new Vector3(0f, KY[i], Z[i]),
            new Vector3(side * CW[i], cy, Z[i]),
            new Vector3(side * SideX(i, wl), wl, Z[i]),
            new Vector3(side * SideX(i, st), st, Z[i]),
            new Vector3(side * W[i], HullTop, Z[i]),
        };
    }

    static void BuildHull(MeshBuilder mb)
    {
        Color[] bandColors = { BottomRed, BottomRed, HullNavy, StripeWhite };
        for (int s = -1; s <= 1; s += 2)
        {
            for (int i = 0; i < Z.Length - 1; i++)
            {
                var a = Section(i, s);
                var b = Section(i + 1, s);
                var inside = new Vector3(0f, 0.4f, (Z[i] + Z[i + 1]) * 0.5f);
                for (int j = 0; j < a.Length - 1; j++)
                    mb.QuadOutward(a[j], a[j + 1], b[j + 1], b[j], bandColors[j], inside);
            }
        }

        // Transom (flat stern).
        var right = Section(0, 1f);
        var left = Section(0, -1f);
        var outline = new List<Vector3>();
        for (int j = left.Length - 1; j >= 1; j--) outline.Add(left[j]);
        outline.Add(right[0]);
        for (int j = 1; j < right.Length; j++) outline.Add(right[j]);
        var c = new Vector3(0f, (KY[0] + HullTop) * 0.5f, Z[0]);
        var transomInside = new Vector3(0f, 0f, 0f);
        for (int j = 0; j < outline.Count; j++)
        {
            var p0 = outline[j];
            var p1 = outline[(j + 1) % outline.Count];
            float y = (p0.Y + p1.Y + c.Y) / 3f;
            mb.TriOutward(c, p0, p1, y < Waterline ? BottomRed : HullNavy, transomInside);
        }
        // Stern name board.
        mb.Box(new Vector3(0f, 0.35f, SternZ + 0.03f), new Vector3(3.2f, 0.45f, 0.04f), StripeWhite);
    }

    static void BuildDeck(Node3D ship, MeshBuilder mb)
    {
        for (int i = 0; i < Z.Length - 1; i++)
        {
            float w0 = SideX(i, DeckY), w1 = SideX(i + 1, DeckY);
            var a = new Vector3(-w0, DeckY, Z[i]);
            var b = new Vector3(w0, DeckY, Z[i]);
            var c = new Vector3(w1, DeckY, Z[i + 1]);
            var d = new Vector3(-w1, DeckY, Z[i + 1]);
            mb.QuadOutward(a, b, c, d, DeckGrey, new Vector3(0f, -5f, (Z[i] + Z[i + 1]) * 0.5f));

            float len = Z[i] - Z[i + 1];
            float width = 2f * Mathf.Max(w0, w1);
            Collider(ship, new Vector3(0f, DeckY - 0.2f, (Z[i] + Z[i + 1]) * 0.5f), new Vector3(width, 0.4f, len + 0.05f));
        }
        // Solid lower hull volume so the ship collides with docks and rocks.
        Collider(ship, new Vector3(0f, -0.9f, 1f), new Vector3(6.4f, 2.2f, 21f));
        Collider(ship, new Vector3(0f, -0.4f, -9.5f), new Vector3(3.2f, 1.6f, 4.5f));
    }

    static void BuildBulwarks(Node3D ship, MeshBuilder mb)
    {
        const float thick = 0.2f;
        for (int s = -1; s <= 1; s += 2)
        {
            for (int i = 0; i < Z.Length - 1; i++)
            {
                var p0 = new Vector3(s * (W[i] - thick * 0.5f), 0f, Z[i]);
                var p1 = new Vector3(s * (W[i + 1] - thick * 0.5f), 0f, Z[i + 1]);
                float segLen = p0.DistanceTo(p1);
                int pieces = Mathf.Max(1, Mathf.CeilToInt(segLen / 1.3f));
                var dir = (p1 - p0) / segLen;
                var basis = new Basis(Vector3.Up, Mathf.Atan2(dir.X, dir.Z));
                for (int k = 0; k < pieces; k++)
                {
                    float t0 = k / (float)pieces, t1 = (k + 1) / (float)pieces;
                    var mid = p0.Lerp(p1, (t0 + t1) * 0.5f);
                    if (mid.Z > GateZMin && mid.Z < GateZMax) continue; // boarding gate
                    float top = Mathf.Lerp(BT[i], BT[i + 1], (t0 + t1) * 0.5f);
                    float len = segLen / pieces + 0.04f;
                    float h = top - DeckY;
                    SolidBox(ship, mb, new Vector3(mid.X, DeckY + h * 0.5f, mid.Z), new Vector3(thick, h, len), HullNavy, basis);
                    mb.Box(new Vector3(mid.X, top + 0.04f, mid.Z), new Vector3(thick + 0.1f, 0.08f, len), StripeWhite, basis);
                }
            }
            // Gate posts (yellow) either side of the boarding gap.
            float gx = s * (HalfWidthAt(GateZMin, HullTop) - 0.1f);
            mb.Box(new Vector3(gx, DeckY + 0.6f, GateZMin - 0.02f), new Vector3(0.24f, 1.2f, 0.12f), Yellow);
            mb.Box(new Vector3(gx, DeckY + 0.6f, GateZMax + 0.02f), new Vector3(0.24f, 1.2f, 0.12f), Yellow);
        }
        // Stern rail.
        float sw = W[0] - 0.1f;
        SolidBox(ship, mb, new Vector3(0f, DeckY + 0.5f, SternZ - 0.1f), new Vector3(sw * 2f, 1.0f, 0.2f), HullNavy);
        mb.Box(new Vector3(0f, DeckY + 1.04f, SternZ - 0.1f), new Vector3(sw * 2f + 0.1f, 0.08f, 0.3f), StripeWhite);
    }

    // ------------------------------------------------------------------ wheelhouse

    const float WhFront = -8f, WhBack = -2.6f, WhHalfW = 2.2f, WhTop = 3.3f, WallT = 0.15f;

    static void BuildWheelhouse(Node3D ship, MeshBuilder mb, MeshBuilder glass, ShipParts parts)
    {
        float floor = DeckY;
        float sill = floor + 1.05f, head = floor + 2.05f;

        // Front wall: solid collider, visual split into sill/pillars/header with glass panes.
        float fz = WhFront + WallT * 0.5f;
        Collider(ship, new Vector3(0f, (floor + WhTop) * 0.5f, fz), new Vector3(WhHalfW * 2f, WhTop - floor, WallT));
        mb.Box(new Vector3(0f, (floor + sill) * 0.5f, fz), new Vector3(WhHalfW * 2f, sill - floor, WallT), House);
        mb.Box(new Vector3(0f, (head + WhTop) * 0.5f, fz), new Vector3(WhHalfW * 2f, WhTop - head, WallT), House);
        WindowBand(mb, glass, new Vector3(-WhHalfW, 0f, fz), new Vector3(WhHalfW, 0f, fz), 4, sill, head);

        // Side walls with windows.
        for (int s = -1; s <= 1; s += 2)
        {
            float x = s * (WhHalfW - WallT * 0.5f);
            float len = WhBack - WhFront;
            float cz = (WhFront + WhBack) * 0.5f;
            Collider(ship, new Vector3(x, (floor + WhTop) * 0.5f, cz), new Vector3(WallT, WhTop - floor, len));
            mb.Box(new Vector3(x, (floor + sill) * 0.5f, cz), new Vector3(WallT, sill - floor, len), House);
            mb.Box(new Vector3(x, (head + WhTop) * 0.5f, cz), new Vector3(WallT, WhTop - head, len), House);
            WindowBand(mb, glass, new Vector3(x, 0f, WhFront), new Vector3(x, 0f, WhBack), 3, sill, head);
            // Orange trim stripe.
            mb.Box(new Vector3(x + s * 0.09f, sill - 0.08f, cz), new Vector3(0.03f, 0.12f, len), Trim);
        }

        // Back wall with a door opening.
        float bz = WhBack - WallT * 0.5f;
        const float doorHalf = 0.6f, doorTop = 2.95f;
        float sideW = WhHalfW - doorHalf;
        for (int s = -1; s <= 1; s += 2)
            SolidBox(ship, mb, new Vector3(s * (doorHalf + sideW * 0.5f), (floor + WhTop) * 0.5f, bz), new Vector3(sideW, WhTop - floor, WallT), House);
        SolidBox(ship, mb, new Vector3(0f, (doorTop + WhTop) * 0.5f, bz), new Vector3(doorHalf * 2f, WhTop - doorTop, WallT), House);
        mb.Box(new Vector3(0f, floor + 0.03f, bz), new Vector3(doorHalf * 2f, 0.06f, WallT + 0.1f), Yellow); // threshold paint

        // Roof (overhangs slightly) and wheelhouse floor.
        SolidBox(ship, mb, new Vector3(0f, WhTop + 0.08f, (WhFront + WhBack) * 0.5f), new Vector3(WhHalfW * 2f + 0.3f, 0.16f, WhBack - WhFront + 0.4f), Roof);
        mb.Box(new Vector3(0f, floor + 0.01f, (WhFront + WhBack) * 0.5f), new Vector3(WhHalfW * 2f - 0.3f, 0.02f, WhBack - WhFront - 0.3f), new Color(0.3f, 0.28f, 0.25f));

        // Helm console, screens, wheel and throttle.
        float consoleZ = WhFront + WallT + 0.35f;
        SolidBox(ship, mb, new Vector3(0f, floor + 0.5f, consoleZ), new Vector3(3.2f, 1.0f, 0.7f), Dark);
        mb.Box(new Vector3(-0.85f, floor + 1.12f, consoleZ - 0.1f), new Vector3(0.7f, 0.42f, 0.06f), new Color(0.05f, 0.25f, 0.2f), new Basis(Vector3.Right, -0.35f));
        mb.Box(new Vector3(0.85f, floor + 1.12f, consoleZ - 0.1f), new Vector3(0.7f, 0.42f, 0.06f), new Color(0.05f, 0.15f, 0.3f), new Basis(Vector3.Right, -0.35f));

        var wheel = new Node3D { Name = "Wheel", Position = new Vector3(0f, floor + 1.25f, consoleZ + 0.42f) };
        var wheelMb = new MeshBuilder();
        var wood = new Color(0.45f, 0.27f, 0.12f);
        for (int i = 0; i < 12; i++)
        {
            float a0 = Mathf.Tau * i / 12f, a1 = Mathf.Tau * (i + 1) / 12f;
            wheelMb.Cylinder(new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f) * 0.24f, new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0f) * 0.24f, 0.03f, 5, wood, caps: false);
        }
        for (int i = 0; i < 4; i++)
        {
            float a = Mathf.Tau * i / 8f;
            var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
            wheelMb.Cylinder(-d * 0.31f, d * 0.31f, 0.02f, 5, wood);
        }
        wheelMb.Cylinder(new Vector3(0f, 0f, -0.25f), new Vector3(0f, 0f, 0.05f), 0.05f, 6, Steel);
        wheel.AddChild(new MeshInstance3D { Mesh = wheelMb.Build(), MaterialOverride = MeshBuilder.VertexColorMaterial() });
        ship.AddChild(wheel);
        parts.Wheel = wheel;

        var lever = new Node3D { Name = "ThrottleLever", Position = new Vector3(0.75f, floor + 1.02f, consoleZ + 0.05f) };
        var leverMb = new MeshBuilder();
        leverMb.Cylinder(Vector3.Zero, new Vector3(0f, 0.32f, 0f), 0.02f, 5, Steel);
        leverMb.Box(new Vector3(0f, 0.34f, 0f), new Vector3(0.14f, 0.06f, 0.06f), new Color(0.8f, 0.1f, 0.08f));
        lever.AddChild(new MeshInstance3D { Mesh = leverMb.Build(), MaterialOverride = MeshBuilder.VertexColorMaterial() });
        ship.AddChild(lever);
        parts.ThrottleLever = lever;

        parts.Helm = Interactable.Create<Helm>(ship, "Helm", new Vector3(0f, floor + 1.2f, consoleZ + 0.4f), new Vector3(1.6f, 1.0f, 0.9f));
        parts.HelmStand = new Transform3D(Basis.Identity, new Vector3(0f, floor, consoleZ + 1.3f));

        // Roof gear: radar, mast, life raft canisters, exhaust stack.
        float roofY = WhTop + 0.16f;
        mb.Cylinder(new Vector3(0f, roofY, -4.6f), new Vector3(0f, roofY + 1.3f, -4.6f), 0.08f, 6, StripeWhite);
        var radar = new Node3D { Name = "Radar", Position = new Vector3(0f, roofY + 1.35f, -4.6f) };
        var radarMb = new MeshBuilder();
        radarMb.Box(Vector3.Zero, new Vector3(1.9f, 0.12f, 0.18f), StripeWhite);
        radarMb.Box(new Vector3(0f, -0.08f, 0f), new Vector3(0.25f, 0.12f, 0.25f), Dark);
        radar.AddChild(new MeshInstance3D { Mesh = radarMb.Build(), MaterialOverride = MeshBuilder.VertexColorMaterial() });
        ship.AddChild(radar);
        parts.Radar = radar;

        for (int s = -1; s <= 1; s += 2)
        {
            var c = new Vector3(s * 1.45f, roofY + 0.4f, -6.6f);
            mb.Box(c + Vector3.Down * 0.25f, new Vector3(0.6f, 0.15f, 0.9f), Steel);
            mb.Cylinder(c + Vector3.Forward * 0.55f, c + Vector3.Back * 0.55f, 0.32f, 8, StripeWhite);
            mb.Box(c, new Vector3(0.7f, 0.08f, 0.08f), Trim);
        }
        mb.Cylinder(new Vector3(1.5f, roofY, -3.3f), new Vector3(1.5f, roofY + 1.7f, -3.3f), 0.2f, 8, Dark);
        mb.Cylinder(new Vector3(1.5f, roofY + 1.2f, -3.3f), new Vector3(1.5f, roofY + 1.45f, -3.3f), 0.215f, 8, BottomRed, caps: false);
        mb.Cylinder(new Vector3(-1.6f, roofY, -3.2f), new Vector3(-1.6f, roofY + 2.4f, -3.2f), 0.025f, 4, StripeWhite);
        mb.Cylinder(new Vector3(-1.3f, roofY, -3.2f), new Vector3(-1.3f, roofY + 1.6f, -3.2f), 0.025f, 4, StripeWhite);

        // Life rings on the back wall.
        for (int s = -1; s <= 1; s += 2)
        {
            var ringPos = new Vector3(s * 1.4f, floor + 1.6f, WhBack + 0.05f);
            for (int i = 0; i < 10; i++)
            {
                float a0 = Mathf.Tau * i / 10f, a1 = Mathf.Tau * (i + 1) / 10f;
                mb.Cylinder(ringPos + new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f) * 0.3f,
                    ringPos + new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0f) * 0.3f, 0.07f, 5, (i % 5 == 0) ? StripeWhite : Trim, caps: false);
            }
        }
    }

    /// <summary>Pillars plus glass panes between two wall end points.</summary>
    static void WindowBand(MeshBuilder mb, MeshBuilder glass, Vector3 from, Vector3 to, int panes, float sill, float head)
    {
        var axis = to - from;
        float len = axis.Length();
        var dir = axis / len;
        bool alongX = Mathf.Abs(dir.X) > 0.5f;
        float h = head - sill;
        for (int i = 0; i <= panes; i++)
        {
            var p = from + dir * (len * i / panes);
            var size = alongX ? new Vector3(0.14f, h, WallT) : new Vector3(WallT, h, 0.14f);
            mb.Box(new Vector3(p.X, sill + h * 0.5f, p.Z), size, House);
        }
        for (int i = 0; i < panes; i++)
        {
            var p = from + dir * (len * (i + 0.5f) / panes);
            float paneLen = len / panes - 0.14f;
            var size = alongX ? new Vector3(paneLen, h, 0.03f) : new Vector3(0.03f, h, paneLen);
            glass.Box(new Vector3(p.X, sill + h * 0.5f, p.Z), size, Colors.White);
        }
    }

    // ------------------------------------------------------------------ work deck

    static void BuildWorkDeck(Node3D ship, MeshBuilder mb, MeshBuilder nets, ShipParts parts)
    {
        // Crab pots (7x7 ft steel cages), two on deck and one stacked.
        CrabPot(ship, mb, nets, new Vector3(-1.75f, DeckY, 9.3f));
        CrabPot(ship, mb, nets, new Vector3(1.75f, DeckY, 9.3f));
        CrabPot(ship, mb, nets, new Vector3(-1.75f, DeckY + 2.1f, 9.3f));

        // Hatch to the lower deck (galley / freezer come in a later milestone).
        SolidBox(ship, mb, new Vector3(0f, DeckY + 0.07f, 3.2f), new Vector3(1.7f, 0.14f, 1.7f), Dark);
        mb.Box(new Vector3(0f, DeckY + 0.16f, 3.2f), new Vector3(1.4f, 0.04f, 1.4f), Yellow);

        // Crane mast and boom.
        SolidBox(ship, mb, new Vector3(0f, DeckY + 0.2f, -1.6f), new Vector3(0.7f, 0.4f, 0.7f), Dark);
        mb.Cylinder(new Vector3(0f, DeckY, -1.6f), new Vector3(0f, 8.2f, -1.6f), 0.17f, 8, Yellow);
        Collider(ship, new Vector3(0f, 4.4f, -1.6f), new Vector3(0.36f, 7.4f, 0.36f));
        mb.Cylinder(new Vector3(0f, 7.6f, -1.5f), new Vector3(0f, 4.4f, 7.2f), 0.12f, 6, Yellow);
        mb.Cylinder(new Vector3(0f, 4.4f, 7.2f), new Vector3(0f, 2.6f, 7.2f), 0.015f, 4, Dark, caps: false);
        mb.Box(new Vector3(0f, 2.5f, 7.2f), new Vector3(0.18f, 0.25f, 0.12f), BottomRed);

        // Hydraulic block and coiler near the rail.
        SolidBox(ship, mb, new Vector3(2.9f, DeckY + 0.5f, 5.5f), new Vector3(0.8f, 1.0f, 0.9f), BottomRed);
        mb.Cylinder(new Vector3(2.9f, DeckY + 1.0f, 5.1f), new Vector3(2.9f, DeckY + 1.0f, 5.9f), 0.35f, 8, Steel);
        // Bait freezer box (placeholder for the fishing loop).
        SolidBox(ship, mb, new Vector3(-2.75f, DeckY + 0.45f, 5.6f), new Vector3(1.0f, 0.9f, 1.8f), StripeWhite);
        mb.Box(new Vector3(-2.75f, DeckY + 0.92f, 5.6f), new Vector3(1.04f, 0.06f, 1.84f), new Color(0.2f, 0.5f, 0.75f));

        // Stern boarding ladder.
        var lx = 2.0f;
        for (float y = -1.2f; y <= 1.85f; y += 0.35f)
            mb.Box(new Vector3(lx, y, SternZ + 0.12f), new Vector3(0.6f, 0.05f, 0.05f), Steel);
        mb.Box(new Vector3(lx - 0.3f, 0.3f, SternZ + 0.12f), new Vector3(0.05f, 3.2f, 0.05f), Steel);
        mb.Box(new Vector3(lx + 0.3f, 0.3f, SternZ + 0.12f), new Vector3(0.05f, 3.2f, 0.05f), Steel);
        Interactable.Create<BoardingLadder>(ship, "SternLadder", new Vector3(lx, -0.2f, SternZ + 0.7f), new Vector3(1.6f, 3.4f, 1.6f));
    }

    static void CrabPot(Node3D ship, MeshBuilder mb, MeshBuilder nets, Vector3 bottomCenter)
    {
        const float s = 2.1f, bar = 0.08f;
        var c = bottomCenter + Vector3.Up * (s * 0.5f);
        Collider(ship, c, new Vector3(s, s, s));
        float h = s * 0.5f - bar * 0.5f;
        foreach (var y in new[] { -h, h })
        {
            mb.Box(c + new Vector3(0f, y, -h), new Vector3(s, bar, bar), Steel);
            mb.Box(c + new Vector3(0f, y, h), new Vector3(s, bar, bar), Steel);
            mb.Box(c + new Vector3(-h, y, 0f), new Vector3(bar, bar, s), Steel);
            mb.Box(c + new Vector3(h, y, 0f), new Vector3(bar, bar, s), Steel);
        }
        foreach (var x in new[] { -h, h })
        foreach (var z in new[] { -h, h })
            mb.Box(c + new Vector3(x, 0f, z), new Vector3(bar, s, bar), Steel);
        var net = new Color(0.25f, 0.55f, 0.6f, 0.45f);
        nets.Box(c, new Vector3(s - 0.1f, s - 0.1f, s - 0.1f), net);
        mb.Box(c + new Vector3(0f, -h + 0.25f, 0f), new Vector3(0.5f, 0.3f, 0.5f), Trim); // buoy inside
    }

    // ------------------------------------------------------------------ lights

    static void BuildLights(Node3D ship, MeshBuilder mb, ShipParts parts)
    {
        // Deck floodlights on the crane mast, pointing aft at the work deck.
        for (int s = -1; s <= 1; s += 2)
        {
            var pos = new Vector3(s * 0.35f, 7.0f, -1.35f);
            mb.Box(pos, new Vector3(0.35f, 0.25f, 0.2f), Dark);
            var spot = new SpotLight3D
            {
                Name = s < 0 ? "FloodPort" : "FloodStarboard",
                LightColor = new Color(1f, 0.93f, 0.8f),
                LightEnergy = 6f,
                SpotRange = 28f,
                SpotAngle = 48f,
                SpotAttenuation = 0.8f,
                ShadowEnabled = s > 0,
            };
            spot.Transform = new Transform3D(Basis.LookingAt(new Vector3(s * 1.4f, DeckY, 7.5f) - pos, Vector3.Up), pos);
            ship.AddChild(spot);
            parts.NightLights.Add(spot);
        }

        // Navigation lights: red to port, green to starboard, white masthead.
        AddNavLight(ship, parts, new Vector3(-WhHalfW - 0.05f, WhTop - 0.2f, WhFront + 1f), new Color(1f, 0.1f, 0.08f));
        AddNavLight(ship, parts, new Vector3(WhHalfW + 0.05f, WhTop - 0.2f, WhFront + 1f), new Color(0.1f, 1f, 0.3f));
        AddNavLight(ship, parts, new Vector3(0f, 8.3f, -1.6f), new Color(1f, 1f, 0.95f));

        // Warm wheelhouse interior light.
        var cabin = new OmniLight3D
        {
            Name = "CabinLight",
            Position = new Vector3(0f, WhTop - 0.3f, -5f),
            LightColor = new Color(1f, 0.8f, 0.55f),
            LightEnergy = 1.2f,
            OmniRange = 5f,
        };
        ship.AddChild(cabin);
        parts.NightLights.Add(cabin);
    }

    static void AddNavLight(Node3D ship, ShipParts parts, Vector3 pos, Color color)
    {
        var bulb = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.09f, Height = 0.18f, RadialSegments = 8, Rings = 4 },
            Position = pos,
            MaterialOverride = MeshBuilder.Emissive(color, 4f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        ship.AddChild(bulb);
        parts.NightGlow.Add(bulb); // emissive only: real lights here would bleed into the wheelhouse
    }
}
