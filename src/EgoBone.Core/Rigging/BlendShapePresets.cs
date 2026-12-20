using EgoBone.Core.Math;
using EgoBone.Core.Models;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Standard parameter presets covering Live2D Cubism conventions, 5 Japanese vowel lip-sync channels,
/// and all 52 ARKit facial blendshapes, plus framing-aware humanoid skeleton scaffolding.
/// </summary>
public static class BlendShapePresets
{
    public static readonly string[] ArKit52Names =
    [
        "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight",
        "cheekPuff", "cheekSquintLeft", "cheekSquintRight",
        "eyeBlinkLeft", "eyeBlinkRight", "eyeLookDownLeft", "eyeLookDownRight",
        "eyeLookInLeft", "eyeLookInRight", "eyeLookOutLeft", "eyeLookOutRight",
        "eyeLookUpLeft", "eyeLookUpRight", "eyeSquintLeft", "eyeSquintRight",
        "eyeWideLeft", "eyeWideRight",
        "jawForward", "jawLeft", "jawOpen", "jawRight",
        "mouthClose", "mouthDimpleLeft", "mouthDimpleRight", "mouthFrownLeft", "mouthFrownRight",
        "mouthFunnel", "mouthLeft", "mouthLowerDownLeft", "mouthLowerDownRight",
        "mouthPressLeft", "mouthPressRight", "mouthPucker", "mouthRight",
        "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
        "mouthSmileLeft", "mouthSmileRight", "mouthStretchLeft", "mouthStretchRight",
        "mouthUpperUpLeft", "mouthUpperUpRight",
        "noseSneerLeft", "noseSneerRight", "tongueOut"
    ];

    public static readonly string[] Vowel5Names =
    [
        "VowelA", "VowelI", "VowelU", "VowelE", "VowelO"
    ];

