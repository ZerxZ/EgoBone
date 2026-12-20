using EgoBone.Core.Math;
using Godot;

namespace EgoBone.Godot;

/// <summary>
/// Pure-math coordinate bridge between EgoBone world space (+X right, +Y up, CCW degrees)
/// and Godot 2D canvas space (+X right, +Y down, CW degrees). Testable headlessly outside the Godot engine.
/// </summary>
public static class GodotCoordinateBridge
{
    public static Vector2 EgoWorldToGodot(Vec2 egoWorld) => new(egoWorld.X, -egoWorld.Y);

    public static Vec2 GodotToEgoWorld(Vector2 godotPos) => new(godotPos.X, -godotPos.Y);

    public static float EgoRotationToGodotDegrees(float egoRotationDegrees) =>
        CoordinateSpace.EgoRotationToGodotDegrees(egoRotationDegrees);

    public static float GodotDegreesToEgoRotation(float godotRotationDegrees) =>
        CoordinateSpace.GodotDegreesToEgoRotation(godotRotationDegrees);

    /// <summary>
    /// Converts a local EgoBone Transform2D into Godot 2D position, rotation_degrees, and scale.
    /// </summary>
    public static (Vector2 Position, float RotationDegrees, Vector2 Scale) ToGodotLocalTransform(EgoBone.Core.Math.Transform2D egoLocal) =>
        (
            EgoWorldToGodot(egoLocal.Position),
            EgoRotationToGodotDegrees(egoLocal.RotationDegrees),
            new Vector2(egoLocal.Scale.X, egoLocal.Scale.Y)
        );

    /// <summary>
    /// Applies a 2.5D head parallax offset in Godot 2D space while clamping vertical displacement to 0.0
    /// for BottomEdgePinned vertices on CowboyShot / UpperBodyBust characters.
    /// </summary>
    public static Vector2 ApplyParallaxToVertex(
        Vector2 restGodotPosition,
        Vec2 egoParallaxOffset,
        bool bottomEdgePinned,
        float parallaxFactor)
    {
        if (bottomEdgePinned)
        {
            // Zero vertical (Y) parallax displacement so cropped bottom edge never floats upward
            return new Vector2(restGodotPosition.X, restGodotPosition.Y);
        }

        Vector2 godotDelta = EgoWorldToGodot(egoParallaxOffset) * parallaxFactor;
        return restGodotPosition + godotDelta;
    }
}
