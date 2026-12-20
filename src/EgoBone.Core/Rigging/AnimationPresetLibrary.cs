using EgoBone.Core.Models;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Built-in deterministic library of one-click procedural/keyframed animations (with framing-aware
/// retargeting), 12 expressive sticker presets (using Cubism 5-style Multiply/Screen dynamic colors
/// and vector sticker badges), and default/theme skins.
/// </summary>
public static class AnimationPresetLibrary
{
    private static readonly float[] SmoothEase = [0.25f, 0f, 0.75f, 1f];
    private static readonly float[] SnappyEase = [0.2f, 0.8f, 0.3f, 1f];

    /// <summary>
    /// Creates 10 ready-to-play normalized animations adapted to the target document's framing
    /// and available skeleton bones (automatically omitting leg timelines on bust/cowboy rigs).
    /// </summary>
    public static List<EgoAnimation> CreateStandardAnimations(EgoDocument doc)
    {
        HashSet<string> bones = new(doc.Bones.Select(static b => b.Id), StringComparer.Ordinal);
        bool hasLegs = doc.Framing == CharacterFramingMode.FullBody && bones.Contains("leg_l") && bones.Contains("leg_r");

        List<EgoAnimation> animations =
        [
            BuildIdleBreath(),
            BuildWaveHello(bones),
            BuildNodYes(),
            BuildShakeNo(),
            BuildHeadTiltCurious(),
            BuildShyFidget(bones),
            BuildCheerJump(bones, hasLegs),
            BuildSleepyDoze(),
            BuildVictoryPose(bones, hasLegs),
            BuildCameraShowcase()
        ];

        return animations;
    }

    /// <summary>
    /// Retargets a portable animation package onto a target EgoDocument, filtering out any bone
    /// timelines missing from the target skeleton (e.g. leg tracks on UpperBodyBust rigs).
    /// </summary>
    public static List<EgoAnimation> RetargetAnimations(EgoAnimationPackage package, EgoDocument target)
    {
        HashSet<string> targetBones = new(target.Bones.Select(static b => b.Id), StringComparer.Ordinal);
        List<EgoAnimation> retargeted = [];

        foreach (EgoAnimation anim in package.Animations)
        {
            List<EgoTimeline> kept = [];
            foreach (EgoTimeline tl in anim.Timelines)
            {
                if (tl.TargetType == EgoTimelineTarget.Parameter || targetBones.Contains(tl.TargetId))
                {
                    kept.Add(tl);
                }
            }

            if (kept.Count > 0)
            {
                retargeted.Add(new EgoAnimation
                {
                    Name = anim.Name,
                    DurationSeconds = anim.DurationSeconds,
                    Loop = anim.Loop,
                    Timelines = kept
                });
            }
        }

        return retargeted;
    }

    /// <summary>
    /// Creates 12 one-click expression &amp; sticker presets covering happy, wink, shy, surprised,
    /// thinking, sleepy, pout, starry glow, angry shadow, sad droop, smug, and neutral.
    /// Automatically binds Pass-5 drawn expression layers (blush_overlay, mouth_alt, eye_fx_overlay, emote_fx)
    /// via SlotOpacityOverrides when present in the target document.
    /// </summary>
    public static List<EgoExpressionPreset> CreateStandardExpressions(EgoDocument? doc = null)
    {
        HashSet<string> slotIds = doc is not null
            ? new(doc.Slots.Select(static s => s.Id), StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);

        string? FindSlot(string token) => slotIds.FirstOrDefault(id => id.Contains(token, StringComparison.OrdinalIgnoreCase));
        string? blushSlot = FindSlot("blush");
        string? mouthAltSlot = FindSlot("mouth_alt");
        string? mouthNeutralSlot = slotIds.FirstOrDefault(id =>
            id.Contains("mouth", StringComparison.OrdinalIgnoreCase) &&
            !id.Contains("mouth_alt", StringComparison.OrdinalIgnoreCase));
        string? eyeFxSlot = FindSlot("eye_fx");
        string? emoteFxSlot = FindSlot("emote_fx");

        List<EgoExpressionPreset> presets =
        [
            new()
            {
                Id = "neutral",
                Name = "Neutral",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = 0f, ["ParamAngleY"] = 0f, ["ParamAngleZ"] = 0f,
                    ["ParamEyeLOpen"] = 1f, ["ParamEyeROpen"] = 1f, ["ParamEyeBallX"] = 0f, ["ParamEyeBallY"] = 0f,
                    ["ParamCheek"] = 0f, ["ParamEarDroop"] = 0f
                },
                OverlayBadge = "none"
            },
            new()
            {
                Id = "happy",
                Name = "Happy Smile",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = 8f, ["ParamAngleY"] = 6f, ["ParamAngleZ"] = 5f,
                    ["ParamEyeLOpen"] = 0.05f, ["ParamEyeROpen"] = 0.05f, ["ParamCheek"] = blushSlot is not null ? 0.65f : 0.35f
                },
                SlotScreenColors = blushSlot is null
                    ? new(StringComparer.Ordinal) { ["face_base"] = [0.04f, 0.01f, 0.02f, 0f] }
                    : new(StringComparer.Ordinal),
                OverlayBadge = "sparkle"
            },
            new()
            {
                Id = "wink",
                Name = "Wink",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = 12f, ["ParamAngleY"] = 4f, ["ParamAngleZ"] = -7f,
                    ["ParamEyeLOpen"] = 1f, ["ParamEyeROpen"] = 0.0f,
                    ["ParamEyeBallX"] = 0.25f, ["ParamEyeBallY"] = 0.1f, ["ParamCheek"] = blushSlot is not null ? 0.55f : 0.35f
                },
                OverlayBadge = "heart"
            },
            new()
            {
                Id = "shy",
                Name = "Shy Blush",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = -14f, ["ParamAngleY"] = -9f, ["ParamAngleZ"] = 6f,
                    ["ParamEyeLOpen"] = 0.85f, ["ParamEyeROpen"] = 0.85f,
                    ["ParamEyeBallX"] = 0.55f, ["ParamEyeBallY"] = -0.25f,
                    ["ParamCheek"] = blushSlot is not null ? 1.0f : 0.48f, ["ParamEarDroop"] = 0.35f
                },
                SlotMultiplyColors = blushSlot is null
                    ? new(StringComparer.Ordinal) { ["face_base"] = [1.0f, 0.96f, 0.97f, 1f] }
                    : new(StringComparer.Ordinal),
                SlotScreenColors = blushSlot is null
                    ? new(StringComparer.Ordinal) { ["face_base"] = [0.05f, 0.01f, 0.02f, 0f] }
                    : new(StringComparer.Ordinal),
                OverlayBadge = "heart"
            },
            new()
            {
                Id = "surprised",
                Name = "Surprised",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = -4f, ["ParamAngleY"] = 12f, ["ParamAngleZ"] = -4f,
                    ["ParamEyeLOpen"] = 1f, ["ParamEyeROpen"] = 1f,
                    ["ParamEyeBallX"] = 0f, ["ParamEyeBallY"] = 0.25f, ["ParamMouthOpenY"] = 0.85f
                },
                SlotScreenColors = new(StringComparer.Ordinal)
                {
                    ["eye_r_iris"] = [0.22f, 0.16f, 0.24f, 0f],
                    ["eye_l_iris"] = [0.24f, 0.20f, 0.10f, 0f]
                },
                OverlayBadge = "exclaim"
            },
            new()
            {
                Id = "thinking",
                Name = "Curious ?",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = -16f, ["ParamAngleY"] = 7f, ["ParamAngleZ"] = 10f,
                    ["ParamEyeLOpen"] = 0.92f, ["ParamEyeROpen"] = 0.92f,
                    ["ParamEyeBallX"] = -0.55f, ["ParamEyeBallY"] = 0.45f
                },
                OverlayBadge = "question"
            },
            new()
            {
                Id = "sleepy",
                Name = "Sleepy Zzz",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = 6f, ["ParamAngleY"] = -13f, ["ParamAngleZ"] = -8f,
                    ["ParamEyeLOpen"] = 0f, ["ParamEyeROpen"] = 0f,
                    ["ParamCheek"] = blushSlot is not null ? 0.4f : 0.25f, ["ParamEarDroop"] = 0.55f
                },
                SlotMultiplyColors = new(StringComparer.Ordinal)
                {
                    ["face_base"] = [0.96f, 0.94f, 1.0f, 1f]
                },
                OverlayBadge = "zzz"
            },
            new()
            {
                Id = "pout",
                Name = "Pout Hmph",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = 20f, ["ParamAngleY"] = -5f, ["ParamAngleZ"] = -6f,
                    ["ParamEyeLOpen"] = 0.78f, ["ParamEyeROpen"] = 0.78f,
                    ["ParamEyeBallX"] = -0.65f, ["ParamEyeBallY"] = 0.15f, ["ParamCheek"] = blushSlot is not null ? 0.7f : 0.30f
                },
                OverlayBadge = "anger"
            },
            new()
            {
                Id = "starry_glow",
                Name = "Starry Glow",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = -8f, ["ParamAngleY"] = 11f, ["ParamAngleZ"] = 4f,
                    ["ParamEyeLOpen"] = 1f, ["ParamEyeROpen"] = 1f,
                    ["ParamEyeBallX"] = 0.15f, ["ParamEyeBallY"] = 0.35f, ["ParamCheek"] = blushSlot is not null ? 0.55f : 0.32f
                },
                SlotScreenColors = new(StringComparer.Ordinal)
                {
                    ["eye_r_iris"] = [0.30f, 0.18f, 0.28f, 0f],
                    ["eye_l_iris"] = [0.32f, 0.26f, 0.10f, 0f],
                    ["headwear_cat_ears"] = [0.16f, 0.14f, 0.28f, 0f]
                },
                OverlayBadge = "sparkle"
            },
            new()
            {
                Id = "sweat_panic",
                Name = "Oops Sweat",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = 14f, ["ParamAngleY"] = -8f, ["ParamAngleZ"] = 7f,
                    ["ParamEyeLOpen"] = 0.72f, ["ParamEyeROpen"] = 0.95f,
                    ["ParamEyeBallX"] = 0.55f, ["ParamEyeBallY"] = -0.35f, ["ParamEarDroop"] = 0.45f
                },
                OverlayBadge = "sweat"
            },
            new()
            {
                Id = "sad_droop",
                Name = "Sad Droop",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = -10f, ["ParamAngleY"] = -14f, ["ParamAngleZ"] = -9f,
                    ["ParamEyeLOpen"] = 0.58f, ["ParamEyeROpen"] = 0.58f,
                    ["ParamEyeBallX"] = 0f, ["ParamEyeBallY"] = -0.55f, ["ParamEarDroop"] = 0.85f
                },
                SlotMultiplyColors = new(StringComparer.Ordinal)
                {
                    ["face_base"] = [0.94f, 0.94f, 0.99f, 1f],
                    ["hair_bangs"] = [0.93f, 0.93f, 0.99f, 1f]
                },
                OverlayBadge = "sweat"
            },
            new()
            {
                Id = "smug",
                Name = "Smug Proud",
                ParameterOverrides = new(StringComparer.Ordinal)
                {
                    ["ParamAngleX"] = -15f, ["ParamAngleY"] = 9f, ["ParamAngleZ"] = -6f,
                    ["ParamEyeLOpen"] = 0.68f, ["ParamEyeROpen"] = 0.68f,
                    ["ParamEyeBallX"] = 0.45f, ["ParamEyeBallY"] = -0.15f, ["ParamCheek"] = blushSlot is not null ? 0.45f : 0.25f
                },
                OverlayBadge = "sparkle"
            }
        ];

        // Wire Pass-5 drawn expression overlay slots cleanly when present in the character rig
        foreach (EgoExpressionPreset preset in presets)
        {
            if (blushSlot is not null)
            {
                float blushAlpha = preset.Id switch
                {
                    "shy" => 1.0f,
                    "pout" => 0.75f,
                    "happy" => 0.70f,
                    "wink" => 0.65f,
                    "starry_glow" => 0.55f,
                    "smug" => 0.45f,
                    "sleepy" => 0.35f,
                    _ => 0f
                };
                if (blushAlpha > 0f)
                {
                    preset.SlotOpacityOverrides[blushSlot] = blushAlpha;
                }
            }

            if (mouthAltSlot is not null && preset.Id is "happy" or "wink" or "starry_glow" or "smug")
            {
                preset.SlotOpacityOverrides[mouthAltSlot] = 1.0f;
                if (mouthNeutralSlot is not null)
                {
                    preset.SlotOpacityOverrides[mouthNeutralSlot] = 0.0f;
                }
            }

            if (eyeFxSlot is not null)
            {
                float fxAlpha = preset.Id switch
                {
                    "starry_glow" => 1.0f,
                    "surprised" => 0.80f,
                    "smug" => 0.65f,
                    "wink" => 0.55f,
                    _ => 0f
                };
                if (fxAlpha > 0f)
                {
                    preset.SlotOpacityOverrides[eyeFxSlot] = fxAlpha;
                }
            }

            if (emoteFxSlot is not null && preset.Id is "sweat_panic" or "sad_droop")
            {
                preset.SlotOpacityOverrides[emoteFxSlot] = 1.0f;
            }
        }

        return presets;
    }

    /// <summary>
    /// Creates a default skin plus built-in dynamic outfit palette / accessory-toggle skins
    /// so one-click outfit switching works immediately out of the box (and can be extended via .eskin).
    /// </summary>
    public static List<EgoSkin> CreateDefaultSkins(EgoDocument doc)
    {
        Dictionary<string, string> defaultMap = new(StringComparer.Ordinal);
        foreach (EgoSlot slot in doc.Slots)
        {
            if (!string.IsNullOrEmpty(slot.AttachmentName))
            {
                defaultMap[slot.Id] = slot.AttachmentName;
            }
        }

        List<EgoSkin> skins =
        [
            new()
            {
                Id = "default",
                Name = "Original Starlight",
                SlotAttachments = new Dictionary<string, string>(defaultMap, StringComparer.Ordinal)
            }
        ];

        // Outfit variant 2: Crimson Velvet / Rose Gold palette tint on clothing slots
        Dictionary<string, float[]> roseMultiply = new(StringComparer.Ordinal);
        Dictionary<string, float[]> roseScreen = new(StringComparer.Ordinal);
        foreach (EgoSlot slot in doc.Slots)
        {
            string lower = slot.Id.ToLowerInvariant();
            if (lower.Contains("body") || lower.Contains("arm"))
            {
                roseMultiply[slot.Id] = [1.08f, 0.80f, 0.88f, 1f];
                roseScreen[slot.Id] = [0.09f, 0.01f, 0.04f, 0f];
            }
            else if (lower.Contains("headwear") || lower.Contains("cat_ear"))
            {
                roseScreen[slot.Id] = [0.12f, 0.04f, 0.06f, 0f];
            }
        }

        skins.Add(new EgoSkin
        {
            Id = "crimson_velvet",
            Name = "Crimson Velvet",
            SlotAttachments = new Dictionary<string, string>(defaultMap, StringComparer.Ordinal),
            SlotMultiplyColors = roseMultiply,
            SlotScreenColors = roseScreen
        });

        // Outfit variant 3: Cyber Mint / Moonlight theme + optional accessory-off casual look
        Dictionary<string, float[]> moonMultiply = new(StringComparer.Ordinal);
        Dictionary<string, float[]> moonScreen = new(StringComparer.Ordinal);
        foreach (EgoSlot slot in doc.Slots)
        {
            string lower = slot.Id.ToLowerInvariant();
            if (lower.Contains("body") || lower.Contains("arm"))
            {
                moonMultiply[slot.Id] = [0.86f, 1.02f, 1.12f, 1f];
                moonScreen[slot.Id] = [0.02f, 0.09f, 0.14f, 0f];
            }
        }

        skins.Add(new EgoSkin
        {
            Id = "moonlight_prism",
            Name = "Moonlight Prism",
            SlotAttachments = new Dictionary<string, string>(defaultMap, StringComparer.Ordinal),
            SlotMultiplyColors = moonMultiply,
            SlotScreenColors = moonScreen
        });

        // Outfit variant 4: Casual (hides headwear accessories if a headwear slot exists)
        string? headwearSlot = doc.Slots.FirstOrDefault(static s =>
            s.Id.Contains("headwear", StringComparison.OrdinalIgnoreCase) ||
            s.Id.Contains("hat", StringComparison.OrdinalIgnoreCase))?.Id;
        if (headwearSlot is not null)
        {
            Dictionary<string, string> casualMap = new(defaultMap, StringComparer.Ordinal)
            {
                [headwearSlot] = string.Empty
            };
            skins.Add(new EgoSkin
            {
                Id = "casual_no_headwear",
                Name = "No Headwear",
                SlotAttachments = casualMap
            });
        }

        return skins;
    }

    private static EgoAnimation BuildIdleBreath() =>
        new()
        {
            Name = "idle",
            DurationSeconds = 3.2f,
            Loop = true,
            Timelines =
            [
                ParamCurve("ParamAngleX", (0f, -3.5f), (1.6f, 3.5f), (3.2f, -3.5f)),
                ParamCurve("ParamAngleY", (0f, -1.5f), (0.8f, 2.0f), (2.4f, -2.0f), (3.2f, -1.5f)),
                ParamCurve("ParamBreath", (0f, 0.8f), (1.6f, 1.35f), (3.2f, 0.8f)),
                BoneCurve("body", EgoTimelineTarget.Translate, (0f, 0f, 0f), (1.6f, 0f, 4.5f), (3.2f, 0f, 0f))
            ]
        };

    private static EgoAnimation BuildWaveHello(HashSet<string> bones)
    {
        List<EgoTimeline> tls =
        [
            ParamCurve("ParamAngleX", (0f, 0f), (0.35f, 10f), (1.45f, 12f), (2.0f, 0f)),
            ParamCurve("ParamAngleY", (0f, 0f), (0.35f, 6f), (1.45f, 5f), (2.0f, 0f)),
            ParamCurve("ParamAngleZ", (0f, 0f), (0.35f, -5f), (1.45f, -4f), (2.0f, 0f)),
            ParamCurve("ParamCheek", (0f, 0.1f), (0.4f, 0.65f), (1.6f, 0.55f), (2.0f, 0.1f)),
            BoneCurve("body", EgoTimelineTarget.Rotate, (0f, 0f, 0f), (0.4f, -2.5f, 0f), (1.5f, -2.0f, 0f), (2.0f, 0f, 0f))
        ];

        if (bones.Contains("arm_l"))
        {
            tls.Add(BoneCurve("arm_l", EgoTimelineTarget.Rotate,
                (0f, 0f, 0f), (0.3f, 14f, 0f), (0.65f, 4f, 0f), (1.0f, 15f, 0f), (1.35f, 4f, 0f), (1.65f, 12f, 0f), (2.0f, 0f, 0f)));
        }

        return new EgoAnimation { Name = "wave_hello", DurationSeconds = 2.0f, Loop = true, Timelines = tls };
    }

    private static EgoAnimation BuildNodYes() =>
        new()
        {
            Name = "nod_yes",
            DurationSeconds = 1.4f,
            Loop = true,
            Timelines =
            [
                ParamCurve("ParamAngleY", (0f, 4f), (0.32f, -15f), (0.68f, 6f), (1.02f, -13f), (1.4f, 4f)),
                ParamCurve("ParamEyeLOpen", (0f, 1f), (0.28f, 0.15f), (0.55f, 1f), (1.4f, 1f)),
                ParamCurve("ParamEyeROpen", (0f, 1f), (0.28f, 0.15f), (0.55f, 1f), (1.4f, 1f)),
                BoneCurve("body", EgoTimelineTarget.Translate, (0f, 0f, 1f), (0.32f, 0f, -3.5f), (0.68f, 0f, 2f), (1.02f, 0f, -3f), (1.4f, 0f, 1f))
            ]
        };

    private static EgoAnimation BuildShakeNo() =>
        new()
        {
            Name = "shake_no",
            DurationSeconds = 1.6f,
            Loop = true,
            Timelines =
            [
                ParamCurve("ParamAngleX", (0f, 0f), (0.28f, -20f), (0.68f, 20f), (1.08f, -16f), (1.36f, 10f), (1.6f, 0f)),
                ParamCurve("ParamEyeBallX", (0f, 0f), (0.28f, 0.4f), (0.68f, -0.4f), (1.08f, 0.3f), (1.6f, 0f)),
                ParamCurve("ParamAngleY", (0f, -2f), (0.8f, -4f), (1.6f, -2f))
            ]
        };

    private static EgoAnimation BuildHeadTiltCurious() =>
        new()
        {
            Name = "head_tilt_curious",
            DurationSeconds = 2.6f,
            Loop = true,
            Timelines =
            [
                ParamCurve("ParamAngleX", (0f, 0f), (0.65f, -14f), (1.85f, -12f), (2.6f, 0f)),
                ParamCurve("ParamAngleY", (0f, 0f), (0.65f, 8f), (1.85f, 7f), (2.6f, 0f)),
                ParamCurve("ParamAngleZ", (0f, 0f), (0.65f, 11f), (1.85f, 10f), (2.6f, 0f)),
                ParamCurve("ParamEyeBallX", (0f, 0f), (0.65f, 0.45f), (1.85f, 0.4f), (2.6f, 0f)),
                ParamCurve("ParamEyeBallY", (0f, 0f), (0.65f, 0.25f), (1.85f, 0.25f), (2.6f, 0f))
            ]
        };

    private static EgoAnimation BuildShyFidget(HashSet<string> bones)
    {
        List<EgoTimeline> tls =
        [
            ParamCurve("ParamAngleX", (0f, -8f), (1.2f, -16f), (2.4f, -8f)),
            ParamCurve("ParamAngleY", (0f, -7f), (1.2f, -12f), (2.4f, -7f)),
            ParamCurve("ParamEyeBallX", (0f, 0.35f), (1.2f, 0.65f), (2.4f, 0.35f)),
            ParamCurve("ParamCheek", (0f, 0.7f), (1.2f, 1.0f), (2.4f, 0.7f)),
            BoneCurve("body", EgoTimelineTarget.Rotate, (0f, -2f, 0f), (1.2f, 2f, 0f), (2.4f, -2f, 0f))
        ];
        if (bones.Contains("arm_r"))
        {
            tls.Add(BoneCurve("arm_r", EgoTimelineTarget.Rotate, (0f, -2f, 0f), (1.2f, 3f, 0f), (2.4f, -2f, 0f)));
        }

        return new EgoAnimation { Name = "shy_fidget", DurationSeconds = 2.4f, Loop = true, Timelines = tls };
    }

    private static EgoAnimation BuildCheerJump(HashSet<string> bones, bool hasLegs)
    {
        List<EgoTimeline> tls =
        [
            ParamCurve("ParamAngleY", (0f, -4f), (0.35f, 12f), (0.7f, -2f), (1.05f, 11f), (1.4f, -4f)),
            ParamCurve("ParamAngleX", (0f, -6f), (0.7f, 6f), (1.4f, -6f)),
            ParamCurve("ParamCheek", (0f, 0.6f), (0.7f, 0.85f), (1.4f, 0.6f)),
            BoneCurve("body", EgoTimelineTarget.Translate,
                (0f, 0f, -4f), (0.35f, 0f, hasLegs ? 14f : 7f), (0.7f, 0f, -4f), (1.05f, 0f, hasLegs ? 12f : 6f), (1.4f, 0f, -4f))
        ];
        if (bones.Contains("arm_l"))
        {
            tls.Add(BoneCurve("arm_l", EgoTimelineTarget.Rotate, (0f, -4f, 0f), (0.35f, 12f, 0f), (0.7f, -4f, 0f), (1.05f, 11f, 0f), (1.4f, -4f, 0f)));
        }

        if (bones.Contains("arm_r"))
        {
            tls.Add(BoneCurve("arm_r", EgoTimelineTarget.Rotate, (0f, 3f, 0f), (0.35f, -8f, 0f), (0.7f, 3f, 0f), (1.05f, -7f, 0f), (1.4f, 3f, 0f)));
        }

        return new EgoAnimation { Name = "cheer_jump", DurationSeconds = 1.4f, Loop = true, Timelines = tls };
    }

    private static EgoAnimation BuildSleepyDoze() =>
        new()
        {
            Name = "sleepy_doze",
            DurationSeconds = 3.6f,
            Loop = true,
            Timelines =
            [
                ParamCurve("ParamAngleY", (0f, -6f), (2.2f, -18f), (2.55f, -2f), (3.6f, -6f)),
                ParamCurve("ParamAngleZ", (0f, -4f), (2.2f, -10f), (2.55f, -1f), (3.6f, -4f)),
                ParamCurve("ParamEyeLOpen", (0f, 0.35f), (1.8f, 0f), (2.45f, 0.85f), (3.6f, 0.35f)),
                ParamCurve("ParamEyeROpen", (0f, 0.35f), (1.8f, 0f), (2.45f, 0.85f), (3.6f, 0.35f)),
                ParamCurve("ParamEarDroop", (0f, 0.4f), (2.2f, 0.85f), (2.6f, 0.25f), (3.6f, 0.4f))
            ]
        };

    private static EgoAnimation BuildVictoryPose(HashSet<string> bones, bool hasLegs)
    {
        List<EgoTimeline> tls =
        [
            ParamCurve("ParamAngleX", (0f, 0f), (0.4f, -12f), (1.8f, -10f), (2.4f, 0f)),
            ParamCurve("ParamAngleY", (0f, 0f), (0.4f, 9f), (1.8f, 8f), (2.4f, 0f)),
            ParamCurve("ParamEyeROpen", (0f, 1f), (0.35f, 0f), (1.85f, 0f), (2.4f, 1f)),
            ParamCurve("ParamCheek", (0f, 0.2f), (0.4f, 0.65f), (1.8f, 0.65f), (2.4f, 0.2f)),
            BoneCurve("body", EgoTimelineTarget.Translate, (0f, 0f, 0f), (0.4f, 0f, hasLegs ? 8f : 4f), (1.8f, 0f, hasLegs ? 6f : 3f), (2.4f, 0f, 0f))
        ];
        if (bones.Contains("arm_l"))
        {
            tls.Add(BoneCurve("arm_l", EgoTimelineTarget.Rotate, (0f, 0f, 0f), (0.4f, 12f, 0f), (1.8f, 10f, 0f), (2.4f, 0f, 0f)));
        }

        return new EgoAnimation { Name = "victory_pose", DurationSeconds = 2.4f, Loop = true, Timelines = tls };
    }

    private static EgoAnimation BuildCameraShowcase() =>
        new()
        {
            Name = "camera_showcase",
            DurationSeconds = 6.0f,
            Loop = true,
            Timelines =
            [
                ParamCurve("ParamAngleX", (0f, 0f), (1.5f, 24f), (3.0f, 0f), (4.5f, -24f), (6.0f, 0f)),
                ParamCurve("ParamAngleY", (0f, 0f), (1.5f, -10f), (3.0f, 10f), (4.5f, 8f), (6.0f, 0f)),
                ParamCurve("ParamEyeBallX", (0f, 0f), (1.5f, 0.65f), (3.0f, 0f), (4.5f, -0.65f), (6.0f, 0f)),
                ParamCurve("ParamEyeBallY", (0f, 0f), (1.5f, -0.3f), (3.0f, 0.35f), (4.5f, 0.25f), (6.0f, 0f))
            ]
        };

    private static EgoTimeline ParamCurve(string paramId, params (float t, float v)[] keys) =>
        new()
        {
            TargetId = paramId,
            TargetType = EgoTimelineTarget.Parameter,
            Keyframes =
            [
                .. keys.Select(static k => new EgoKeyframe
                {
                    TimeSeconds = k.t,
                    ValueX = k.v,
                    Curve = EgoCurveType.Bezier,
                    BezierHandles = SmoothEase
                })
            ]
        };

    private static EgoTimeline BoneCurve(string boneId, EgoTimelineTarget target, params (float t, float vx, float vy)[] keys) =>
        new()
        {
            TargetId = boneId,
            TargetType = target,
            Keyframes =
            [
                .. keys.Select(static k => new EgoKeyframe
                {
                    TimeSeconds = k.t,
                    ValueX = k.vx,
                    ValueY = k.vy,
                    Curve = EgoCurveType.Bezier,
                    BezierHandles = SnappyEase
                })
            ]
        };
}
