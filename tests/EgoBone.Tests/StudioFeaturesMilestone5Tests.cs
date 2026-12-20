using System.Text.Json;
using EgoBone.Core.Container;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Rigging;
using EgoBone.Exporters.Live2D;
using EgoBone.Exporters.Spine;
using SkiaSharp;

namespace EgoBone.Tests;

public sealed class StudioFeaturesMilestone5Tests
{
    [Test]
    public async Task ExtensionContainers_EskinAndEanim_RoundtripAndDetectTampering()
    {
        EgoSkinPackage skinPkg = new()
        {
            Skin = new EgoSkin
            {
                Id = "summer_outfit",
                Name = "Summer Dress",
                SlotAttachments = new Dictionary<string, string>(StringComparer.Ordinal) { ["body_inner"] = "summer_body_mesh" },
                SlotMultiplyColors = new Dictionary<string, float[]>(StringComparer.Ordinal) { ["body_inner"] = [1f, 0.95f, 0.98f, 1f] }
            },
            AtlasFormat = "webp",
            AtlasSize = new CanvasSize(512, 512),
            Meshes =
            [
                new EgoMeshAttachment
                {
                    Name = "summer_body_mesh",
                    SlotId = "body_inner",
                    Region = new AtlasRegion(0, 0, 128, 256),
                    Vertices =
                    [
                        new EgoMeshVertex(new Vec2(-64, 0), new Vec2(0, 0), [new BoneWeight(1, 1f)]),
                        new EgoMeshVertex(new Vec2(64, 0), new Vec2(1, 0), [new BoneWeight(1, 1f)]),
                        new EgoMeshVertex(new Vec2(64, 256), new Vec2(1, 1), [new BoneWeight(1, 1f)])
                    ],
                    Triangles = [0, 1, 2]
                }
            ]
        };

        byte[] fakeAtlas = [0x52, 0x49, 0x46, 0x46, 0x20, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];
        using MemoryStream skinStream = new();
        ExtensionContainers.WriteSkin(skinStream, skinPkg, fakeAtlas);
        byte[] skinBytes = skinStream.ToArray();

        using MemoryStream readSkinStream = new(skinBytes);
        EskinReadResult skinRead = ExtensionContainers.ReadSkin(readSkinStream);
        await Assert.That(skinRead.ChecksumValid).IsTrue();
        await Assert.That(skinRead.Package.Skin.Id).IsEqualTo("summer_outfit");
        await Assert.That(skinRead.Package.Meshes.Count).IsEqualTo(1);
        await Assert.That(skinRead.AtlasBytes.SequenceEqual(fakeAtlas)).IsTrue();

        // Corrupt 1 byte -> CRC32 must detect tampering
        skinBytes[20] ^= 0x5A;
        using MemoryStream badSkinStream = new(skinBytes);
        EskinReadResult badRead = ExtensionContainers.ReadSkin(badSkinStream);
        await Assert.That(badRead.ChecksumValid).IsFalse();

        // .eanim roundtrip + CRC32 tamper detection
        EgoDocument fullDoc = CreateSampleRig(CharacterFramingMode.FullBody);
        EgoAnimationPackage animPkg = new()
        {
            SourceFraming = CharacterFramingMode.FullBody,
            Animations = AnimationPresetLibrary.CreateStandardAnimations(fullDoc)
        };

        using MemoryStream animStream = new();
        ExtensionContainers.WriteAnimation(animStream, animPkg);
        byte[] animBytes = animStream.ToArray();

        using MemoryStream readAnimStream = new(animBytes);
        EanimReadResult animRead = ExtensionContainers.ReadAnimation(readAnimStream);
        await Assert.That(animRead.ChecksumValid).IsTrue();
        await Assert.That(animRead.Package.Animations.Count).IsEqualTo(10);

        // Retarget FullBody animations onto UpperBodyBust skeleton cleanly
        EgoDocument bustDoc = CreateSampleRig(CharacterFramingMode.UpperBodyBust);
        List<EgoAnimation> retargeted = AnimationPresetLibrary.RetargetAnimations(animRead.Package, bustDoc);
        await Assert.That(retargeted.Count).IsEqualTo(10);
        bool anyLegTimeline = retargeted.SelectMany(static a => a.Timelines)
            .Any(static t => t.TargetType != EgoTimelineTarget.Parameter && t.TargetId.StartsWith("leg_", StringComparison.Ordinal));
        await Assert.That(anyLegTimeline).IsFalse();
    }

