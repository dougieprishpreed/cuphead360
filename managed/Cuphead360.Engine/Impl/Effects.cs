using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Cuphead360.Engine
{
    /// <summary>
    /// Render textures drawn into, image effects and the game's effect shaders.
    ///
    /// A camera with a target texture draws into it (RenderList: those cameras
    /// first, as Unity renders them), and whatever samples that texture reads
    /// what it drew: the Knight's glow (Sprites/KnightGlow lights the knight's
    /// edges from its silhouette), the Bishop's darkness (Sprites/BishopDarkness
    /// darkens the room but for the glow masks drawn into it), Saltbaker's
    /// reflection, in-hands and blur, Howling Aces' sky, Glumstone's geese.
    ///
    /// A camera with OnRenderImage scripts draws into a temporary texture and
    /// each script then blits it on (Graphics.Blit, recorded here as a view of
    /// one quad over its target): BlurOptimized on Saltbaker's phase-four
    /// camera, and on the game's top camera ChromaticAberrationFilmGrain (the
    /// colour fringes, the film grain, dust and vignette) then BlurGamma (a
    /// slight blur and the brightness setting). A camera that doesn't clear
    /// starts from what the cameras before it drew (Unity copies the screen
    /// in), so the top camera's effects cover the whole picture.
    ///
    /// Modes are the hosts' shaders; values (P, 12 floats) per mode below.
    /// The effect shaders are translated from the game's own pixel programs.
    /// </summary>
    public static class Effects
    {
        // Sprites and meshes (premultiplied over).
        public const int Sprite = 0, ScreenBlend = 1, Multiply = 2, OverlayBlend = 3, Sdf = 5, LightRay = 6, Mask = 7;
        /// <summary>Sprites/KnightGlow: P0-3 _OutlineColor, P4 _DimFactor, P5 _OutlineIncreaseFactor, P6-7 _LightingVector, P8-9 texel size.</summary>
        public const int KnightGlow = 8;
        /// <summary>Sprites/BishopDarkness: black at the texel's red times P0 (_Level).</summary>
        public const int Darkness = 9;
        /// <summary>Cuphead/Sprites/FastBlurSprites (its five passes in one): P0 _BlurAmount, P1 _BlurLerp, P2-3 _DullBlacksCutoff/Factor, P8-9 texel size.</summary>
        public const int BlurSprite = 10;
        // Blits (one quad over the target, replacing it).
        /// <summary>Graphics.Blit without a material: the texels as they are.</summary>
        public const int Copy = 11;
        /// <summary>Hidden/FastBlur pass 0: four taps around the texel (P8-9 the source's texel size).</summary>
        public const int Down4 = 12;
        /// <summary>Seven taps of a Gaussian along P0-1 (uv), alpha from the middle one (FastBlur 1-4, BlurGamma 0).</summary>
        public const int Blur7 = 13;
        /// <summary>BlurGamma 1-3: the vertical seven taps, then rgb to the power P2 (the brightness setting); two-strip and black-and-white colour after.</summary>
        public const int Blur7Gamma = 14, Blur7TwoStrip = 15, Blur7Bw = 16;
        /// <summary>Hidden/Cuphead/ChromaticAberrationFilmGrain: red, green and blue from P0-1, P2-3, P4-5 (uv offsets), the overlay (Tex2) at uv (dot(uv, P6-7), dot(uv, P8-9)) multiplying and lighting.</summary>
        public const int FilmGrain = 17;
        /// <summary>Hidden/BlurWithAlpha passes 1-4: the seven taps along P0-1, alpha blurred too.</summary>
        public const int Blur7Alpha = 18;
        public const int FirstBlit = Copy;
        public static bool IsBlit(int mode) => (mode >= Copy && mode <= Blur7Alpha) || (mode >= FirstPostFx && mode <= LastPostFx);
        /// <summary>
        /// PostProcessing v1's bloom and depth of field (Hidden/Post FX/Bloom, Depth Of Field, Uber Shader), blits
        /// from the game's own programs (gamma colour space): the glow behind title text (GlowText: the results'
        /// Simple tooltip on the DLC bosses and in other languages, the map's title cards in other languages).
        /// The bloom: its prefilter (P0 xy the uv offset, z the threshold, w anti-flicker; P1 xyz the curve; P2 xy
        /// the source's texel; _AutoExposure is the white texture: eye adaptation is off in the profiles run, the
        /// results' two and the title cards'), downsample (P0 xy the texel, z the Karis average) and upsample (P0 xy
        /// the texel, z the sample scale; P1 xy _BaseTex's texel; Tex2 _BaseTex). The depth of field: its CoC (P0 x,
        /// the same everywhere: the camera depth texture holds the far plane, as no sprite or text writes depth),
        /// prefilter (P0 xy the texel, z _MaxCoC; Tex2 the CoC), the bokeh of the four kernel sizes (pass 3 + the
        /// profile's kernelSize: the results' Medium and Large, the title cards' VeryLarge; P0 xy the texel, z
        /// _MaxCoC, w _RcpAspect) and postfilter (P0 xy the texel). The uber shader's BLOOM and
        /// DEPTH_OF_FIELD (P0 x the source's texel height, y bloom, z depth of field, w the intensity; P1 x the
        /// sample scale, y _MaxCoC, z the CoC; P2 xy the bloom's texel, zw the depth of field's; Tex2 _BloomTex,
        /// Tex3 _DepthOfFieldTex). The bloom and depth of field buffers are half floats (DefaultHDR).
        /// </summary>
        public const int BloomPrefilter = 46, BloomDown = 47, BloomUp = 48, DofCoc = 49, DofPrefilter = 50, DofBokehMedium = 51,
            DofBokehLarge = 52, DofPostfilter = 53, PostFxUber = 54, DofBokehSmall = 55, DofBokehVeryLarge = 56;
        public const int FirstPostFx = BloomPrefilter, LastPostFx = DofBokehVeryLarge;
        /// <summary>Sprites/Color/Overlay (the HUD's cards): the colour overlaid on the texel, both halves chosen by its red.</summary>
        public const int ColorOverlay = 19;
        // The game's blend and mask shaders, drawn in their passes with their blend and stencil states (the
        // hosts' pass tables): the alpha masks write the target's alpha, the masked sprites draw by it (where a
        // mask is, or with Reversed where it isn't; Destructive ones also wear the mask away, NonDestructive
        // ones leave it); the stencil masks write 5 (or 14, or 0) where their alpha is half or more, the masked
        // sprites draw where it is 5; Unity's Screen and Hard Light (from a grab of the screen there) as the
        // target times one colour plus another, two passes and no grab. P0 _Amount (the Screen variants).
        public const int AlphaMask = 20, AlphaMasked = 21, AlphaMaskedNonDestructive = 22, AlphaMaskedNonDestructiveReversed = 23,
            AlphaMaskedNonDestructiveScreen = 24, AlphaMaskedNonDestructiveReversedScreen = 25, AlphaMaskedNonDestructiveReversedGlyphs = 26,
            AlphaMaskClearer = 27, StencilMask = 28, StencilMasked = 29, StencilMaskMulti = 30, StencilMaskMultiClearer = 32,
            BlendModeScreen = 33, BlendModeHardLight = 34;
        /// <summary>Cuphead/Sprites/MonochromeNoBlack: P0-3 _MonochromeBase, P4 _Factor, P8-9 texel size (one pass in the pass tables).</summary>
        public const int MonochromeNoBlack = 35;
        /// <summary>The Rum Runners' banded stencil masks: StencilMaskMulti writes 9-14 by its alpha's band, the reversed masked sprite fades across them.</summary>
        public const int StencilMaskedMultiReversed = 31;
        /// <summary>
        /// Shaders that read what was drawn behind them (Unity's GrabPass): Honey, IceCubes, Unity's Overlay blend
        /// mode. RenderList splits the camera's view before such an item, copies the target so far into a
        /// temporary texture (Tex2) and goes on in the same target with what it held. P0 Honey _Amount; IceCubes
        /// P0-5 _Amount, _CutoffMax, _CutoffMin, _CutoffGreen, _CutoffBlue, _BlendValue; P10-11 one over the grab's size.
        /// </summary>
        public const int Honey = 36, IceCubes = 37, BlendModeOverlay = 38;
        public static bool NeedsGrab(int mode) => mode >= Honey && mode <= BlendModeOverlay;
        /// <summary>
        /// Cuphead/SpriteBlendDynamic/ScreenIgnoreColor (the cowboy's cactus flash): texels whose hue, saturation and
        /// value point within a threshold of one of three reference colours' (or, with _IncludeBlacks, darker than
        /// _BlackThreshold in all three channels) are left as they are, the rest screened with the colour by
        /// _Amount. P0-1 the references' unit HSV x and y (z = the rest of 1), P6-8 the thresholds (above 1: never),
        /// P9 the black threshold (negative: off), P10 _Amount.
        /// </summary>
        public const int ScreenIgnoreColor = 39;
        /// <summary>
        /// Cuphead/Sprites/MultiplyBlend and ScreenBlend, Particles/Additive (Soft): the sprite's colour multiplies
        /// what is drawn (Blend Zero SrcColor, the colour faded to white by its alpha) or screens onto it (Blend One
        /// OneMinusSrcColor, premultiplied; the soft additive leaves the target's alpha).
        /// </summary>
        public const int MultiplyFramebuffer = 40, ScreenFramebuffer = 41, AdditiveSoft = 42;
        /// <summary>
        /// Sprites/KitchenBasementPlayer (the player in the Kitchen's basement): the premultiplied texel times _ColorA
        /// by _AmountA, or times _ColorB by _AmountB, mixed by _MaskTex (Tex2) at the world position; the renderer
        /// and vertex colours unused. The vertex colours carry the mask's uv (RenderList.KitchenMaskUv), P0-3 _ColorA
        /// and _AmountA, P4-7 _ColorB and _AmountB.
        /// </summary>
        public const int KitchenPlayer = 43;
        /// <summary>
        /// TextMesh Pro's distance-field text (TMPro/Distance Field, and its Mobile variant), from the game's own
        /// programs: the face, the outline over it, softness, the dilate and bold weight, the underlay (shadow) under
        /// both, the edge as wide as a pixel at the glyph's size. RenderList.TmpRuns splits a text's item where the
        /// glyphs' size or boldness changes and gives each its values (TmpParams, in the item's P): P0 scale, bias,
        /// outline width, softness; P1 the outline's rgb (24 bits), its alpha, the underlay's uv offset; P2 the
        /// underlay's scale, bias, rgb (24 bits), alpha (0: none). _FaceColor's rgb is in the tint.
        /// </summary>
        public const int TmpSdf = 44;
        /// <summary>
        /// Cuphead/Sprites/ChaliceRecolor (Ms. Chalice's costume, the options' Chalice filter: PlayerRecolorHandler
        /// sets the shared material's _RecolorFactor): texels near a cream (hue and rgb past _Threshold) turn grey,
        /// near a blue (past _ThresholdShoes) gold, mixed in by _RecolorFactor (0: a plain sprite). P0-2 the two
        /// thresholds and _RecolorFactor.
        /// </summary>
        public const int ChaliceRecolor = 45;
        /// <summary>The last of the pass modes (the hosts' pass tables).</summary>
        public const int LastPassMode = ChaliceRecolor;
        public static bool IsPassMode(int mode) => mode >= AlphaMask && mode <= LastPassMode;
        public const int ParamCount = 12;

        static readonly Dictionary<string, int> passModes = new Dictionary<string, int>
        {
            ["Cuphead/Sprites/AlphaMask"] = AlphaMask, ["Cuphead/Sprites/AlphaMasked"] = AlphaMasked,
            ["Cuphead/Sprites/AlphaMaskedNonDestructive"] = AlphaMaskedNonDestructive,
            ["Cuphead/Sprites/AlphaMaskedNonDestructiveReversed"] = AlphaMaskedNonDestructiveReversed,
            ["Cuphead/Sprites/AlphaMaskedNonDestructiveScreen"] = AlphaMaskedNonDestructiveScreen,
            ["Cuphead/Sprites/AlphaMaskedNonDestructiveReversedScreen"] = AlphaMaskedNonDestructiveReversedScreen,
            ["Cuphead/Sprites/AlphaMaskedNonDestructiveReversedGlyphs"] = AlphaMaskedNonDestructiveReversedGlyphs,
            ["Cuphead/Sprites/AlphaMaskClearer"] = AlphaMaskClearer, ["Cuphead/Sprites/StencilMask"] = StencilMask,
            ["Cuphead/Sprites/StencilMasked"] = StencilMasked, ["Cuphead/Sprites/StencilMaskMulti"] = StencilMaskMulti,
            ["Cuphead/Sprites/StencilMaskMultiClearer"] = StencilMaskMultiClearer,
            ["Sprites/Blend Modes/Screen"] = BlendModeScreen, ["Sprites/Blend Modes/Hard Light"] = BlendModeHardLight,
            ["Sprites/Color/Overlay"] = ColorOverlay, ["Cuphead/Font/Alpha Mask Font"] = AlphaMask,
            ["Cuphead/Sprites/MonochromeNoBlack"] = MonochromeNoBlack,
            ["Cuphead/Sprites/StencilMaskedMultiReversed"] = StencilMaskedMultiReversed,
            ["Cuphead/Sprites/Honey"] = Honey, ["Cuphead/Sprites/IceCubes"] = IceCubes, ["Sprites/Blend Modes/Overlay"] = BlendModeOverlay,
            ["Cuphead/SpriteBlendDynamic/ScreenIgnoreColor"] = ScreenIgnoreColor,
            ["Cuphead/Sprites/MultiplyBlend"] = MultiplyFramebuffer, ["Cuphead/Sprites/ScreenBlend"] = ScreenFramebuffer,
            ["Particles/Additive (Soft)"] = AdditiveSoft, ["Sprites/KitchenBasementPlayer"] = KitchenPlayer,
            ["Cuphead/Sprites/ChaliceRecolor"] = ChaliceRecolor,
        };

        // ------------------------------------------------------------ shaders

        static readonly Dictionary<Shader, int> modes = new Dictionary<Shader, int>(ReferenceEqualityComparer.Instance as IEqualityComparer<Shader>);

        /// <summary>A shader's draw mode, worked out from its name once.</summary>
        public static int ModeOf(Shader sh)
        {
            if (sh == null) return Sprite;
            if (modes.TryGetValue(sh, out int mode)) return mode;
            string shader = Objects.Of(sh)?.Name ?? "";
            if (passModes.TryGetValue(shader, out int pm)) mode = pm;
            else if (shader.StartsWith("Cuphead/SpriteBlendDynamic/Screen")) mode = ScreenBlend;
            else if (shader.StartsWith("Cuphead/SpriteBlendDynamic/Multiply")) mode = Multiply;
            else if (shader.StartsWith("Cuphead/SpriteBlendDynamic/Overlay")) mode = OverlayBlend;
            else if (shader.Contains("Distance Field")) mode = TmpSdf;
            else if (shader.EndsWith("Sprites/LightRay")) mode = LightRay;
            else if (shader == "Sprites/KnightGlow") mode = KnightGlow;
            else if (shader == "Sprites/BishopDarkness") mode = Darkness;
            else if (shader == "Cuphead/Sprites/FastBlurSprites") mode = BlurSprite;
            if (shader.StartsWith("Cuphead/SpriteBlendDynamic/")) faded.Add(sh);
            if (shader.StartsWith("TMPro/Mobile/")) mobileSdf.Add(sh);
            // ScreenMaskable's pass tests the stencil itself (Ref 1 Comp Greater): seen only outside sprite masks.
            if (shader == "Cuphead/SpriteBlendDynamic/ScreenMaskable") outsideMasks.Add(sh);
            modes[sh] = mode;
            return mode;
        }

        static readonly HashSet<Shader> outsideMasks = new HashSet<Shader>(ReferenceEqualityComparer.Instance as IEqualityComparer<Shader>);
        static readonly HashSet<Shader> mobileSdf = new HashSet<Shader>(ReferenceEqualityComparer.Instance as IEqualityComparer<Shader>);

        /// <summary>A shader whose own stencil test shows it only outside sprite masks (RenderList: MaskOutside when the renderer sets none).</summary>
        public static bool OutsideMasks(Shader sh)
        {
            if (sh == null) return false;
            if (!modes.ContainsKey(sh)) ModeOf(sh);
            return outsideMasks.Contains(sh);
        }

        /// <summary>The Cuphead/SpriteBlendDynamic shaders: modes 1-3 faded by the material's _Amount.</summary>
        static readonly HashSet<Shader> faded = new HashSet<Shader>(ReferenceEqualityComparer.Instance as IEqualityComparer<Shader>);

        /// <summary>
        /// The colour a sprite in modes 1-3 blends with. The game's SpriteBlendDynamic programs fade the blend by
        /// the material's _Amount, lerp(texel, blend(texel, colour), _Amount). Each blend is linear in the colour,
        /// so that is the full blend with the colour moved toward the blend's identity by _Amount: black for Screen,
        /// white for Multiply, grey for Overlay (the hosts' shaders and batches stay as they are). The bosses' hit
        /// flash is HitFlash's pale blue on mat_boss_screen_10 to _100 (_Amount 0.1 to 1).
        /// </summary>
        public static Color BlendColor(Color tint, MaterialState ms, int mode)
        {
            var sh = ms?.Shader;
            if (sh == null || mode < ScreenBlend || mode > OverlayBlend) return tint;
            if (!modes.ContainsKey(sh)) ModeOf(sh);
            if (!faded.Contains(sh)) return tint;
            float a = Mathf.Clamp01(F(ms, amountId, 1f));
            if (a == 1f) return tint;
            float id = mode == ScreenBlend ? 0f : mode == Multiply ? 1f : 0.5f;
            tint.r = id + a * (tint.r - id);
            tint.g = id + a * (tint.g - id);
            tint.b = id + a * (tint.b - id);
            return tint;
        }

        /// <summary>An item's draw mode: its fixed effect (blits), a sprite mask, or its material's shader's.</summary>
        public static int ModeOf(RenderList.Item it)
        {
            if (it.Effect >= 0) return it.Effect;
            if (it.Kind == "mask") return Mask;
            return ModeOf(MaterialState.Of(it.Material)?.Shader);
        }

        static readonly int outlineColorId = ShaderProps.Id("_OutlineColor"), dimId = ShaderProps.Id("_DimFactor"),
            increaseId = ShaderProps.Id("_OutlineIncreaseFactor"), lightingId = ShaderProps.Id("_LightingVector"), levelId = ShaderProps.Id("_Level"),
            blurAmountId = ShaderProps.Id("_BlurAmount"), blurLerpId = ShaderProps.Id("_BlurLerp"), dullCutoffId = ShaderProps.Id("_DullBlacksCutoff"),
            dullFactorId = ShaderProps.Id("_DullBlacksFactor"), amountId = ShaderProps.Id("_Amount"), monoBaseId = ShaderProps.Id("_MonochromeBase"), factorId = ShaderProps.Id("_Factor"), cutoffMaxId = ShaderProps.Id("_CutoffMax"),
            cutoffMinId = ShaderProps.Id("_CutoffMin"), cutoffGreenId = ShaderProps.Id("_CutoffGreen"), cutoffBlueId = ShaderProps.Id("_CutoffBlue"),
            blendValueId = ShaderProps.Id("_BlendValue"), parameterId = ShaderProps.Id("_Parameter"), redId = ShaderProps.Id("_Red"),
            greenId = ShaderProps.Id("_Green"), blueId = ShaderProps.Id("_Blue"), screenId = ShaderProps.Id("_Screen"), uvTransformId = ShaderProps.Id("_UV_Transform"),
            overlayId = ShaderProps.Id("_Overlay"), thresholdId = ShaderProps.Id("_Threshold"), threshold2Id = ShaderProps.Id("_Threshold2"),
            threshold3Id = ShaderProps.Id("_Threshold3"), includeBlacksId = ShaderProps.Id("_IncludeBlacks"), blackThresholdId = ShaderProps.Id("_BlackThreshold"),
            colorAId = ShaderProps.Id("_ColorA"), colorBId = ShaderProps.Id("_ColorB"), amountAId = ShaderProps.Id("_AmountA"), amountBId = ShaderProps.Id("_AmountB"),
            thresholdShoesId = ShaderProps.Id("_ThresholdShoes"), recolorFactorId = ShaderProps.Id("_RecolorFactor");
        static readonly int[] referenceIds = { ShaderProps.Id("_ReferenceColor1"), ShaderProps.Id("_ReferenceColor2"), ShaderProps.Id("_ReferenceColor3") };
        public static readonly int MaskTexId = ShaderProps.Id("_MaskTex");

        static float F(MaterialState ms, int id, float def) => ms != null && ms.Floats.TryGetValue(id, out float v) ? v : def;
        static Vector4 V(MaterialState ms, int id, Vector4 def) => ms != null && ms.Vectors.TryGetValue(id, out var v) ? v : def;

        /// <summary>A sprite effect's values (modes 8-10, 24-25, 35-39, 43, 45) from the item's material, into p (ParamCount floats).</summary>
        public static void Params(RenderList.Item it, int mode, float[] p)
        {
            Array.Clear(p, 0, p.Length);
            if (mode == TmpSdf)
            {
                if (it.P != null) Array.Copy(it.P, p, ParamCount);   // RenderList.TmpRuns's, per run of glyphs
                return;
            }
            var ms = MaterialState.Of(it.Material);
            int w = Width(it.Texture), h = Height(it.Texture);
            p[8] = w > 0 ? 1f / w : 0f; p[9] = h > 0 ? 1f / h : 0f;
            if (it.Tex2 is RenderTexture grab) { p[10] = 1f / Math.Max(1, Width(grab)); p[11] = 1f / Math.Max(1, Height(grab)); }
            if (mode == KnightGlow)
            {
                var oc = V(ms, outlineColorId, new Vector4(1, 1, 1, 0.5f));
                var lv = V(ms, lightingId, new Vector4(2, 2, 0, 0));
                p[0] = oc.x; p[1] = oc.y; p[2] = oc.z; p[3] = oc.w;
                p[4] = F(ms, dimId, 0f); p[5] = F(ms, increaseId, 0.3f); p[6] = lv.x; p[7] = lv.y;
            }
            else if (mode == Darkness) p[0] = F(ms, levelId, 0.3f);
            else if (mode == BlurSprite)
            {
                p[0] = F(ms, blurAmountId, 0f); p[1] = F(ms, blurLerpId, 1f);
                p[2] = F(ms, dullCutoffId, 0f); p[3] = F(ms, dullFactorId, 0f);
            }
            else if (mode == AlphaMaskedNonDestructiveScreen || mode == AlphaMaskedNonDestructiveReversedScreen) p[0] = F(ms, amountId, 1f);
            else if (mode == BlendModeHardLight) p[0] = 1f;   // the pass shaders' choice of Hard Light over Screen
            else if (mode == Honey) p[0] = F(ms, amountId, 0.01f);
            else if (mode == IceCubes)
            {
                p[0] = F(ms, amountId, 0.01f); p[1] = F(ms, cutoffMaxId, 1f); p[2] = F(ms, cutoffMinId, 0f);
                p[3] = F(ms, cutoffGreenId, 0f); p[4] = F(ms, cutoffBlueId, 0f); p[5] = F(ms, blendValueId, 0f);
            }
            else if (mode == MonochromeNoBlack)
            {
                var b = V(ms, monoBaseId, Vector4.one);
                p[0] = b.x; p[1] = b.y; p[2] = b.z; p[3] = b.w; p[4] = F(ms, factorId, 0f);
            }
            else if (mode == ScreenIgnoreColor)
            {
                for (int k = 0; k < 3; k++)
                {
                    var n = UnitHsv(V(ms, referenceIds[k], Vector4.one), out bool valid);
                    p[2 * k] = n.x; p[2 * k + 1] = n.y;
                    // a grey or black reference's hue is 0/0 in the game's program: its test never passes
                    p[6 + k] = valid ? F(ms, k == 0 ? thresholdId : k == 1 ? threshold2Id : threshold3Id, 0.97f) : 2f;
                }
                p[9] = F(ms, includeBlacksId, 0f) != 0f ? F(ms, blackThresholdId, 0f) : -1f;
                p[10] = F(ms, amountId, 1f); p[11] = 0f;
            }
            else if (mode == KitchenPlayer)
            {
                var a = V(ms, colorAId, Vector4.one); var b = V(ms, colorBId, Vector4.one);
                p[0] = a.x; p[1] = a.y; p[2] = a.z; p[3] = F(ms, amountAId, 0f);
                p[4] = b.x; p[5] = b.y; p[6] = b.z; p[7] = F(ms, amountBId, 0f);
            }
            else if (mode == ChaliceRecolor)
            {
                p[0] = F(ms, thresholdId, 1f); p[1] = F(ms, thresholdShoesId, 1f); p[2] = F(ms, recolorFactorId, 1f);
            }
        }

        static readonly int faceColorId = ShaderProps.Id("_FaceColor"), faceDilateId = ShaderProps.Id("_FaceDilate"),
            outlineWidthId = ShaderProps.Id("_OutlineWidth"), outlineSoftnessId = ShaderProps.Id("_OutlineSoftness"),
            tmpOutlineColorId = ShaderProps.Id("_OutlineColor"), weightNormalId = ShaderProps.Id("_WeightNormal"),
            weightBoldId = ShaderProps.Id("_WeightBold"), scaleRatioAId = ShaderProps.Id("_ScaleRatioA"), scaleRatioCId = ShaderProps.Id("_ScaleRatioC"),
            gradientScaleId = ShaderProps.Id("_GradientScale"), scaleXId = ShaderProps.Id("_ScaleX"), scaleYId = ShaderProps.Id("_ScaleY"),
            textureWidthId = ShaderProps.Id("_TextureWidth"), textureHeightId = ShaderProps.Id("_TextureHeight"),
            underlayColorId = ShaderProps.Id("_UnderlayColor"), underlayOffsetXId = ShaderProps.Id("_UnderlayOffsetX"),
            underlayOffsetYId = ShaderProps.Id("_UnderlayOffsetY"), underlayDilateId = ShaderProps.Id("_UnderlayDilate"),
            underlaySoftnessId = ShaderProps.Id("_UnderlaySoftness");

        /// <summary>A distance-field text material's _FaceColor (its rgb goes into the item's tint).</summary>
        public static Color TmpFaceColor(MaterialState ms)
        {
            var c = V(ms, faceColorId, Vector4.one);
            return new Color(c.x, c.y, c.z, c.w);
        }

        /// <summary>
        /// A run of TMP glyphs' values (TmpSdf), as the game's vertex program works them out. glyphScale is the
        /// glyphs' second uv's y (the font scale, negative for bold); (ax, ay) the projection's 2x2 times the
        /// target's size, |P (w, h)|, and clipW the position's clip w (1 under an orthographic camera).
        /// </summary>
        public static void TmpParams(MaterialState ms, float glyphScale, float ax, float ay, float clipW, float[] p)
        {
            Array.Clear(p, 0, p.Length);
            float gs = F(ms, gradientScaleId, 5f), sra = F(ms, scaleRatioAId, 1f), src = F(ms, scaleRatioCId, 1f);
            // pixelSize = w / (|P (w, h)| (_ScaleX, _ScaleY)); scale = 1 / |pixelSize| * |uv2.y| * _GradientScale * 1.5
            // (a perspective camera's mix by the normal's angle to the view is 1 for text facing it)
            float psx = clipW / Math.Max(ax * Math.Abs(F(ms, scaleXId, 1f)), 1e-6f), psy = clipW / Math.Max(ay * Math.Abs(F(ms, scaleYId, 1f)), 1e-6f);
            float scale = 1f / Math.Max((float)Math.Sqrt(psx * psx + psy * psy), 1e-12f) * Math.Abs(glyphScale) * gs * 1.5f;
            scale = Math.Max(scale, 1e-4f);
            bool bold = glyphScale <= 0f;
            float weight = (bold ? F(ms, weightBoldId, 0.5f) : F(ms, weightNormalId, 0f)) / gs + F(ms, faceDilateId, 0f) * sra * 0.5f;
            bool mobile = ms?.Shader != null && mobileSdf.Contains(ms.Shader);
            float outline = F(ms, outlineWidthId, 0f) * sra * scale, softness = F(ms, outlineSoftnessId, 0f) * sra * scale;
            if (mobile)
            {
                // TMPro/Mobile: no outline (OUTLINE_ON is never set); the softness widens the edge (scale / (1 + softness)).
                scale /= 1f + softness;
                outline = softness = 0f;
            }
            p[0] = scale; p[1] = 0.5f / scale + 0.5f - weight; p[2] = outline; p[3] = softness;
            var oc = V(ms, tmpOutlineColorId, new Vector4(0, 0, 0, 1));
            p[4] = Rgb24(oc); p[5] = oc.w;
            if (!mobile && ms != null && ms.Keywords.Contains("UNDERLAY_ON"))
            {
                p[6] = -F(ms, underlayOffsetXId, 0f) * src * gs / Math.Max(F(ms, textureWidthId, 512f), 1f);
                p[7] = -F(ms, underlayOffsetYId, 0f) * src * gs / Math.Max(F(ms, textureHeightId, 512f), 1f);
                float bScale = scale / (1f + F(ms, underlaySoftnessId, 0f) * src * scale);
                p[8] = bScale;
                p[9] = (0.5f - weight) * bScale - 0.5f - F(ms, underlayDilateId, 0f) * src * 0.5f * bScale;
                var uc = V(ms, underlayColorId, new Vector4(0, 0, 0, 0.5f));
                p[10] = Rgb24(uc); p[11] = uc.w;
            }
        }

        /// <summary>A colour's 8-bit rgb as one float (r * 65536 + g * 256 + b, exact in 24 bits): the shaders take it apart.</summary>
        static float Rgb24(Vector4 c)
        {
            int r = (int)Math.Round(Mathf.Clamp01(c.x) * 255f), g = (int)Math.Round(Mathf.Clamp01(c.y) * 255f), b = (int)Math.Round(Mathf.Clamp01(c.z) * 255f);
            return r * 65536 + g * 256 + b;
        }

        /// <summary>
        /// A colour's hue, saturation and value as ScreenIgnoreColor's program has them (Hocevar's rgb2hsv, no
        /// epsilon), normalised; not valid when that is 0/0 (grey: no hue).
        /// </summary>
        static Vector3 UnitHsv(Vector4 c, out bool valid)
        {
            float px, py, pz, pw;
            if (c.z <= c.y) { px = c.y; py = c.z; pz = 0f; pw = -1f / 3f; } else { px = c.z; py = c.y; pz = -1f; pw = 2f / 3f; }
            float qx, qy, qz, qw;
            if (px <= c.x) { qx = c.x; qy = py; qz = pz; qw = px; } else { qx = px; qy = py; qz = pw; qw = c.x; }
            float d = qx - Math.Min(qw, qy);
            valid = d > 0f;
            if (!valid) return Vector3.zero;
            var hsv = new Vector3(Math.Abs(qz + (qw - qy) / (6f * d)), d / qx, qx);
            return hsv / hsv.magnitude;
        }

        static readonly HashSet<string> warnedBlits = new HashSet<string>();

        /// <summary>A blit's mode and values from its material as it is now (scripts change it between blits).</summary>
        static int BlitMode(Material mat, int pass, Texture src, float[] p, out Texture tex2)
        {
            Array.Clear(p, 0, p.Length);
            tex2 = null;
            if (mat == null) return Copy;
            var ms = MaterialState.Of(mat);
            string shader = Objects.Of(ms?.Shader)?.Name ?? "";
            int w = Width(src), h = Height(src);
            float tx = w > 0 ? 1f / w : 0f, ty = h > 0 ? 1f / h : 0f;
            var par = V(ms, parameterId, Vector4.zero);
            if (shader == "Hidden/FastBlur" || shader == "Hidden/BlurWithAlpha")
            {
                if (pass == 0) { p[8] = tx; p[9] = ty; return Down4; }
                // 1 and 3 vertical, 2 and 4 horizontal (3 and 4 its SGX variants: the same taps).
                if (pass == 1 || pass == 3) p[1] = ty * par.x; else p[0] = tx * par.x;
                return shader == "Hidden/BlurWithAlpha" ? Blur7Alpha : Blur7;
            }
            if (shader == "Hidden/BlurGamma")
            {
                if (pass == 0) { p[0] = tx * par.x; return Blur7; }
                p[1] = ty * par.x; p[2] = par.z;
                // At the default brightness the power is 1: the plain blur, without three log/exp a pixel.
                return pass == 2 ? Blur7TwoStrip : pass == 3 ? Blur7Bw : par.z == 1f ? Blur7 : Blur7Gamma;
            }
            if (shader == "Hidden/Cuphead/ChromaticAberrationFilmGrain")
            {
                var scr = V(ms, screenId, new Vector4(w, h, 0, 0));
                float sx = scr.x != 0 ? 1f / scr.x : 0f, sy = scr.y != 0 ? 1f / scr.y : 0f;
                var r = V(ms, redId, Vector4.zero); var g = V(ms, greenId, Vector4.zero); var b = V(ms, blueId, Vector4.zero);
                // Pass 1 (two-strip) takes green where it takes blue; pass 2 (black and white) has no fringes.
                if (pass == 1) g = b;
                if (pass != 2)
                {
                    p[0] = r.x * sx; p[1] = r.y * sy; p[2] = g.x * sx; p[3] = g.y * sy; p[4] = b.x * sx; p[5] = b.y * sy;
                }
                var uvt = V(ms, uvTransformId, new Vector4(1, 0, 0, 1));
                p[6] = uvt.x; p[7] = uvt.y; p[8] = uvt.z; p[9] = uvt.w;
                ms.Textures.TryGetValue(overlayId, out tex2);
                return FilmGrain;
            }
            if (shader.StartsWith("Hidden/Post FX/"))
            {
                int pf = PostFxMode(ms, shader, pass, src, w, h, tx, ty, p, ref tex2);
                if (pf >= 0) return pf;
            }
            if (warnedBlits.Add(shader + "/" + pass)) Log.Line($"EFFECT not drawn yet: {shader} pass {pass} (copied)");
            return Copy;
        }

        static readonly int curveId = ShaderProps.Id("_Curve"), prefilterOffsId = ShaderProps.Id("_PrefilterOffs"),
            sampleScaleId = ShaderProps.Id("_SampleScale"), baseTexId = ShaderProps.Id("_BaseTex"),
            bloomTexId = ShaderProps.Id("_BloomTex"), bloomSettingsId = ShaderProps.Id("_Bloom_Settings"), distanceId = ShaderProps.Id("_Distance"),
            lensCoeffId = ShaderProps.Id("_LensCoeff"), maxCocId = ShaderProps.Id("_MaxCoC"), rcpMaxCocId = ShaderProps.Id("_RcpMaxCoC"),
            rcpAspectId = ShaderProps.Id("_RcpAspect"), cocTexId = ShaderProps.Id("_CoCTex"), dofTexId = ShaderProps.Id("_DepthOfFieldTex"),
            dofCocTexId = ShaderProps.Id("_DepthOfFieldCoCTex"), dofParamsId = ShaderProps.Id("_DepthOfFieldParams");

        /// <summary>The CoC each depth-of-field CoC texture was filled with this frame (one value: see PostFxUber).</summary>
        static readonly Dictionary<RenderTexture, float> cocValues = new Dictionary<RenderTexture, float>(ReferenceEqualityComparer.Instance as IEqualityComparer<RenderTexture>);
        static RenderTexture blitDst;
        /// <summary>The camera whose image effects run (its far plane: the depth texture's every pixel).</summary>
        static NCamera fxCamera;

        static Texture T(MaterialState ms, int id) => ms != null && ms.Textures.TryGetValue(id, out var t) ? t : null;

        static float TexelX(Texture t) { int w = t != null ? Width(t) : 0; return w > 0 ? 1f / w : 0f; }
        static float TexelY(Texture t) { int h = t != null ? Height(t) : 0; return h > 0 ? 1f / h : 0f; }

        /// <summary>A PostProcessing v1 blit's mode and values (BloomPrefilter...PostFxUber); -1: not one drawn yet.</summary>
        static int PostFxMode(MaterialState ms, string shader, int pass, Texture src, int w, int h, float tx, float ty, float[] p, ref Texture tex2)
        {
            bool Kw(string k) => ms.Keywords.Contains(k);
            if (shader == "Hidden/Post FX/Bloom")
            {
                bool af = Kw("ANTI_FLICKER");
                if (pass == 0)
                {
                    var curve = V(ms, curveId, Vector4.zero);
                    float offs = F(ms, prefilterOffsId, 0f);
                    p[0] = tx * offs; p[1] = ty * offs; p[2] = F(ms, thresholdId, 0f); p[3] = af ? 1f : 0f;
                    p[4] = curve.x; p[5] = curve.y; p[6] = curve.z;
                    p[8] = tx; p[9] = ty;
                    // _AutoExposure: the white texture (the profiles leave eye adaptation off), so not bound.
                    return BloomPrefilter;
                }
                if (pass == 1 || pass == 2) { p[0] = tx; p[1] = ty; p[2] = pass == 1 && af ? 1f : 0f; return BloomDown; }
                if (pass == 3)
                {
                    tex2 = T(ms, baseTexId);
                    p[0] = tx; p[1] = ty; p[2] = F(ms, sampleScaleId, 1f);
                    p[4] = TexelX(tex2); p[5] = TexelY(tex2);
                    return BloomUp;
                }
                return -1;
            }
            if (shader == "Hidden/Post FX/Depth Of Field")
            {
                if (pass == 0)
                {
                    // LinearEyeDepth of the camera depth texture: the far plane everywhere (cleared; nothing the game
                    // draws writes depth). The CoC: (depth - _Distance) * _LensCoeff / depth, 0.5 at none.
                    float far = fxCamera?.Far ?? 1000f, dist = F(ms, distanceId, 10f);
                    float coc = (far - dist) * F(ms, lensCoeffId, 0f) / Math.Max(far, 1e-5f);
                    p[0] = Mathf.Clamp01(coc * 0.5f * F(ms, rcpMaxCocId, 1f) + 0.5f);
                    if (blitDst != null) cocValues[blitDst] = p[0];
                    return DofCoc;
                }
                if (pass == 2)
                {
                    tex2 = T(ms, cocTexId);
                    p[0] = tx; p[1] = ty; p[2] = F(ms, maxCocId, 0f);
                    return DofPrefilter;
                }
                if (pass >= 3 && pass <= 6)
                {
                    // The bokeh filter: pass 3 + the profile's kernelSize (Small, Medium, Large, VeryLarge).
                    p[0] = tx; p[1] = ty; p[2] = F(ms, maxCocId, 0f); p[3] = F(ms, rcpAspectId, 1f);
                    return pass == 3 ? DofBokehSmall : pass == 4 ? DofBokehMedium : pass == 5 ? DofBokehLarge : DofBokehVeryLarge;
                }
                if (pass == 7) { p[0] = tx; p[1] = ty; return DofPostfilter; }
                return -1;
            }
            if (shader == "Hidden/Post FX/Uber Shader" && pass == 0)
            {
                // The keywords PostProcessingBehaviour can set; the game's glow profiles found so far set BLOOM and
                // DEPTH_OF_FIELD (any other falls back to a copy, logged).
                foreach (var k in ms.Keywords)
                    if (k != "BLOOM" && k != "DEPTH_OF_FIELD" && k != "UNITY_COLORSPACE_GAMMA") return -1;
                bool bloom = Kw("BLOOM"), dof = Kw("DEPTH_OF_FIELD");
                var bt = bloom ? T(ms, bloomTexId) : null;
                var dt = dof ? T(ms, dofTexId) : null;
                var settings = V(ms, bloomSettingsId, Vector4.zero);
                p[0] = ty; p[1] = bloom ? 1f : 0f; p[2] = dof ? 1f : 0f; p[3] = settings.y;
                p[4] = settings.x; p[5] = V(ms, dofParamsId, Vector4.zero).z;
                p[6] = dof && T(ms, dofCocTexId) is RenderTexture ct && cocValues.TryGetValue(ct, out float cv) ? cv : 0.5f;
                p[8] = TexelX(bt); p[9] = TexelY(bt); p[10] = TexelX(dt); p[11] = TexelY(dt);
                tex2 = bt;
                pendingTex3 = dt;
                return PostFxUber;
            }
            return -1;
        }

        /// <summary>The uber shader's third texture, for Blit to put on its item.</summary>
        static Texture pendingTex3;

        // ------------------------------------------------------------ render textures

        public static int Width(Texture t) => t is RenderTexture rt ? Icalls.UnityEngine_RenderTexture__Internal_GetWidth(rt) : Icalls.TextureWidth(t);
        public static int Height(Texture t) => t is RenderTexture rt ? Icalls.UnityEngine_RenderTexture__Internal_GetHeight(rt) : Icalls.TextureHeight(t);

        static readonly Dictionary<RenderTexture, int> targetIds = new Dictionary<RenderTexture, int>(ReferenceEqualityComparer.Instance as IEqualityComparer<RenderTexture>);

        /// <summary>A render texture's number for the hosts (1 up, kept for its life).</summary>
        public static int TargetId(RenderTexture rt)
        {
            if (rt == null) return 0;
            if (!targetIds.TryGetValue(rt, out int id)) targetIds[rt] = id = targetIds.Count + 1;
            return id;
        }

        sealed class Temp
        {
            public RenderTexture Rt;
            public int W, H, LastFrame;
            public bool InUse;
            /// <summary>Half floats (a DefaultHDR or other float format asked for): the hosts' float targets.</summary>
            public bool Hdr;
        }
        static readonly List<Temp> temps = new List<Temp>();

        /// <summary>RenderTexture.GetTemporary: a free one of that size (and of half floats or not), or a new one (kept for the frames after).</summary>
        public static RenderTexture GetTemporary(int w, int h, bool hdr = false)
        {
            w = Math.Max(1, w); h = Math.Max(1, h);
            foreach (var t in temps)
                if (!t.InUse && t.W == w && t.H == h && t.Hdr == hdr) { t.InUse = true; t.LastFrame = Clock.FrameCount; return t.Rt; }
            var rt = Lifecycle.NewManaged<RenderTexture>();
            Objects.Register(rt, new NAsset(), "TempBuffer " + (temps.Count + 1) + " " + w + "x" + h + (hdr ? " half" : ""), persistent: true);
            Icalls.UnityEngine_RenderTexture__Internal_SetWidth(rt, w);
            Icalls.UnityEngine_RenderTexture__Internal_SetHeight(rt, h);
            temps.Add(new Temp { Rt = rt, W = w, H = h, InUse = true, LastFrame = Clock.FrameCount, Hdr = hdr });
            return rt;
        }

        /// <summary>A temporary of half floats (the hosts draw it into a float target, sampled without filtering on the console).</summary>
        public static bool IsHdr(RenderTexture rt)
        {
            if (rt == null) return false;
            foreach (var t in temps) if (ReferenceEquals(t.Rt, rt)) return t.Hdr;
            return false;
        }

        /// <summary>The formats PostProcessing's buffers ask for that are floats (DefaultHDR is ARGBHalf on Windows).</summary>
        public static bool IsFloatFormat(RenderTextureFormat f) => f == RenderTextureFormat.ARGBHalf || f == RenderTextureFormat.DefaultHDR
            || f == RenderTextureFormat.ARGBFloat || f == RenderTextureFormat.RGFloat || f == RenderTextureFormat.RGHalf
            || f == RenderTextureFormat.RFloat || f == RenderTextureFormat.RHalf || f == RenderTextureFormat.RGB111110Float;

        /// <summary>A free temporary of that size that none of <paramref name="taken"/> is (a grab's copy: RenderList.SplitForGrabs).</summary>
        public static RenderTexture GetTemporaryExcept(int w, int h, HashSet<RenderTexture> taken)
        {
            w = Math.Max(1, w); h = Math.Max(1, h);
            foreach (var t in temps)
                if (!t.InUse && t.W == w && t.H == h && !t.Hdr && !taken.Contains(t.Rt)) { t.InUse = true; t.LastFrame = Clock.FrameCount; return t.Rt; }
            var rt = Lifecycle.NewManaged<RenderTexture>();
            Objects.Register(rt, new NAsset(), "TempBuffer " + (temps.Count + 1) + " " + w + "x" + h, persistent: true);
            Icalls.UnityEngine_RenderTexture__Internal_SetWidth(rt, w);
            Icalls.UnityEngine_RenderTexture__Internal_SetHeight(rt, h);
            temps.Add(new Temp { Rt = rt, W = w, H = h, InUse = true, LastFrame = Clock.FrameCount });
            return rt;
        }

        public static bool IsTemporary(RenderTexture rt)
        {
            foreach (var t in temps) if (ReferenceEquals(t.Rt, rt)) return true;
            return false;
        }

        public static void ReleaseTemporary(RenderTexture rt)
        {
            foreach (var t in temps) if (ReferenceEquals(t.Rt, rt)) { t.InUse = false; return; }
        }

        /// <summary>After the frame's list: temporaries a script kept are free again (Unity frees them a few frames on).</summary>
        static void EndFrame()
        {
            foreach (var t in temps) t.InUse = false;
        }

        // ------------------------------------------------------------ image effects

        static readonly List<NBehaviour> fxScratch = new List<NBehaviour>();

        /// <summary>The camera's enabled scripts with OnRenderImage, in component order (Unity's chain).</summary>
        public static List<NBehaviour> ImageEffects(NCamera cam)
        {
            fxScratch.Clear();
            var comps = cam.GameObject.Components;
            for (int i = 0; i < comps.Count; i++)
                if (comps[i] is NBehaviour b && !b.Destroyed && b.Enabled && b.Messages?.OnRenderImage != null) fxScratch.Add(b);
            return fxScratch;
        }

        internal static bool Recording;
        static readonly object[] fxArgs = new object[2];
        static readonly HashSet<Type> loggedFx = new HashSet<Type>();

        /// <summary>One script's OnRenderImage(source, destination); its Graphics.Blit calls become blit views.</summary>
        public static void RunImageEffect(NBehaviour b, RenderTexture src, RenderTexture dst)
        {
            int first = RenderList.ViewCount;
            Recording = true;
            fxCamera = null;
            var comps = b.GameObject.Components;
            for (int i = 0; i < comps.Count && fxCamera == null; i++) fxCamera = comps[i] as NCamera;
            fxArgs[0] = src; fxArgs[1] = dst;
            try { b.Messages.OnRenderImage.Invoke(b.Managed, fxArgs); }
            catch (TargetInvocationException e) { Exceptions.Report(e.InnerException ?? e, b, "OnRenderImage"); }
            finally { Recording = false; fxArgs[0] = fxArgs[1] = null; }
            if (loggedFx.Add(b.Managed.GetType())) LogEffect(b);
            HalfRateSequence(b, first);
        }

        static void LogEffect(NBehaviour b)
        {
            var sb = new System.Text.StringBuilder("EFFECT " + b.Managed.GetType().Name + " on " + b.GameObject.Name + ":");
            foreach (var f in b.Managed.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var v = f.GetValue(b.Managed);
                if (v is float || v is int || v is bool || v is Vector2 || v is Vector4 || v is Enum) sb.Append(' ').Append(f.Name).Append('=').Append(v);
            }
            Log.Line(sb.ToString());
        }

        static readonly Dictionary<Type, FieldInfo> sequenceFields = new Dictionary<Type, FieldInfo>();
        // Sequences whose shown frames were read ahead (the first time the effect drew them).
        static readonly HashSet<Texture2D[]> sequencesAhead = new HashSet<Texture2D[]>();

        /// <summary>
        /// An effect's overlay from a texture sequence (the film grain: 127 frames at 1024x512, a new one every
        /// 25 ms) shows its even frames only, each for two steps: on the console the 64 kept frames are 8 MB at
        /// half size, all 127 would be 16 MB of the 112 MB its textures may use. The grain still changes 20 times
        /// a second (film runs at 24).
        /// </summary>
        static void HalfRateSequence(NBehaviour b, int firstView)
        {
            var type = b.Managed.GetType();
            if (!sequenceFields.TryGetValue(type, out var field))
            {
                field = type.GetField("textures", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field != null && field.FieldType != typeof(Texture2D[])) field = null;
                sequenceFields[type] = field;
            }
            if (field == null || !(field.GetValue(b.Managed) is Texture2D[] seq) || seq.Length < 2) return;
            // Its frames read ahead the first time it draws (the boot hold's frames, under the black): each came
            // from the drive as the grain first showed it, 19 of them in the MDHR logo's first 1.5 s (the
            // twenty-seventh run), the frame waiting ~8 ms for each (a dropped frame).
            if (RenderList.ReadAhead != null && sequencesAhead.Add(seq))
                for (int i = 0; i < seq.Length; i += 2)
                    if (seq[i] != null) RenderList.ReadAhead(seq[i], new Vector4(0, 0, 1, 1));
            for (int v = firstView; v < RenderList.ViewCount; v++)
                foreach (var it in RenderList.ViewAt(v).Items)
                {
                    if (it.Tex2 == null) continue;
                    int i = Array.IndexOf(seq, it.Tex2 as Texture2D);
                    if (i > 0 && (i & 1) == 1 && seq[i - 1] != null) it.Tex2 = seq[i - 1];
                }
        }

        /// <summary>Graphics.Blit while an image effect runs: a view of one quad over the target (null: the screen).</summary>
        internal static void Blit(Texture src, RenderTexture dst, Material mat, int pass)
        {
            if (!Recording)
            {
                if (warnedBlits.Add("outside")) Log.Line("EFFECT Graphics.Blit outside OnRenderImage (not drawn)");
                return;
            }
            int w = dst != null ? Width(dst) : Icalls.ScreenWidth, h = dst != null ? Height(dst) : Icalls.ScreenHeight;
            var it = RenderList.AddBlit(dst, w, h);
            it.Texture = src;
            it.Material = mat;
            it.P ??= new float[ParamCount];
            blitDst = dst; pendingTex3 = null;
            it.Effect = BlitMode(mat, pass, src, it.P, out it.Tex2);
            it.Tex3 = pendingTex3;
            blitDst = null; pendingTex3 = null;
        }

        internal static void BeginFrame() { }
        internal static void FinishFrame() => EndFrame();
    }

    public static partial class Icalls
    {
        public static RenderTexture UnityEngine_RenderTexture__INTERNAL_CALL_GetTemporary_Internal(ref RenderTextureDescriptor desc)
            => Effects.GetTemporary(desc.width, desc.height, Effects.IsFloatFormat(desc.colorFormat));
        // RenderTexture.active (GlowText clears its glow texture through it) and GL.Clear into it: a clear view first next frame.
        static RenderTexture activeRt;
        public static RenderTexture UnityEngine_RenderTexture__get_active() => activeRt;
        public static void UnityEngine_RenderTexture__set_active(RenderTexture value) => activeRt = value;
        public static void UnityEngine_GL__GLClear_Injected(bool clearDepth, bool clearColor, ref Color backgroundColor, float depth)
        {
            if (clearColor && activeRt != null) RenderList.ClearNextFrame(activeRt, backgroundColor);
        }
        public static void UnityEngine_RenderTexture__ReleaseTemporary(RenderTexture temp) => Effects.ReleaseTemporary(temp);
        public static void UnityEngine_RenderTexture__Internal_CreateRenderTexture(RenderTexture rt)
        {
            if (Objects.Of(rt) == null) Objects.Register(rt, new NAsset(), "RenderTexture");
        }
        public static void UnityEngine_Graphics__Blit(Texture source, RenderTexture dest) => Effects.Blit(source, dest, null, -1);
        public static void UnityEngine_Graphics__INTERNAL_CALL_Blit(Texture source, RenderTexture dest, ref Vector2 scale, ref Vector2 offset) => Effects.Blit(source, dest, null, -1);
        public static void UnityEngine_Graphics__INTERNAL_CALL_Internal_BlitMaterial(Texture source, RenderTexture dest, Material mat, int pass, bool setRT, ref Vector2 scale, ref Vector2 offset)
            => Effects.Blit(source, dest, mat, pass);
    }
}
