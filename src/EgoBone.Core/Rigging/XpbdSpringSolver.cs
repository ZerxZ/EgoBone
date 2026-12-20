using EgoBone.Core.Math;
using EgoBone.Core.Models;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Mutable runtime simulation particle for an XPBD bone-chain link.
/// </summary>
public struct XpbdChainNodeState
{
    public Vec2 Position;
    public Vec2 PreviousPosition;
    public float RestLength;
    public float RestAngleRadians;
    public float SolvedAngleDeltaDegrees;
}

/// <summary>
/// Clean-room Extended Position Based Dynamics (XPBD) solver for 2D/2.5D hair, ribbon, cloth, and tail chains.
/// Deterministic under fixed sub-steps and bounded by MaxAngleDegrees.
/// </summary>
public sealed class XpbdSpringSolver
{
    private readonly XpbdChainNodeState[] _nodes;

    public EgoSpringChain Definition { get; }
    public ReadOnlySpan<XpbdChainNodeState> Nodes => _nodes;

    public XpbdSpringSolver(EgoSpringChain definition, ReadOnlySpan<Vec2> restWorldPositions)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        if (restWorldPositions.Length < 2)
        {
            throw new ArgumentException("XPBD spring chains require at least 2 positions (anchor + tip).", nameof(restWorldPositions));
        }

        _nodes = new XpbdChainNodeState[restWorldPositions.Length];
        for (int i = 0; i < restWorldPositions.Length; i++)
        {
            float restLen = i > 0 ? Vec2.Distance(restWorldPositions[i - 1], restWorldPositions[i]) : 0f;
            float restAngle = 0f;
            if (i > 0)
            {
                Vec2 delta = restWorldPositions[i] - restWorldPositions[i - 1];
                restAngle = MathF.Atan2(delta.Y, delta.X);
            }

            _nodes[i] = new XpbdChainNodeState
            {
                Position = restWorldPositions[i],
                PreviousPosition = restWorldPositions[i],
                RestLength = System.Math.Max(restLen, 1e-3f),
                RestAngleRadians = restAngle,
                SolvedAngleDeltaDegrees = 0f
            };
        }
    }

    /// <summary>
    /// Advances the chain simulation by deltaSeconds given the new world anchor position and external wind acceleration.
    /// </summary>
    public void Step(Vec2 anchorWorldPosition, float deltaSeconds, Vec2 windAcceleration = default)
    {
        if (deltaSeconds <= 0f)
        {
            return;
        }

        int subSteps = Definition.SubSteps;
        float h = System.Math.Min(deltaSeconds, 0.05f) / subSteps;
        float compliance = 1f / System.Math.Max(Definition.Stiffness, 0.01f);
        float dampingFactor = MathF.Pow(1f - System.Math.Clamp(Definition.Damping * 0.25f, 0f, 0.95f), 1f / subSteps);
        float maxAngleRad = Definition.MaxAngleDegrees * (MathF.PI / 180f);

        Vec2 gravityAccel = new(0f, -980f * Definition.Gravity);
        Vec2 externalAccel = gravityAccel + (windAcceleration * Definition.WindScale);

        for (int step = 0; step < subSteps; step++)
        {
            _nodes[0].PreviousPosition = _nodes[0].Position;
            _nodes[0].Position = anchorWorldPosition;

            for (int i = 1; i < _nodes.Length; i++)
            {
                Vec2 pos = _nodes[i].Position;
                Vec2 prev = _nodes[i].PreviousPosition;
                Vec2 velocity = (pos - prev) * dampingFactor;
                _nodes[i].PreviousPosition = pos;
                _nodes[i].Position = pos + velocity + (externalAccel * (h * h));
            }

            // Distance & angular restoration constraints (XPBD alpha = compliance / h^2)
            float alpha = compliance / (h * h);
            for (int i = 1; i < _nodes.Length; i++)
            {
                Vec2 parentPos = _nodes[i - 1].Position;
                Vec2 currentPos = _nodes[i].Position;
                Vec2 diff = currentPos - parentPos;
                float dist = diff.Length;
                if (dist < 1e-5f)
                {
                    diff = new Vec2(MathF.Cos(_nodes[i].RestAngleRadians), MathF.Sin(_nodes[i].RestAngleRadians));
                    dist = 1f;
                }

                float c = dist - _nodes[i].RestLength;
                float lambda = -c / (1f + alpha);
                Vec2 correction = (diff / dist) * lambda;
                currentPos += correction;

                // Soft spring pull toward rest orientation + hard angular clamp
                Vec2 dir = currentPos - parentPos;
                float currentAngle = MathF.Atan2(dir.Y, dir.X);
                float angleDelta = WrapAngleRadians(currentAngle - _nodes[i].RestAngleRadians);

                float springReturn = angleDelta * System.Math.Clamp(Definition.Stiffness * h * 0.4f, 0f, 0.5f);
                angleDelta -= springReturn;
                angleDelta = System.Math.Clamp(angleDelta, -maxAngleRad, maxAngleRad);

                float finalAngle = _nodes[i].RestAngleRadians + angleDelta;
                _nodes[i].Position = parentPos + new Vec2(MathF.Cos(finalAngle), MathF.Sin(finalAngle)) * _nodes[i].RestLength;
                _nodes[i].SolvedAngleDeltaDegrees = angleDelta * (180f / MathF.PI);
            }
        }
    }

    private static float WrapAngleRadians(float radians)
    {
        while (radians > MathF.PI)
        {
            radians -= MathF.Tau;
        }

        while (radians < -MathF.PI)
        {
            radians += MathF.Tau;
        }

        return radians;
    }
}