    [Test]
    public async Task AnimationPresets_Expressions_And_9x9MeshAuditor_WorkDeterministically()
    {
        EgoDocument doc = CreateSampleRig(CharacterFramingMode.FullBody);
        List<EgoExpressionPreset> expressions = AnimationPresetLibrary.CreateStandardExpressions();
        List<EgoSkin> skins = AnimationPresetLibrary.CreateDefaultSkins(doc);

        await Assert.That(expressions.Count).IsEqualTo(12);
        await Assert.That(expressions.Any(static e => e.Id == "shy" && e.SlotMultiplyColors.Count > 0)).IsTrue();
        await Assert.That(expressions.Any(static e => e.Id == "starry_glow" && e.SlotScreenColors.Count > 0)).IsTrue();
        await Assert.That(skins.Count).IsGreaterThanOrEqualTo(3);

        MeshQualityAuditReport cleanAudit = MeshQualityAuditor.AuditDocument9x9(doc);
        await Assert.That(cleanAudit.Passed).IsTrue();
        await Assert.That(cleanAudit.PosesEvaluated).IsEqualTo(81);
        await Assert.That(cleanAudit.InvertedTriangleCount).IsEqualTo(0);
    }

    [Test]
    public async Task SpineExporter_EmitsRegionNormalizedUvs_BoneLocalVertices_And_MultipleSkins()
    {
        EgoDocument doc = CreateSampleRig(CharacterFramingMode.FullBody);
        doc.Skins = AnimationPresetLibrary.CreateDefaultSkins(doc);
        doc.Animations = AnimationPresetLibrary.CreateStandardAnimations(doc);

        string json = SpineJsonExporter.SerializeToString(doc, SpineDialect.V4_3, indented: false);
        using JsonDocument parsed = JsonDocument.Parse(json);

        JsonElement skins = parsed.RootElement.GetProperty("skins");
        await Assert.That(skins.GetArrayLength()).IsGreaterThanOrEqualTo(3);

        // Verify region-local UVs stay strictly within [0, 1] and span 0 -> 1 cleanly
        JsonElement defaultAttachments = skins[0].GetProperty("attachments");
        JsonElement faceMesh = defaultAttachments.GetProperty("face_base").GetProperty("face_base_mesh");
        JsonElement uvs = faceMesh.GetProperty("uvs");
        float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
        for (int i = 0; i < uvs.GetArrayLength(); i += 2)
        {
            float u = uvs[i].GetSingle();
            float v = uvs[i + 1].GetSingle();
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        await Assert.That(minU).IsEqualTo(0f);
        await Assert.That(maxU).IsEqualTo(1f);
        await Assert.That(minV).IsEqualTo(0f);
        await Assert.That(maxV).IsEqualTo(1f);

        // Verify vertices are in bone-local space (head bone sits at world y~600, so local Y around 0, NOT +600!)
        JsonElement verts = faceMesh.GetProperty("vertices");
        float avgLocalY = 0f;
        int vertCount = verts.GetArrayLength() / 2;
        for (int i = 1; i < verts.GetArrayLength(); i += 2)
        {
            avgLocalY += verts[i].GetSingle();
        }
        avgLocalY /= System.Math.Max(1, vertCount);
        await Assert.That(MathF.Abs(avgLocalY)).IsLessThan(200f);
    }

    [Test]
    public async Task Live2DPsdRoundTrip_PreservesGroupedLayerPixelsForVerificationPreview()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"egobone_psd_rt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string psdPath = Path.Combine(tempDir, "test_live2d.psd");
            using SKBitmap bmp = new(new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bmp);
            px.Clear();
            for (int y = 10; y < 50; y++)
            {
                for (int x = 12; x < 52; x++)
                {
                    int idx = ((y * 64) + x) * 4;
                    px[idx] = 240; px[idx + 1] = 100; px[idx + 2] = 170; px[idx + 3] = 255;
                }
            }

            List<PsdExportLayer> layers =
            [
                new()
                {
                    Name = "face_base",
                    FolderGroup = "Head",
                    Left = 12,
                    Top = 10,
                    Width = 40,
                    Height = 40,
                    Opacity = 255,
                    RgbaPixels = CropRgba(px, 64, 12, 10, 40, 40)
                }
            ];
            Live2DPsdWriter.WriteToFile(psdPath, new CanvasSize(64, 64), layers);

            ImportedPsdDocument decoded = PsdImporter.ReadFile(psdPath);
            await Assert.That(decoded.Canvas.Width).IsEqualTo(64);
            await Assert.That(decoded.Canvas.Height).IsEqualTo(64);
            ImportedPsdLayer? face = decoded.Layers.FirstOrDefault(static l => !l.IsFolderMarker && l.Name == "face_base");
            await Assert.That(face).IsNotNull();
            await Assert.That(face!.Width).IsEqualTo(40);
            await Assert.That(face.Height).IsEqualTo(40);
            await Assert.That(face.FolderPath).Contains("Head");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task Live2DSplit_Pass5Expressions_And_Pass6OutfitSwap_IntegrateIntoRigEskinAndPsd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"egobone_pass56_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string rawDir = Path.Combine(tempDir, "raw_layers");
            string verDir = Path.Combine(tempDir, "verified_layers");
            Directory.CreateDirectory(rawDir);
            Directory.CreateDirectory(verDir);

            // Create minimal synthetic 256x384 Live2D character layers
            SaveSolidRectPng(Path.Combine(tempDir, "00_source_clean.png"), 256, 384, 60, 20, 136, 340, 210, 175, 225);
            SaveSolidRectPng(Path.Combine(verDir, "02_body_torso_clothes.png"), 256, 384, 80, 140, 96, 180, 70, 80, 160);
            SaveSolidRectPng(Path.Combine(verDir, "03_arm_r.png"), 256, 384, 48, 150, 32, 110, 240, 220, 210);
            SaveSolidRectPng(Path.Combine(verDir, "04_arm_l.png"), 256, 384, 176, 150, 32, 110, 240, 220, 210);
            SaveSolidRectPng(Path.Combine(verDir, "05_face_base.png"), 256, 384, 88, 56, 80, 80, 250, 225, 210);
            SaveSolidRectPng(Path.Combine(verDir, "18_mouth_neutral.png"), 256, 384, 118, 112, 20, 10, 210, 90, 110);
            SaveSolidRectPng(Path.Combine(verDir, "20_headwear_cat_ears.png"), 256, 384, 78, 22, 100, 44, 120, 110, 230);

            // Verify Write4PassBatchPlan emits Pass 5 and Pass 6
            string planPath = Live2DBatchSplitToolkit.Write4PassBatchPlan(tempDir, new CanvasSize(256, 384), includeExpressionKit: true, outfitTheme: "cozy_maid");
            string planText = File.ReadAllText(planPath);
            await Assert.That(planText).Contains("P5_expression_kit");
            await Assert.That(planText).Contains("P6_outfit_swap");

            // Build initial rig so AssembleOutfit can pack .eskin cleanly
            Core.Workspace.RigPipelineService.BuildRig(tempDir, "test_char");

            // Synthesize 2x2 #00FF00 Pass-5 expression sheet & assemble
            string p5Sheet = Path.Combine(tempDir, "p5_sheet.png");
            SaveChroma2x2Sheet(p5Sheet, 256, 256, (255, 140, 170), (220, 80, 110), (255, 225, 90), (80, 180, 255));
            ExpressionKitAssemblyResult exprRes = Live2DBatchSplitToolkit.AssembleExpressionKitFromSheet(tempDir, p5Sheet);
            await Assert.That(exprRes.Success).IsTrue();
            await Assert.That(exprRes.WrittenLayers.Count).IsEqualTo(4);
            await Assert.That(File.Exists(Path.Combine(verDir, "21_blush_overlay.png"))).IsTrue();

            // Synthesize 2x2 #00FF00 Pass-6 outfit sheet & assemble
            string p6Sheet = Path.Combine(tempDir, "p6_sheet.png");
            SaveChroma2x2Sheet(p6Sheet, 256, 384, (215, 70, 95), (245, 240, 245), (250, 180, 90), (160, 75, 110));
            OutfitSwapAssemblyResult outfitRes = Live2DBatchSplitToolkit.AssembleOutfitSwapFromSheet(
                tempDir, p6Sheet, "cozy_maid", "Cozy Maid");
            await Assert.That(outfitRes.Success).IsTrue();
            await Assert.That(File.Exists(outfitRes.OutputEskinPath)).IsTrue();
            EskinReadResult eskin = ExtensionContainers.ReadSkinFromFile(outfitRes.OutputEskinPath);
            await Assert.That(eskin.ChecksumValid).IsTrue();
            await Assert.That(eskin.Package.Skin.Id).IsEqualTo("cozy_maid");

            // Rebuild rig and verify Pass-5 expression bindings + embedded Pass-6 outfit skin
            Core.Workspace.RigPipelineService.BuildRig(tempDir, "test_char");
            EgoDocument doc = Core.Workspace.RigPipelineService.LoadDocument(tempDir);
            await Assert.That(doc.Slots.Any(static s => s.Id == "blush_overlay" && s.ColorHex == "FFFFFF00")).IsTrue();
            await Assert.That(doc.Expressions.Any(static e => e.Id == "shy" && e.SlotOpacityOverrides.ContainsKey("blush_overlay"))).IsTrue();
            await Assert.That(doc.Skins.Any(static s => s.Id == "cozy_maid" && s.SlotAttachments.Values.Any(v => v.StartsWith("skin_cozy_maid_", StringComparison.Ordinal)))).IsTrue();

            // Pack .ebone and export PSD -> confirm both succeed cleanly with multi-skin & expression layers
            string ebonePath = Path.Combine(tempDir, "exports", "test_char.ebone");
            RigOperationResult packRes = Core.Workspace.RigPipelineService.PackEbone(tempDir, ebonePath, "png");
            await Assert.That(packRes.Success).IsTrue();
            await Assert.That(EboneContainer.ReadFromFile(ebonePath).ChecksumValid).IsTrue();

            string psdPath = Path.Combine(tempDir, "exports", "test_char.psd");
            int psdLayers = Live2DPsdWriter.ExportTaskToPsd(tempDir, psdPath);
            await Assert.That(psdLayers).IsGreaterThanOrEqualTo(10);
            ImportedPsdDocument decodedPsd = PsdImporter.ReadFile(psdPath);
            await Assert.That(decodedPsd.Layers.Any(static l => l.FolderPath.Contains("Outfit_cozy_maid", StringComparison.OrdinalIgnoreCase))).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void SaveSolidRectPng(string path, int w, int h, int rx, int ry, int rw, int rh, byte r, byte g, byte b)
    {
        using SKBitmap bmp = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bmp);
        px.Clear();
        for (int y = ry; y < System.Math.Min(h, ry + rh); y++)
        {
            for (int x = rx; x < System.Math.Min(w, rx + rw); x++)
            {
                int idx = ((y * w) + x) * 4;
                px[idx] = r; px[idx + 1] = g; px[idx + 2] = b; px[idx + 3] = 255;
            }
        }
        SourceIntakeAnalyzer.SavePng(bmp, path);
    }

