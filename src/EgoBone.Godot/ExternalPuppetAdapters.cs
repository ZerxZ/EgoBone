using EgoBone.Core.Math;
using Godot;

namespace EgoBone.Godot;

/// <summary>
/// Runtime bridge for user-supplied gd_cubism (GDCubismUserModel) GDExtension nodes without
/// taking any compile-time or binary dependency on proprietary Live2D SDK artifacts.
/// </summary>
public sealed class GdCubismPuppetAdapter : IEgoPuppetController
{
    private readonly Node _gdCubismNode;
    private readonly Dictionary<string, float> _cachedParams = new(StringComparer.Ordinal);
    private bool _available;

    public EgoPuppetBackend Backend => EgoPuppetBackend.GdCubism;
    public bool IsLoaded => _available;
    public string CharacterName { get; private set; } = string.Empty;

    public GdCubismPuppetAdapter(Node gdCubismUserModelNode)
    {
        _gdCubismNode = gdCubismUserModelNode ?? throw new ArgumentNullException(nameof(gdCubismUserModelNode));
        _available = ClassDB.ClassExists("GDCubismUserModel") && _gdCubismNode.IsClass("GDCubismUserModel");
    }

    public bool LoadFromFile(string assetPath)
    {
        if (!_available)
        {
            GD.PushWarning("GdCubismPuppetAdapter: gd_cubism GDExtension is not installed; degrading gracefully.");
            return false;
        }

        _gdCubismNode.Set("assets", assetPath);
        CharacterName = Path.GetFileNameWithoutExtension(assetPath);
        return true;
    }

    public void SetParameter(string parameterId, float value)
    {
        _cachedParams[parameterId] = value;
        if (!_available) return;

        if (_gdCubismNode.HasMethod("get_parameters"))
        {
            Variant result = _gdCubismNode.Call("get_parameters");
            if (result.VariantType == Variant.Type.Array)
            {
                foreach (Variant item in result.AsGodotArray())
                {
                    GodotObject? paramObj = item.AsGodotObject();
                    if (paramObj is not null && string.Equals(paramObj.Get("id").AsString(), parameterId, StringComparison.Ordinal))
                    {
                        paramObj.Set("value", value);
                        break;
                    }
                }
            }
        }
    }

    public float GetParameter(string parameterId, float defaultValue = 0f) =>
        _cachedParams.TryGetValue(parameterId, out float val) ? val : defaultValue;

    public void SetLookAt(float normalizedX, float normalizedY)
    {
        SetParameter("ParamAngleX", System.Math.Clamp(normalizedX, -1f, 1f) * 30f);
        SetParameter("ParamAngleY", System.Math.Clamp(normalizedY, -1f, 1f) * 30f);
    }

    public void SetExpression(string expressionName, float weight = 1f)
    {
        if (_available && _gdCubismNode.HasMethod("start_expression"))
        {
            _gdCubismNode.Call("start_expression", expressionName);
        }
    }

    public void PlayAnimation(string animationName, bool loop = true, int trackIndex = 0)
    {
        if (_available && _gdCubismNode.HasMethod("start_motion"))
        {
            _gdCubismNode.Call("start_motion", animationName, 0, 2);
        }
    }

    public void StepSimulation(float deltaSeconds, Vec2 windAcceleration = default)
    {
        if (_available && _gdCubismNode.HasMethod("advance"))
        {
            _gdCubismNode.Call("advance", deltaSeconds);
        }
    }
}

/// <summary>
/// Runtime bridge for user-supplied spine-godot (SpineSprite) nodes with graceful degradation when absent.
/// </summary>
public sealed class SpineGodotPuppetAdapter : IEgoPuppetController
{
    private readonly Node _spineSpriteNode;
    private readonly Dictionary<string, float> _cachedParams = new(StringComparer.Ordinal);
    private bool _available;

    public EgoPuppetBackend Backend => EgoPuppetBackend.SpineGodot;
    public bool IsLoaded => _available;
    public string CharacterName { get; private set; } = string.Empty;

    public SpineGodotPuppetAdapter(Node spineSpriteNode)
    {
        _spineSpriteNode = spineSpriteNode ?? throw new ArgumentNullException(nameof(spineSpriteNode));
        _available = ClassDB.ClassExists("SpineSprite") && _spineSpriteNode.IsClass("SpineSprite");
    }

    public bool LoadFromFile(string assetPath)
    {
        if (!_available)
        {
            GD.PushWarning("SpineGodotPuppetAdapter: spine-godot runtime is not installed; degrading gracefully.");
            return false;
        }

        CharacterName = Path.GetFileNameWithoutExtension(assetPath);
        return true;
    }

    public void SetParameter(string parameterId, float value) => _cachedParams[parameterId] = value;

    public float GetParameter(string parameterId, float defaultValue = 0f) =>
        _cachedParams.TryGetValue(parameterId, out float val) ? val : defaultValue;

    public void SetLookAt(float normalizedX, float normalizedY)
    {
        SetParameter("ParamAngleX", System.Math.Clamp(normalizedX, -1f, 1f) * 30f);
        SetParameter("ParamAngleY", System.Math.Clamp(normalizedY, -1f, 1f) * 30f);
    }

    public void SetExpression(string expressionName, float weight = 1f) =>
        PlayAnimation(expressionName, loop: false, trackIndex: 1);

    public void PlayAnimation(string animationName, bool loop = true, int trackIndex = 0)
    {
        if (!_available || !_spineSpriteNode.HasMethod("get_animation_state")) return;
        GodotObject? animState = _spineSpriteNode.Call("get_animation_state").AsGodotObject();
        if (animState is not null && animState.HasMethod("set_animation"))
        {
            animState.Call("set_animation", animationName, loop, trackIndex);
        }
    }

    public void StepSimulation(float deltaSeconds, Vec2 windAcceleration = default)
    {
        // SpineSprite advances inside Godot's native process loop.
    }
}
