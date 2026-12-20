using EgoBone.Core.Math;

namespace EgoBone.Godot;

public enum EgoPuppetBackend
{
    NativeEbone,
    GdCubism,
    SpineGodot
}

/// <summary>
/// Unified Godot 4.3+ C# puppet abstraction supporting native .ebone packages,
/// user-supplied gd_cubism (Live2D Cubism GDExtension), and spine-godot runtimes
/// with identical gameplay-facing parameter, look-at, expression, and animation APIs.
/// </summary>
public interface IEgoPuppetController
{
    EgoPuppetBackend Backend { get; }
    bool IsLoaded { get; }
    string CharacterName { get; }

    bool LoadFromFile(string assetPath);
    void SetParameter(string parameterId, float value);
    float GetParameter(string parameterId, float defaultValue = 0f);
    void SetLookAt(float normalizedX, float normalizedY);
    void SetExpression(string expressionName, float weight = 1f);
    void PlayAnimation(string animationName, bool loop = true, int trackIndex = 0);
    void StepSimulation(float deltaSeconds, Vec2 windAcceleration = default);
}
