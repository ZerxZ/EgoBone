using System.Numerics;
using EgoBone.Core.Models;

namespace EgoBone.Core.Math;

/// <summary>
/// Coordinate space and framing-aware root origin helpers.
/// </summary>
public static class CoordinateSpace
{
    /// <summary>
    /// Computes the deterministic root origin in source image pixels for a given framing mode.
    /// - FullBody: horizontal midpoint of feet/ankles at the lowest opaque foot pixel Y.
    /// - CowboyShot / UpperBodyBust: horizontal center of torso at originY = canvasHeight.
    /// </summary>
    public static Vec2 ComputeAdaptiveRootOrigin(
        CanvasSize canvas,
        CharacterFramingMode framing,
        PixelBbox opaqueBounds,
        float? ankleMidpointX = null,
        float? torsoCenterX = null)
    {
        if (opaqueBounds.IsEmpty)
        {
            return new Vec2(canvas.Width * 0.5f, canvas.Height);
        }

        return framing switch
        {
            CharacterFramingMode.FullBody => new Vec2(
                ankleMidpointX ?? opaqueBounds.Center.X,
                System.Math.Clamp(opaqueBounds.Bottom, 1, canvas.Height)),
            CharacterFramingMode.CowboyShot or CharacterFramingMode.UpperBodyBust => new Vec2(
                torsoCenterX ?? opaqueBounds.Center.X,
                canvas.Height),
            _ => new Vec2(opaqueBounds.Center.X, canvas.Height)
        };
    }

    /// <summary>
    /// Converts a counter-clockwise EgoBone/Spine rotation in degrees to Godot 2D clockwise degrees.
    /// </summary>
    public static float EgoRotationToGodotDegrees(float egoRotationDegrees) => -egoRotationDegrees;

    /// <summary>
    /// Converts a Godot 2D clockwise rotation in degrees back to EgoBone/Spine counter-clockwise degrees.
    /// </summary>
    public static float GodotDegreesToEgoRotation(float godotRotationDegrees) => -godotRotationDegrees;
}

/// <summary>
/// Hierarchical skeletal forward and inverse local-transform solver using .NET Matrix3x2 row-vector math.
/// </summary>
public static class RigKinematics
{
    /// <summary>
    /// Computes world matrices for every bone in topological parent-first order.
    /// </summary>
    public static Dictionary<string, Matrix3x2> ComputeWorldMatrices(IReadOnlyList<EgoBoneNode> bones)
    {
        Dictionary<string, EgoBoneNode> byId = new(bones.Count, StringComparer.Ordinal);
        foreach (EgoBoneNode bone in bones)
        {
            byId[bone.Id] = bone;
        }

        Dictionary<string, Matrix3x2> worlds = new(bones.Count, StringComparer.Ordinal);
        HashSet<string> visiting = new(StringComparer.Ordinal);

        Matrix3x2 Resolve(string id)
        {
            if (worlds.TryGetValue(id, out Matrix3x2 cached))
            {
                return cached;
            }

            if (!visiting.Add(id))
            {
                throw new InvalidOperationException($"Cyclic bone hierarchy detected at bone '{id}'.");
            }

            EgoBoneNode node = byId[id];
            Matrix3x2 local = node.LocalTransform.ToMatrix3x2();
            Matrix3x2 world = string.IsNullOrEmpty(node.ParentId)
                ? local
                : local.ComposeChildWorld(Resolve(node.ParentId));

            visiting.Remove(id);
            worlds[id] = world;
            return world;
        }

        foreach (EgoBoneNode bone in bones)
        {
            Resolve(bone.Id);
        }

        return worlds;
    }

    /// <summary>
    /// Computes the exact parent-relative local transform for a bone given desired world transform
    /// and its parent's world matrix: local = boneWorld * invParentWorld.
    /// </summary>
    public static Transform2D ComputeLocalTransformFromWorld(
        Matrix3x2 boneWorldMatrix,
        Matrix3x2 parentWorldMatrix)
    {
        Matrix3x2 local = boneWorldMatrix.ToLocalRelativeTo(parentWorldMatrix);
        return local.DecomposeTransform2D();
    }

    /// <summary>
    /// Stabilizes the Body -> Neck -> Head parent chain so head tilt/parallax pivots cleanly
    /// around the neck socket without introducing lateral neck drift.
    /// </summary>
    public static Transform2D ComputeStabilizedHeadLocalTransform(
        Vec2 headWorldPivot,
        float headWorldRotationDegrees,
        Matrix3x2 neckWorldMatrix)
    {
        Matrix3x2 desiredHeadWorld = new Transform2D(headWorldPivot, headWorldRotationDegrees, Vec2.One).ToMatrix3x2();
        return ComputeLocalTransformFromWorld(desiredHeadWorld, neckWorldMatrix);
    }
}