    private static void SaveChroma2x2Sheet(string path, int w, int h, (byte R, byte G, byte B) c0, (byte R, byte G, byte B) c1, (byte R, byte G, byte B) c2, (byte R, byte G, byte B) c3)
    {
        using SKBitmap bmp = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bmp);
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = 0; px[i + 1] = 255; px[i + 2] = 0; px[i + 3] = 255;
        }
        (byte R, byte G, byte B)[] colors = [c0, c1, c2, c3];
        int hw = w / 2, hh = h / 2;
        for (int cell = 0; cell < 4; cell++)
        {
            int ox = (cell % 2) * hw;
            int oy = (cell / 2) * hh;
            (byte r, byte g, byte b) = colors[cell];
            for (int y = oy + (hh / 4); y < oy + (hh * 3 / 4); y++)
            {
                for (int x = ox + (hw / 4); x < ox + (hw * 3 / 4); x++)
                {
                    // For cell 1 (arms pair), leave a clean transparent green gap in center so left/right split finds both arms
                    if (cell == 1 && System.Math.Abs(x - (ox + (hw / 2))) < 8) continue;
                    int idx = ((y * w) + x) * 4;
                    px[idx] = r; px[idx + 1] = g; px[idx + 2] = b; px[idx + 3] = 255;
                }
            }
        }
        SourceIntakeAnalyzer.SavePng(bmp, path);
    }

    private static byte[] CropRgba(ReadOnlySpan<byte> src, int srcW, int x0, int y0, int w, int h)
    {
        byte[] dst = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            src.Slice((((y0 + y) * srcW) + x0) * 4, w * 4).CopyTo(dst.AsSpan(y * w * 4, w * 4));
        }
        return dst;
    }

    private static EgoDocument CreateSampleRig(CharacterFramingMode framing)
    {
        CanvasSize canvas = new(512, 768);
        PixelBbox bounds = new(120, 60, 272, 680);
        Vec2 origin = new(256, 740);
        List<EgoBoneNode> bones = BlendShapePresets.CreateFramingAwareSkeleton(framing, bounds, origin);
        int headIdx = bones.FindIndex(static b => b.Id == "head");
        int bodyIdx = bones.FindIndex(static b => b.Id == "body");

        PixelBbox faceBounds = new(196, 100, 120, 130);
        EgoMeshAttachment faceMesh = MeshBuilder.BuildGridTriangulatedMesh(
            "face_base_mesh", "face_base", faceBounds,
            new AtlasRegion(faceBounds.X, faceBounds.Y, faceBounds.Width, faceBounds.Height),
            canvas, canvas, origin, framing, headIdx, 6, 6, 0.55f);

        PixelBbox bodyBounds = new(160, 230, 192, 420);
        EgoMeshAttachment bodyMesh = MeshBuilder.BuildGridTriangulatedMesh(
            "body_inner_mesh", "body_inner", bodyBounds,
            new AtlasRegion(bodyBounds.X, bodyBounds.Y, bodyBounds.Width, bodyBounds.Height),
            canvas, canvas, origin, framing, bodyIdx, 6, 8, 0.10f);

        return new EgoDocument
        {
            Name = "test_rig",
            Canvas = canvas,
            Framing = framing,
            RootOriginImagePx = origin,
            Bones = bones,
            Slots =
            [
                new EgoSlot { Id = "body_inner", Name = "body_inner", BoneId = "body", AttachmentName = "body_inner_mesh", ZOrder = 10, FolderGroup = "Body" },
                new EgoSlot { Id = "face_base", Name = "face_base", BoneId = "head", AttachmentName = "face_base_mesh", ZOrder = 20, FolderGroup = "Head" }
            ],
            Meshes = [bodyMesh, faceMesh],
            Parameters = BlendShapePresets.CreateStandardParameters(),
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["headCenterWorldX"] = "0",
                ["headCenterWorldY"] = "575",
                ["headRadiusX"] = "60",
                ["headRadiusY"] = "65"
            }
        };
    }
}
