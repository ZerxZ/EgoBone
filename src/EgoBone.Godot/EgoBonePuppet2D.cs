using EgoBone.Core.Container;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Rigging;
using EgoBone.Live2D.CubismInterop;
using Godot;

namespace EgoBone.Godot;

/// <summary>
/// Godot 4.3+ C# Node2D implementing IEgoPuppetController for native .ebone (EGOB) packages.
/// Constructs Skeleton2D/Bone2D/Polygon2D nodes with EgoBone -> Godot coordinate negation,
/// BottomEdgePinned protection, 25-pose head parallax, and XPBD hair/cloth spring physics.
/// </summary>
public partial class EgoBonePuppet2D : Node2D, IEgoPuppetController
{
    [Export(PropertyHint.File, "*.ebone")]
    public string EbonePath { get; set; } = string.Empty;

    [Export]
    public bool AutoLoadOnReady { get; set; } = true;

    private EbonePackage? _package;
    private readonly Dictionary<string, float> _parameters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Polygon2D> _slotPolygons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector2[]> _slotRestPositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool[]> _slotPinnedFlags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float[]> _slotParallaxFactors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Bone2D> _boneNodes = new(StringComparer.Ordinal);
    private readonly List<XpbdSpringSolver> _springSolvers = [];
    private readonly CubismParameterPipeline _parameterPipeline = new();

    private string _activeAnimation = "idle";
    private float _animationTime;
    private bool _loopAnimation = true;

    public EgoPuppetBackend Backend => EgoPuppetBackend.NativeEbone;
    public bool IsLoaded => _package is not null;
    public string CharacterName => _package?.Document.Name ?? string.Empty;

    public override void _Ready()
    {
        if (AutoLoadOnReady && !string.IsNullOrWhiteSpace(EbonePath))
        {
            LoadFromFile(EbonePath);
        }
    }

    public override void _Process(double delta)
    {
        if (IsLoaded)
        {
            StepSimulation((float)delta);
        }
    }

    public bool LoadFromFile(string assetPath)
    {
        ClearRuntimeNodes();

        string resolvedPath = assetPath.StartsWith("res://", StringComparison.OrdinalIgnoreCase) ||
                              assetPath.StartsWith("user://", StringComparison.OrdinalIgnoreCase)
            ? ProjectSettings.GlobalizePath(assetPath)
            : assetPath;

        if (!File.Exists(resolvedPath))
        {
            GD.PushError($"EgoBonePuppet2D: .ebone file not found at '{resolvedPath}'.");
            return false;
        }

        _package = EboneContainer.ReadFromFile(resolvedPath);
        if (!_package.ChecksumValid)
        {
            GD.PushWarning($"EgoBonePuppet2D: CRC32 checksum mismatch in '{resolvedPath}'.");
        }

        EgoDocument doc = _package.Document;
        foreach (EgoParameter p in doc.Parameters)
        {
            _parameters[p.Id] = p.DefaultValue;
        }

        ImageTexture? atlasTexture = DecodeAtlasTexture(_package);
        BuildSkeletonHierarchy(doc);
        BuildMeshPolygons(doc, atlasTexture);
        InitializeXpbdSprings(doc);
        return true;
    }

    public void SetParameter(string parameterId, float value)
    {
        _parameters[parameterId] = value;
        if (parameterId is "ParamAngleX" or "ParamAngleY")
        {
            ApplyHeadParallax();
        }
    }

    public float GetParameter(string parameterId, float defaultValue = 0f) =>
        _parameters.TryGetValue(parameterId, out float val) ? val : defaultValue;

    public void SetLookAt(float normalizedX, float normalizedY)
    {
        SetParameter("ParamAngleX", System.Math.Clamp(normalizedX, -1f, 1f) * 30f);
        SetParameter("ParamAngleY", System.Math.Clamp(normalizedY, -1f, 1f) * 30f);
        SetParameter("ParamEyeBallX", System.Math.Clamp(normalizedX, -1f, 1f));
        SetParameter("ParamEyeBallY", System.Math.Clamp(normalizedY, -1f, 1f));
    }

    public void SetExpression(string expressionName, float weight = 1f)
    {
        float clamped = System.Math.Clamp(weight, 0f, 1f);
        switch (expressionName.ToLowerInvariant())
        {
            case "blush" or "shy":
                SetParameter("ParamCheek", clamped);
                break;
            case "smile" or "happy":
                SetParameter("ParamMouthForm", clamped);
                SetParameter("ParamMouthOpenY", clamped * 0.35f);
                break;
            case "surprised":
                SetParameter("ParamMouthOpenY", clamped * 0.85f);
                SetParameter("ParamBrowLY", clamped * 0.6f);
                SetParameter("ParamBrowRY", clamped * 0.6f);
                break;
            default:
                SetParameter(expressionName, clamped);
                break;
        }
    }

    public void PlayAnimation(string animationName, bool loop = true, int trackIndex = 0)
    {
        _activeAnimation = animationName;
        _loopAnimation = loop;
        _animationTime = 0f;
    }