    /// <summary>
    /// Creates the complete standard EgoBone parameter list: Live2D head/body/eyes/mouth/breath,
    /// 5 vowels (a/i/u/e/o), and ARKit 52 blendshape parameters.
    /// </summary>
    public static List<EgoParameter> CreateStandardParameters()
    {
        List<EgoParameter> parameters =
        [
            new() { Id = "ParamAngleX", DisplayName = "Head Yaw X", Group = "Head", MinValue = -30f, MaxValue = 30f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamAngleY", DisplayName = "Head Pitch Y", Group = "Head", MinValue = -30f, MaxValue = 30f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamAngleZ", DisplayName = "Head Roll Z", Group = "Head", MinValue = -30f, MaxValue = 30f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamBodyAngleX", DisplayName = "Body X", Group = "Body", MinValue = -10f, MaxValue = 10f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamBodyAngleY", DisplayName = "Body Y", Group = "Body", MinValue = -10f, MaxValue = 10f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamBodyAngleZ", DisplayName = "Body Z", Group = "Body", MinValue = -10f, MaxValue = 10f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamBreath", DisplayName = "Breath", Group = "Body", MinValue = 0f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamEyeLOpen", DisplayName = "Left Eye Open", Group = "Eyes", MinValue = 0f, MaxValue = 1f, DefaultValue = 1f, CurrentValue = 1f },
            new() { Id = "ParamEyeROpen", DisplayName = "Right Eye Open", Group = "Eyes", MinValue = 0f, MaxValue = 1f, DefaultValue = 1f, CurrentValue = 1f },
            new() { Id = "ParamEyeBallX", DisplayName = "Eyeball X", Group = "Eyes", MinValue = -1f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamEyeBallY", DisplayName = "Eyeball Y", Group = "Eyes", MinValue = -1f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamBrowLY", DisplayName = "Left Brow Y", Group = "Brows", MinValue = -1f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamBrowRY", DisplayName = "Right Brow Y", Group = "Brows", MinValue = -1f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamMouthOpenY", DisplayName = "Mouth Open", Group = "Mouth", MinValue = 0f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamMouthForm", DisplayName = "Mouth Form", Group = "Mouth", MinValue = -1f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f },
            new() { Id = "ParamCheek", DisplayName = "Cheek Blush", Group = "Expression", MinValue = 0f, MaxValue = 1f, DefaultValue = 0f, CurrentValue = 0f }
        ];

        foreach (string vowel in Vowel5Names)
        {
            parameters.Add(new EgoParameter
            {
                Id = vowel,
                DisplayName = vowel,
                Group = "LipSync",
                MinValue = 0f,
                MaxValue = 1f,
                DefaultValue = 0f,
                CurrentValue = 0f
            });
        }

        foreach (string arkit in ArKit52Names)
        {
            parameters.Add(new EgoParameter
            {
                Id = $"ARKit_{arkit}",
                DisplayName = arkit,
                Group = "ARKit52",
                MinValue = 0f,
                MaxValue = 1f,
                DefaultValue = 0f,
                CurrentValue = 0f
            });
        }

        return parameters;
    }

    /// <summary>
    /// Builds a framing-aware default humanoid skeleton with Body -> Neck -> Head parent-chain stabilization.
    /// Omits lower legs/feet for CowboyShot and UpperBodyBust characters.
    /// </summary>
    public static List<EgoBoneNode> CreateFramingAwareSkeleton(
        CharacterFramingMode framing,
        PixelBbox opaqueBounds,
        Vec2 rootOriginImagePx)
    {
        float charHeight = System.Math.Max(100f, opaqueBounds.Height);
        float centerX = opaqueBounds.IsEmpty ? rootOriginImagePx.X : opaqueBounds.Center.X;
        float topY = opaqueBounds.IsEmpty ? 0f : opaqueBounds.Y;

        Vec2 ToWorld(float imgX, float imgY) => new Vec2(imgX, imgY).ImageToEgoWorld(rootOriginImagePx);

        float hipYRatio = framing switch
        {
            CharacterFramingMode.FullBody => 0.50f,
            CharacterFramingMode.CowboyShot => 0.85f,
            CharacterFramingMode.UpperBodyBust => 0.98f,
            _ => 0.50f
        };

        float neckYRatio = framing switch
        {
            CharacterFramingMode.FullBody => 0.22f,
            CharacterFramingMode.CowboyShot => 0.30f,
            CharacterFramingMode.UpperBodyBust => 0.42f,
            _ => 0.22f
        };

        float headYRatio = framing switch
        {
            CharacterFramingMode.FullBody => 0.17f,
            CharacterFramingMode.CowboyShot => 0.23f,
            CharacterFramingMode.UpperBodyBust => 0.33f,
            _ => 0.17f
        };

        Vec2 rootWorld = Vec2.Zero;
        Vec2 hipsWorld = ToWorld(centerX, topY + (charHeight * hipYRatio));
        Vec2 bodyWorld = ToWorld(centerX, topY + (charHeight * ((hipYRatio + neckYRatio) * 0.5f)));
        Vec2 neckWorld = ToWorld(centerX, topY + (charHeight * neckYRatio));
        Vec2 headWorld = ToWorld(centerX, topY + (charHeight * headYRatio));
        Vec2 hairBackWorld = ToWorld(centerX, topY + (charHeight * (headYRatio - 0.04f)));
        Vec2 hairFrontWorld = ToWorld(centerX, topY + (charHeight * (headYRatio - 0.06f)));

        float shoulderOffsetX = opaqueBounds.Width * 0.18f;
        float shoulderY = topY + (charHeight * (neckYRatio + 0.04f));
        Vec2 armLWorld = ToWorld(centerX - shoulderOffsetX, shoulderY);
        Vec2 armRWorld = ToWorld(centerX + shoulderOffsetX, shoulderY);

        List<EgoBoneNode> bones =
        [
            new() { Id = "root", Name = "root", ParentId = null, LocalTransform = new Transform2D(rootWorld, 0f, Vec2.One), Length = 0f, Role = "root" },
            new() { Id = "hips", Name = "hips", ParentId = "root", LocalTransform = new Transform2D(hipsWorld - rootWorld, 0f, Vec2.One), Length = charHeight * 0.10f, Role = "hips" },
            new() { Id = "body", Name = "body", ParentId = "hips", LocalTransform = new Transform2D(bodyWorld - hipsWorld, 0f, Vec2.One), Length = charHeight * 0.18f, Role = "body" },
            new() { Id = "neck", Name = "neck", ParentId = "body", LocalTransform = new Transform2D(neckWorld - bodyWorld, 0f, Vec2.One), Length = charHeight * 0.05f, Role = "neck" },
            new() { Id = "head", Name = "head", ParentId = "neck", LocalTransform = new Transform2D(headWorld - neckWorld, 0f, Vec2.One), Length = charHeight * 0.15f, Role = "head" },
            new() { Id = "hair_back", Name = "hair_back", ParentId = "head", LocalTransform = new Transform2D(hairBackWorld - headWorld, -90f, Vec2.One), Length = charHeight * 0.18f, Role = "hair" },
            new() { Id = "hair_front", Name = "hair_front", ParentId = "head", LocalTransform = new Transform2D(hairFrontWorld - headWorld, -90f, Vec2.One), Length = charHeight * 0.10f, Role = "hair" },
            new() { Id = "arm_l", Name = "arm_l", ParentId = "body", LocalTransform = new Transform2D(armLWorld - bodyWorld, -105f, Vec2.One), Length = charHeight * 0.20f, Role = "arm_l" },
            new() { Id = "arm_r", Name = "arm_r", ParentId = "body", LocalTransform = new Transform2D(armRWorld - bodyWorld, -75f, Vec2.One), Length = charHeight * 0.20f, Role = "arm_r" }
        ];

        if (framing == CharacterFramingMode.FullBody)
        {
            float hipOffsetX = opaqueBounds.Width * 0.11f;
            float hipPxY = topY + (charHeight * hipYRatio);
            float kneePxY = topY + (charHeight * 0.75f);

            Vec2 legLWorld = ToWorld(centerX - hipOffsetX, hipPxY);
            Vec2 legRWorld = ToWorld(centerX + hipOffsetX, hipPxY);
            Vec2 shinLWorld = ToWorld(centerX - hipOffsetX, kneePxY);
            Vec2 shinRWorld = ToWorld(centerX + hipOffsetX, kneePxY);

            bones.Add(new EgoBoneNode { Id = "leg_l", Name = "leg_l", ParentId = "hips", LocalTransform = new Transform2D(legLWorld - hipsWorld, -90f, Vec2.One), Length = charHeight * 0.23f, Role = "leg_l" });
            bones.Add(new EgoBoneNode { Id = "shin_l", Name = "shin_l", ParentId = "leg_l", LocalTransform = new Transform2D(shinLWorld - legLWorld, 0f, Vec2.One), Length = charHeight * 0.23f, Role = "shin_l" });
            bones.Add(new EgoBoneNode { Id = "leg_r", Name = "leg_r", ParentId = "hips", LocalTransform = new Transform2D(legRWorld - hipsWorld, -90f, Vec2.One), Length = charHeight * 0.23f, Role = "leg_r" });
            bones.Add(new EgoBoneNode { Id = "shin_r", Name = "shin_r", ParentId = "leg_r", LocalTransform = new Transform2D(shinRWorld - legRWorld, 0f, Vec2.One), Length = charHeight * 0.23f, Role = "shin_r" });
        }

        return bones;
    }
}
