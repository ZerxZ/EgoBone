using EgoBone.Core.Math;

namespace EgoBone.Core.Models;

public enum CharacterFramingMode
{
    FullBody,
    CowboyShot,
    UpperBodyBust
}

public enum BackgroundType
{
    NativeTransparent,
    SolidStudioMatte,
    ComplexScenic
}

public enum StencilMode
{
    None,
    WriteMask,
    ClipInside,
    ClipOutside
}

public enum EgoBlendMode
{
    Normal,
    Additive,
    Multiply,
    Screen
}

public enum EgoCurveType
{
    Linear,
    Stepped,
    Bezier
}

public enum EgoTimelineTarget
{
    Rotate,
    Translate,
    Scale,
    Parameter
}

/// <summary>
/// Root serializable document describing an EgoBone 2D/2.5D skeletal mesh rig.
/// </summary>
public sealed class EgoDocument
{
    public string FormatVersion { get; set; } = "1.0.0";
    public string Name { get; set; } = "character";
    public CanvasSize Canvas { get; set; } = new(1024, 1536);
    public CharacterFramingMode Framing { get; set; } = CharacterFramingMode.FullBody;
    public Vec2 RootOriginImagePx { get; set; } = new(512f, 1536f);
    public string AtlasFormat { get; set; } = "webp";
    public CanvasSize AtlasSize { get; set; } = new(2048, 2048);

    public List<EgoBoneNode> Bones { get; set; } = [];
    public List<EgoSlot> Slots { get; set; } = [];
    public List<EgoMeshAttachment> Meshes { get; set; } = [];
    public List<EgoParameter> Parameters { get; set; } = [];
    public EgoHeadPose25Grid? HeadPoseGrid { get; set; }
    public List<EgoSpringChain> Springs { get; set; } = [];
    public List<EgoAnimation> Animations { get; set; } = [];
    public List<EgoExpressionPreset> Expressions { get; set; } = [];
    public List<EgoSkin> Skins { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);
}

public sealed class EgoBoneNode
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string? ParentId { get; set; }
    public Transform2D LocalTransform { get; set; } = Transform2D.Identity;

    public float Length
    {
        get;
        set => field = System.Math.Max(0f, value);
    }

    /// <summary>
    /// Semantic bone role (e.g. root, hips, body, neck, head, hair, arm_l, leg_l, tail, prop).
    /// </summary>
    public string Role { get; set; } = "generic";
}

public sealed class EgoSlot
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string BoneId { get; set; }
    public string? AttachmentName { get; set; }
    public int ZOrder { get; set; }
    public EgoBlendMode BlendMode { get; set; } = EgoBlendMode.Normal;
    public string ColorHex { get; set; } = "FFFFFFFF";
    public float[] MultiplyColor { get; set; } = [1f, 1f, 1f, 1f];
    public float[] ScreenColor { get; set; } = [0f, 0f, 0f, 0f];
    public string? StencilMaskId { get; set; }
    public StencilMode StencilMode { get; set; } = StencilMode.None;
    public string FolderGroup { get; set; } = "Body";
}

public sealed class EgoMeshAttachment
{
    public required string Name { get; set; }
    public required string SlotId { get; set; }
    public AtlasRegion Region { get; set; }
    public List<EgoMeshVertex> Vertices { get; set; } = [];
    public int[] Triangles { get; set; } = [];
    public bool HasBottomEdgePinning { get; set; }
    public float ParallaxDepth { get; set; }
}

public readonly record struct EgoMeshVertex(
    Vec2 Position,
    Vec2 Uv,
    BoneWeight[] Weights,
    bool BottomEdgePinned = false,
    float ParallaxFactor = 1f);

public sealed class EgoParameter
{
    public required string Id { get; set; }
    public required string DisplayName { get; set; }
    public string Group { get; set; } = "General";
    public float MinValue { get; set; } = -1f;
    public float MaxValue { get; set; } = 1f;

    public float DefaultValue
    {
        get;
        set => field = System.Math.Clamp(value, MinValue, MaxValue);
    }

    public float CurrentValue
    {
        get;
        set => field = System.Math.Clamp(value, MinValue, MaxValue);
    }
}

/// <summary>
/// 5x5 baked head parallax pose grid derived from 3D head ellipsoid fitting across ParamAngleX/Y.
/// </summary>
public sealed class EgoHeadPose25Grid
{
    public float[] AngleXStops { get; set; } = [-30f, -15f, 0f, 15f, 30f];
    public float[] AngleYStops { get; set; } = [-30f, -15f, 0f, 15f, 30f];
    public float EllipsoidRadiusX { get; set; }
    public float EllipsoidRadiusY { get; set; }
    public float EllipsoidRadiusZ { get; set; }
    public List<EgoHeadPoseSample> Samples { get; set; } = [];
}

