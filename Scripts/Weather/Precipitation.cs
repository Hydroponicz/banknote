using Godot;

namespace Banknote.Weather;

/// <summary>
/// Rain and snow that follow the active camera. A heightfield collider stops particles at roofs and decks,
/// so it doesn't rain inside the wheelhouse.
/// </summary>
public partial class Precipitation : Node3D
{
    GpuParticles3D _rain, _snow;
    ParticleProcessMaterial _rainMat, _snowMat;
    GpuParticlesCollisionHeightField3D _collider;

    public override void _Ready()
    {
        TopLevel = true;

        _rainMat = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(28f, 1f, 28f),
            Direction = Vector3.Down,
            Spread = 2f,
            InitialVelocityMin = 16f,
            InitialVelocityMax = 20f,
            Gravity = new Vector3(0f, -9.8f, 0f),
            CollisionMode = ParticleProcessMaterial.CollisionModeEnum.HideOnContact,
        };
        _rain = MakeEmitter("Rain", 9000, 1.3f, _rainMat, new QuadMesh { Size = new Vector2(0.025f, 0.6f) },
            new Color(0.75f, 0.8f, 0.88f, 0.45f));

        _snowMat = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(26f, 1f, 26f),
            Direction = Vector3.Down,
            Spread = 25f,
            InitialVelocityMin = 1f,
            InitialVelocityMax = 2.2f,
            Gravity = new Vector3(0f, -1.2f, 0f),
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.5f,
            TurbulenceNoiseScale = 4f,
            CollisionMode = ParticleProcessMaterial.CollisionModeEnum.HideOnContact,
            ScaleMin = 0.6f,
            ScaleMax = 1.4f,
        };
        _snow = MakeEmitter("Snow", 7000, 7f, _snowMat, new QuadMesh { Size = new Vector2(0.07f, 0.07f) },
            new Color(1f, 1f, 1f, 0.9f), billboardFixedY: false);

        _collider = new GpuParticlesCollisionHeightField3D
        {
            Name = "RoofCollider",
            Size = new Vector3(60f, 40f, 60f),
            Resolution = GpuParticlesCollisionHeightField3D.ResolutionEnum.Resolution256,
            UpdateMode = GpuParticlesCollisionHeightField3D.UpdateModeEnum.Always,
            FollowCameraEnabled = true,
        };
        AddChild(_collider);
    }

    GpuParticles3D MakeEmitter(string name, int amount, float lifetime, ParticleProcessMaterial mat, QuadMesh mesh, Color color,
        bool billboardFixedY = true)
    {
        mesh.Material = new StandardMaterial3D
        {
            AlbedoColor = color,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BillboardMode = billboardFixedY ? BaseMaterial3D.BillboardModeEnum.FixedY : BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            // Drops right in front of the lens would render as giant streaks; fade them out up close.
            DistanceFadeMode = BaseMaterial3D.DistanceFadeModeEnum.PixelAlpha,
            DistanceFadeMinDistance = 0.6f,
            DistanceFadeMaxDistance = 3.5f,
        };
        var p = new GpuParticles3D
        {
            Name = name,
            Amount = amount,
            Lifetime = lifetime,
            ProcessMaterial = mat,
            DrawPass1 = mesh,
            LocalCoords = false,
            VisibilityAabb = new Aabb(new Vector3(-40f, -40f, -40f), new Vector3(80f, 80f, 80f)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Emitting = false,
            AmountRatio = 0f,
        };
        AddChild(p);
        return p;
    }

    public void Apply(in WeatherState w, Vector3 wind)
    {
        var cam = GetViewport().GetCamera3D();
        if (cam != null) GlobalPosition = cam.GlobalPosition + Vector3.Up * 14f + wind * -0.4f;

        bool snow = w.Temperature < 0.5f;
        float amount = Mathf.Clamp(w.Precipitation, 0f, 1f);

        _rain.AmountRatio = snow ? 0f : amount;
        _rain.Emitting = !snow && amount > 0.02f;
        _rainMat.Gravity = new Vector3(wind.X * 0.6f, -9.8f, wind.Z * 0.6f);

        _snow.AmountRatio = snow ? amount : 0f;
        _snow.Emitting = snow && amount > 0.02f;
        _snowMat.Gravity = new Vector3(wind.X * 0.35f, -1.2f, wind.Z * 0.35f);
    }
}