    public void StepSimulation(float deltaSeconds, Vec2 windAcceleration = default)
    {
        if (_package is null || deltaSeconds <= 0f)
        {
            return;
        }

        _parameterPipeline.Evaluate(_parameters, deltaSeconds);
        EvaluateActiveAnimation(deltaSeconds);
        ApplyHeadParallax();

        foreach (XpbdSpringSolver solver in _springSolvers)
        {
            string anchorBoneId = solver.Definition.BoneIds[0];
            Vec2 anchorWorld = _boneNodes.TryGetValue(anchorBoneId, out Bone2D? anchorNode)
                ? GodotCoordinateBridge.GodotToEgoWorld(anchorNode.GlobalPosition)
                : Vec2.Zero;

            solver.Step(anchorWorld, deltaSeconds, windAcceleration);

            for (int i = 1; i < solver.Definition.BoneIds.Count && i < solver.Nodes.Length; i++)
            {
                string tipId = solver.Definition.BoneIds[i];
                if (_boneNodes.TryGetValue(tipId, out Bone2D? tipBone))
                {
                    tipBone.RotationDegrees = GodotCoordinateBridge.EgoRotationToGodotDegrees(solver.Nodes[i].SolvedAngleDeltaDegrees);
                }
            }
        }
    }

    private void ClearRuntimeNodes()
    {
        foreach (Node child in GetChildren())
        {
            child.QueueFree();
        }

        _parameters.Clear();
        _slotPolygons.Clear();
        _slotRestPositions.Clear();
        _slotPinnedFlags.Clear();
        _slotParallaxFactors.Clear();
        _boneNodes.Clear();
        _springSolvers.Clear();
        _package = null;
    }

    private static ImageTexture? DecodeAtlasTexture(EbonePackage package)
    {
        if (package.AtlasBytes.Length == 0)
        {
            return null;
        }

        Image image = new();
        Error err = string.Equals(package.Header.AtlasExtension, "png", StringComparison.OrdinalIgnoreCase)
            ? image.LoadPngFromBuffer(package.AtlasBytes)
            : image.LoadWebpFromBuffer(package.AtlasBytes);

        if (err != Error.Ok)
        {
            GD.PushWarning($"EgoBonePuppet2D: failed to decode embedded {package.Header.AtlasExtension} atlas ({err}).");
            return null;
        }

        return ImageTexture.CreateFromImage(image);
    }

    private void BuildSkeletonHierarchy(EgoDocument doc)
    {
        Skeleton2D skeleton = new() { Name = "EgoSkeleton2D" };
        AddChild(skeleton);

        foreach (EgoBoneNode bone in doc.Bones)
        {
            (Vector2 pos, float rotDeg, Vector2 scale) = GodotCoordinateBridge.ToGodotLocalTransform(bone.LocalTransform);
            Bone2D node = new()
            {
                Name = bone.Name,
                Position = pos,
                RotationDegrees = rotDeg,
                Scale = scale
            };
            node.SetLength(bone.Length);
            _boneNodes[bone.Id] = node;
        }

        foreach (EgoBoneNode bone in doc.Bones)
        {
            Bone2D node = _boneNodes[bone.Id];
            if (!string.IsNullOrEmpty(bone.ParentId) && _boneNodes.TryGetValue(bone.ParentId, out Bone2D? parent))
            {
                parent.AddChild(node);
            }
            else
            {
                skeleton.AddChild(node);
            }
        }
    }

    private void BuildMeshPolygons(EgoDocument doc, ImageTexture? atlasTexture)
    {
        Dictionary<string, EgoSlot> slotMap = doc.Slots.ToDictionary(static s => s.Id, StringComparer.Ordinal);
        float atlasW = doc.AtlasSize.Width;
        float atlasH = doc.AtlasSize.Height;

        foreach (EgoMeshAttachment mesh in doc.Meshes)
        {
            slotMap.TryGetValue(mesh.SlotId, out EgoSlot? slot);
            int vCount = mesh.Vertices.Count;

            Vector2[] positions = new Vector2[vCount];
            Vector2[] uvs = new Vector2[vCount];
            bool[] pinned = new bool[vCount];
            float[] factors = new float[vCount];

            for (int i = 0; i < vCount; i++)
            {
                EgoMeshVertex v = mesh.Vertices[i];
                positions[i] = GodotCoordinateBridge.EgoWorldToGodot(v.Position);
                uvs[i] = new Vector2(v.Uv.X * atlasW, v.Uv.Y * atlasH);
                pinned[i] = v.BottomEdgePinned;
                factors[i] = v.ParallaxFactor;
            }

            global::Godot.Collections.Array polygons = [];
            for (int i = 0; i + 2 < mesh.Triangles.Length; i += 3)
            {
                polygons.Add(new int[] { mesh.Triangles[i], mesh.Triangles[i + 1], mesh.Triangles[i + 2] });
            }

            Polygon2D poly = new()
            {
                Name = mesh.Name,
                ZIndex = slot?.ZOrder ?? 0,
                Texture = atlasTexture,
                Polygon = positions,
                UV = uvs,
                Polygons = polygons
            };

            AddChild(poly);
            _slotPolygons[mesh.SlotId] = poly;
            _slotRestPositions[mesh.SlotId] = positions;
            _slotPinnedFlags[mesh.SlotId] = pinned;
            _slotParallaxFactors[mesh.SlotId] = factors;
        }
    }