public sealed class EgoHeadPoseSample
{
    public int GridX { get; set; }
    public int GridY { get; set; }
    public float AngleXDegrees { get; set; }
    public float AngleYDegrees { get; set; }
    public Dictionary<string, Vec2> SlotOffsets { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, Vec2> SlotScales { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// XPBD spring-chain physics definition for hair strands, ribbons, cloth, or tails.
/// Maps directly to WebGL2/Godot XPBD runtime and Spine 4.2/4.3 physics constraints.
/// </summary>
public sealed class EgoSpringChain
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public List<string> BoneIds { get; set; } = [];

    public float Stiffness
    {
        get;
        set => field = System.Math.Clamp(value, 0.01f, 100f);
    } = 5.0f;

    public float Damping
    {
        get;
        set => field = System.Math.Clamp(value, 0.0f, 1.0f);
    } = 0.85f;

    public float Gravity { get; set; } = 1.0f;
    public float WindScale { get; set; } = 0.25f;
    public float Inertia { get; set; } = 0.5f;

    public float MaxAngleDegrees
    {
        get;
        set => field = System.Math.Clamp(value, 1f, 180f);
    } = 45f;

    public int SubSteps
    {
        get;
        set => field = System.Math.Clamp(value, 1, 16);
    } = 4;
}

public sealed class EgoAnimation
{
    public required string Name { get; set; }

    public float DurationSeconds
    {
        get;
        set => field = System.Math.Max(0f, value);
    }

    public bool Loop { get; set; } = true;
    public List<EgoTimeline> Timelines { get; set; } = [];
}

public sealed class EgoTimeline
{
    public required string TargetId { get; set; }
    public EgoTimelineTarget TargetType { get; set; }
    public List<EgoKeyframe> Keyframes { get; set; } = [];
}

public sealed class EgoKeyframe
{
    public float TimeSeconds { get; set; }
    public float ValueX { get; set; }
    public float ValueY { get; set; }
    public EgoCurveType Curve { get; set; } = EgoCurveType.Linear;

    /// <summary>
    /// Normalized cubic Bezier handles [cx1, cy1, cx2, cy2] used when Curve == Bezier.
    /// </summary>
    public float[]? BezierHandles { get; set; }
}

/// <summary>
/// Additive expression / sticker preset driving parameters, per-slot opacities,
/// Cubism 5-style Multiply/Screen dynamic colors, and optional vector sticker overlay badges.
/// </summary>
public sealed class EgoExpressionPreset
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public Dictionary<string, float> ParameterOverrides { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, float> SlotOpacityOverrides { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, float[]> SlotMultiplyColors { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, float[]> SlotScreenColors { get; set; } = new(StringComparer.Ordinal);
    public string? OverlayBadge { get; set; }
}

/// <summary>
/// Spine-compatible outfit / appearance skin mapping slot IDs to alternate mesh attachments
/// and optional per-slot Multiply/Screen palette overrides without re-rigging the skeleton.
/// </summary>
public sealed class EgoSkin
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public Dictionary<string, string> SlotAttachments { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, float[]> SlotMultiplyColors { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, float[]> SlotScreenColors { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Payload serialized inside an incremental .eskin (ESKN) hot-mountable outfit container.
/// </summary>
public sealed class EgoSkinPackage
{
    public required EgoSkin Skin { get; set; }
    public string AtlasFormat { get; set; } = "webp";
    public CanvasSize AtlasSize { get; set; } = new(1024, 1024);
    public List<EgoMeshAttachment> Meshes { get; set; } = [];
}

/// <summary>
/// Payload serialized inside a portable .eanim (EANI) cross-character animation container.
/// </summary>
public sealed class EgoAnimationPackage
{
    public CharacterFramingMode SourceFraming { get; set; } = CharacterFramingMode.FullBody;
    public List<EgoAnimation> Animations { get; set; } = [];
}

/// <summary>
/// Quantitative 9x9 pose grid mesh quality audit report detecting inverted (negative-area)
/// triangles, degenerate collapses, and extreme aspect distortion prior to export.
/// </summary>
public sealed class MeshQualityAuditReport
{
    public bool Passed { get; set; } = true;
    public int PosesEvaluated { get; set; }
    public int MeshesEvaluated { get; set; }
    public int InvertedTriangleCount { get; set; }
    public int DegenerateTriangleCount { get; set; }
    public float MaxStretchRatio { get; set; } = 1f;
    public List<string> Findings { get; set; } = [];
}