    private void InitializeXpbdSprings(EgoDocument doc)
    {
        Dictionary<string, System.Numerics.Matrix3x2> worlds = RigKinematics.ComputeWorldMatrices(doc.Bones);
        foreach (EgoSpringChain chain in doc.Springs)
        {
            if (chain.BoneIds.Count < 2)
            {
                continue;
            }

            Vec2[] restPositions = new Vec2[chain.BoneIds.Count];
            for (int i = 0; i < chain.BoneIds.Count; i++)
            {
                restPositions[i] = worlds.TryGetValue(chain.BoneIds[i], out System.Numerics.Matrix3x2 m)
                    ? new Vec2(m.M31, m.M32)
                    : new Vec2(0f, -i * 40f);
            }

            _springSolvers.Add(new XpbdSpringSolver(chain, restPositions));
        }
    }

    private void EvaluateActiveAnimation(float deltaSeconds)
    {
        if (_package is null) return;
        EgoAnimation? anim = _package.Document.Animations.FirstOrDefault(
            a => string.Equals(a.Name, _activeAnimation, StringComparison.OrdinalIgnoreCase));
        if (anim is null || anim.DurationSeconds <= 0f) return;

        _animationTime += deltaSeconds;
        if (_loopAnimation)
        {
            _animationTime %= anim.DurationSeconds;
        }
        else if (_animationTime > anim.DurationSeconds)
        {
            _animationTime = anim.DurationSeconds;
        }

        foreach (EgoTimeline timeline in anim.Timelines)
        {
            if (timeline.Keyframes.Count == 0 || !_boneNodes.TryGetValue(timeline.TargetId, out Bone2D? bone))
            {
                continue;
            }

            (float vx, float vy) = SampleTimeline(timeline, _animationTime);
            EgoBoneNode? restBone = _package.Document.Bones.FirstOrDefault(b => string.Equals(b.Id, timeline.TargetId, StringComparison.Ordinal));
            if (restBone is null) continue;

            if (timeline.TargetType == EgoTimelineTarget.Rotate)
            {
                bone.RotationDegrees = GodotCoordinateBridge.EgoRotationToGodotDegrees(restBone.LocalTransform.RotationDegrees + vx);
            }
            else if (timeline.TargetType == EgoTimelineTarget.Translate)
            {
                Vec2 egoPos = restBone.LocalTransform.Position + new Vec2(vx, vy);
                bone.Position = GodotCoordinateBridge.EgoWorldToGodot(egoPos);
            }
        }
    }

    private static (float X, float Y) SampleTimeline(EgoTimeline timeline, float time)
    {
        List<EgoKeyframe> kfs = timeline.Keyframes;
        if (time <= kfs[0].TimeSeconds) return (kfs[0].ValueX, kfs[0].ValueY);
        if (time >= kfs[^1].TimeSeconds) return (kfs[^1].ValueX, kfs[^1].ValueY);

        for (int i = 0; i < kfs.Count - 1; i++)
        {
            EgoKeyframe a = kfs[i];
            EgoKeyframe b = kfs[i + 1];
            if (time >= a.TimeSeconds && time <= b.TimeSeconds)
            {
                if (a.Curve == EgoCurveType.Stepped) return (a.ValueX, a.ValueY);
                float span = b.TimeSeconds - a.TimeSeconds;
                float t = span > 1e-5f ? (time - a.TimeSeconds) / span : 0f;
                return (a.ValueX + ((b.ValueX - a.ValueX) * t), a.ValueY + ((b.ValueY - a.ValueY) * t));
            }
        }

        return (kfs[^1].ValueX, kfs[^1].ValueY);
    }

    private void ApplyHeadParallax()
    {
        EgoHeadPose25Grid? grid = _package?.Document.HeadPoseGrid;
        if (grid is null)
        {
            return;
        }

        float angleX = GetParameter("ParamAngleX");
        float angleY = GetParameter("ParamAngleY");

        foreach ((string slotId, Polygon2D poly) in _slotPolygons)
        {
            (Vec2 egoOffset, _) = HeadEllipsoidFitter.EvaluateSlot(grid, slotId, angleX, angleY);
            Vector2[] rest = _slotRestPositions[slotId];
            bool[] pinned = _slotPinnedFlags[slotId];
            float[] factors = _slotParallaxFactors[slotId];
            Vector2[] deformed = new Vector2[rest.Length];

            for (int i = 0; i < rest.Length; i++)
            {
                deformed[i] = GodotCoordinateBridge.ApplyParallaxToVertex(rest[i], egoOffset, pinned[i], factors[i]);
            }

            poly.Polygon = deformed;
        }
    }
}
