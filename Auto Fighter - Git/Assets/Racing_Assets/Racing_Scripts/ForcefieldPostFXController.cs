using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[DisallowMultipleComponent]
public sealed class ForcefieldPostFXController : MonoBehaviour
{
    private const float BloomHardMax = 800f;
    
    [SerializeField, Tooltip("Try to find any PostProcessVolume in the scene if none assigned.")]
    private bool autoFindVolume = true;

    [Header("Setup (URP Volume)")]
    [SerializeField] private Volume volume;

    [Header("Lens Distortion")]
    [SerializeField, Tooltip("Same units as the Volume lens intensity, -1..1. Negative bulges outward (edges stretch, center stays put).")]
    [Range(-1f, 1f)] private float lensIntensity = -0.4f;
    [SerializeField, Tooltip("1 = no extra zoom. Slightly under 1 zooms in around screen center to hide the black fringe strong barrel distortion leaves at the edges.")]
    [Range(0.01f, 1f)] private float lensScale = 0.85f;
    [SerializeField, Tooltip("Offset from the middle of the screen. 0 = centered. URP itself wants 0.5; this offset is converted on apply.")]
    [Range(-1f, 1f)] private float lensCenterX = 0f;
    [SerializeField, Tooltip("Offset from the middle of the screen. 0 = centered. URP itself wants 0.5; this offset is converted on apply.")]
    [Range(-1f, 1f)] private float lensCenterY = 0f;

    [Header("Bloom")]
    [SerializeField, Range(0f, 5f)] private float bloomIntensity = 1.2f;

    [Header("Chromatic")]
    [SerializeField, Range(0f, 1f)] private float chromaticIntensity = 0.55f;

    [Header("Funky Wobble (optional)")]
    [SerializeField, Tooltip("Shifts the calm point of the lens around the screen. Leave off for a centered speed-pull.")]
    private bool wobbleCenter = false;
    [SerializeField, Tooltip("Center wobble amplitude (normalized)")]
    [Range(0f, 0.5f)] private float wobbleAmplitude = 0.06f;
    [SerializeField, Tooltip("Center wobble frequency (Hz)")]
    [Range(1f, 40f)] private float wobbleFrequency = 12f;

    [Header("Timing (unscaled, slow‑mo safe)")]
    [SerializeField, UnityEngine.Min(0.01f)] private float fadeIn = 0.08f;
    [SerializeField, UnityEngine.Min(0f)] private float hold = 0.18f;
    [SerializeField, UnityEngine.Min(0.01f)] private float fadeOut = 0.22f;

    [Header("Curves")]
    [SerializeField] private AnimationCurve easeIn = AnimationCurve.EaseInOut(0, 0, 1, 1);
    [SerializeField] private AnimationCurve easeOut = AnimationCurve.EaseInOut(0, 1, 1, 0);

    [Header("Void Wall Exposure")]
    [Tooltip("Color Adjustments post exposure when the void wall is at its closest.")]
    [SerializeField] private float voidNearPostExposure = -5f;

    [Header("Speed Boost Depth Of Field")]
    [Tooltip("Gaussian Start while no speed boost is playing.")]
    [SerializeField, Min(0f)] private float dofGaussianStartRest = 30f;
    [Tooltip("Gaussian Start while a speed boost is affecting the car.")]
    [SerializeField, Min(0f)] private float dofGaussianStartBoost = 10f;
    [Tooltip("Seconds to ease Gaussian Start between the rest and boost values.")]
    [SerializeField, Min(0.05f)] private float dofStartFadeSeconds = 0.5f;
    [Tooltip("Keep the boost depth of field up this long after the speed effect ends. 80% shorter than the old 0.35s hold.")]
    [SerializeField, Min(0f)] private float dofHoldAfterBoost = 0.07f;

    [Header("Boost Post Exposure")]
    [Tooltip("Extra Color Adjustments post exposure (EV) while a speed boost is up. Stacks on the void-wall exposure.")]
    [SerializeField] private float boostExposureEv = 1.35f;
    [Tooltip("Seconds for the boost exposure to reach full.")]
    [SerializeField, Min(0.02f)] private float boostExposureFadeIn = 0.06f;
    [Tooltip("Seconds for the boost exposure to fall off after the boost ends.")]
    [SerializeField, Min(0.05f)] private float boostExposureFadeOut = 0.6f;

    [Header("Cleanup")]
    [SerializeField] private bool resetOnDisable = true;

    [Header("Debug (read only, play mode)")]
    [SerializeField, Tooltip("Lens Distortion intensity the Volume ends the frame with.")]
    private float debugVolumeLensIntensity;

    private ChromaticAberration _ca;
    private LensDistortion _ld;
    private Bloom _bloom;
    private ColorAdjustments _colorAdj;
    private DepthOfField _dof;

    private float _baseBloom = 1.3f;
    private bool _cachedBaseBloom;
    private float _baseSaturation;
    private bool _cachedBaseSaturation;
    private float _baseHueShift;
    private bool _cachedBaseHueShift;
    private float _basePostExposure = -1.07f;
    private bool _cachedBasePostExposure;
    /// <summary>Shared so the car copy and the scene Volume copy cannot reset each other.</summary>
    private static float s_voidProximity01;

    // Shared across the car and scene volume copies so they cannot fight over one profile.
    private static bool s_speedDofWanted;
    private static float s_speedDofPulseUntil;
    private static float s_speedDofReleaseAt = -1f;
    private static float s_speedDofBlend;
    private static bool s_speedDofGaussian;
    private static int s_speedDofFrame = -1;
    private static float s_boostExposureBlend;

    // Active stacking bursts. Each runs its own independent timeline; contributions are summed each frame.
    private sealed class FxBurst
    {
        public float chroma;
        public float lens;
        public float lensScale;
        public float centerX;
        public float centerY;
        public float bloomPeak;
        public float fadeIn;
        public float hold;
        public float fadeOut;
        public float elapsed;
        public bool allowWobble = true;

        public float Total => fadeIn + hold + fadeOut;

        public float Envelope(AnimationCurve easeInCurve, AnimationCurve easeOutCurve)
        {
            if (elapsed < fadeIn)
            {
                float k = fadeIn > 0f ? Mathf.Clamp01(elapsed / fadeIn) : 1f;
                return easeInCurve != null ? Mathf.Clamp01(easeInCurve.Evaluate(k)) : k;
            }

            if (elapsed < fadeIn + hold)
                return 1f;

            float t = fadeOut > 0f ? Mathf.Clamp01((elapsed - fadeIn - hold) / fadeOut) : 1f;
            return easeOutCurve != null ? Mathf.Clamp01(easeOutCurve.Evaluate(t)) : (1f - t);
        }
    }

    private readonly List<FxBurst> _bursts = new List<FxBurst>(8);
    private float _wobbleClock;

    /// <summary>Sustained lens from speed and boost flares. Same -1..1 units as the Volume intensity. Stacks with bursts.</summary>
    private float _additiveLens;
    private bool _appliedAdditiveLens;
    private static float s_carLens;
    private static bool s_carLensSet;
    private bool _cachedLensBase;
    private float _baseLensScale = 1f;
    private Vector2 _baseLensCenter = new Vector2(0.5f, 0.5f);
    private float _baseLensX = 1f;
    private float _baseLensY = 1f;

    // Sustained finish-portal punch (bloom + saturation + hue). Holds at full until cleared/reset.
    private bool _portalHoldActive;
    private bool _portalHoldFadingOut;
    private bool _portalHoldLatched;
    private float _portalHoldWeight;
    private float _portalBloomTarget = 80f;
    private float _portalSaturationTarget = 60f;
    private float _portalHueMin = -50f;
    private float _portalHueMax = 50f;
    private float _portalHueScrollSpeed = 2.5f; // full min↔max cycles per second
    private float _portalHueClock;
    private float _portalFadeDuration = 0.35f;
    private float _portalFadeElapsed;
    private float _portalFadeOutFrom = 1f;

    void Awake()
    {
        if (!volume && autoFindVolume)
            volume = FindObjectOfType<Volume>();

        EnsureSettings();
        SnapToBase();
    }

    void OnDisable()
    {
        if (resetOnDisable)
            ResetAllEffectsImmediate();
        else
        {
            _bursts.Clear();
            ClearPortalDriveHoldImmediate();
        }
    }

    void OnDestroy()
    {
        ResetAllEffectsImmediate();
    }

    public void PlayBurst()
    {
        PlayBurst(fadeIn, hold, fadeOut);
    }

    /// <summary>
    /// Play a burst using the configured intensities (chroma/lens/scale/bloom) but with explicit,
    /// caller-controlled timing. Lets callers (e.g. the forcefield) ease the effect in/out smoothly
    /// instead of relying on the short default fade that reads as a snap.
    /// </summary>
    public void PlayBurst(float fadeInSeconds, float holdSeconds, float fadeOutSeconds)
    {
        if (!EnsureSettings()) return;
        _bursts.Add(new FxBurst
        {
            chroma = Mathf.Clamp01(chromaticIntensity),
            lens = Mathf.Clamp(lensIntensity, -1f, 1f),
            lensScale = lensScale,
            centerX = lensCenterX,
            centerY = lensCenterY,
            bloomPeak = bloomIntensity,
            fadeIn = Mathf.Max(0.01f, fadeInSeconds),
            hold = Mathf.Max(0f, holdSeconds),
            fadeOut = Mathf.Max(0.01f, fadeOutSeconds),
            elapsed = 0f
        });
    }

    // Public API to play a custom burst with overrides. Bursts STACK additively (no interrupt). Unscaled-time safe.
    // allowWobble: finish-portal / cinematic bursts should pass false — center wobble + CA creates mid-screen glitch lines.
    // includeBloom: false keeps bloom at the cached base (no punch).
    // lensScaleOverride: < 0 uses the serialized lensScale; 1 = no scale zoom (avoids the "camera slides off center" look).
    public void PlayBurstCustom(
        float chromaIntensity,
        float lensIntensityOverride,
        float holdSeconds,
        float fadeInSeconds = -1f,
        float fadeOutSeconds = -1f,
        bool allowWobble = true,
        bool includeBloom = true,
        float lensScaleOverride = -1f)
    {
        if (!EnsureSettings()) return;
        _bursts.Add(new FxBurst
        {
            chroma = Mathf.Clamp01(chromaIntensity),
            lens = Mathf.Clamp(lensIntensityOverride, -1f, 1f),
            lensScale = lensScaleOverride > 0f ? Mathf.Clamp(lensScaleOverride, 0.01f, 1f) : lensScale,
            centerX = lensCenterX,
            centerY = lensCenterY,
            bloomPeak = includeBloom ? bloomIntensity : _baseBloom,
            fadeIn = fadeInSeconds > 0f ? fadeInSeconds : Mathf.Max(0.01f, fadeIn),
            hold = Mathf.Max(0f, holdSeconds),
            fadeOut = fadeOutSeconds > 0f ? fadeOutSeconds : Mathf.Max(0.01f, fadeOut),
            elapsed = 0f,
            allowWobble = allowWobble
        });
    }

    /// <summary>0..1 envelope for the sustained portal punch (bloom / sat / hue).</summary>
    public float PortalHoldWeight => _portalHoldWeight;
    public void BeginPortalDriveHold(
        float bloomPeak,
        float saturation,
        float fadeInSeconds,
        float hueShiftMin = -50f,
        float hueShiftMax = 50f,
        float hueScrollCyclesPerSecond = 2.5f)
    {
        if (!EnsureSettings()) return;

        _portalBloomTarget = Mathf.Clamp(bloomPeak, 0f, BloomHardMax);
        _portalSaturationTarget = Mathf.Clamp(saturation, -100f, 100f);
        _portalHueMin = Mathf.Clamp(hueShiftMin, -180f, 180f);
        _portalHueMax = Mathf.Clamp(hueShiftMax, -180f, 180f);
        _portalHueScrollSpeed = Mathf.Max(0f, hueScrollCyclesPerSecond);
        _portalHueClock = 0f;
        _portalFadeDuration = Mathf.Max(0.01f, fadeInSeconds);
        _portalFadeElapsed = 0f;
        _portalHoldActive = true;
        _portalHoldFadingOut = false;
        _portalHoldLatched = false;
        _portalHoldWeight = 0f;
    }

    public void EndPortalDriveHold(float fadeOutSeconds = 0.25f)
    {
        if (_portalHoldWeight <= 0f && !_portalHoldActive && !_portalHoldLatched)
            return;

        _portalHoldActive = false;
        _portalHoldLatched = false;
        _portalHoldFadingOut = true;
        _portalFadeOutFrom = Mathf.Max(_portalHoldWeight, 0.0001f);
        _portalFadeDuration = Mathf.Max(0.01f, fadeOutSeconds);
        _portalFadeElapsed = 0f;
    }

    /// <summary>
    /// 0 = void at its follow distance (authored post exposure, -1.07), 1 = wall on the car (-5).
    /// </summary>
    public void SetVoidProximity01(float proximity01)
    {
        s_voidProximity01 = Mathf.Clamp01(proximity01);
        ApplyVoidPostExposure();
    }

    public void ClearPortalDriveHoldImmediate()
    {
        _portalHoldActive = false;
        _portalHoldFadingOut = false;
        _portalHoldLatched = false;
        _portalHoldWeight = 0f;
        _portalFadeElapsed = 0f;
        _portalHueClock = 0f;
        if (_colorAdj != null)
        {
            SetSaturation(_baseSaturation);
            SetHueShift(_baseHueShift);
        }
    }

    /// <summary>Hard reset for run teardown / quit / disable — no leftover bloom or saturation.</summary>
    public void ResetAllEffectsImmediate()
    {
        _bursts.Clear();
        _wobbleClock = 0f;
        _additiveLens = 0f;
        _appliedAdditiveLens = false;
        ClearPortalDriveHoldImmediate();
        ClearSpeedDepthOfFieldImmediate();
        SnapToBase();
    }

    /// <summary>True while a pad, ramp, grapple, button boost, or any other speed effect is still on the car.</summary>
    public static void SetSpeedBoostDepthOfField(bool active)
    {
        s_speedDofWanted = active;
    }

    /// <summary>
    /// Hold Gaussian depth of field for a one-shot speed effect (forcefield launch).
    /// The post-boost tail is added when this window ends.
    /// </summary>
    public static void PulseSpeedDepthOfField(float seconds)
    {
        if (seconds <= 0f)
            return;
        s_speedDofPulseUntil = Mathf.Max(s_speedDofPulseUntil, Time.unscaledTime + seconds);
    }

    public void ClearSpeedDepthOfFieldImmediate()
    {
        s_speedDofWanted = false;
        s_speedDofPulseUntil = 0f;
        s_speedDofReleaseAt = -1f;
        s_speedDofBlend = 0f;
        s_speedDofGaussian = false;
        s_boostExposureBlend = 0f;
        s_speedDofFrame = Time.frameCount;
        ApplySpeedDepthOfField();
        ApplyVoidPostExposure();
    }

    private void LateUpdate()
    {
        float dt = Time.unscaledDeltaTime;
        UpdateSpeedDepthOfField(dt);
        UpdatePortalHoldWeight(dt);

        bool hasBursts = _bursts.Count > 0;
        bool hasPortal = _portalHoldWeight > 0.0001f || _portalHoldActive || _portalHoldFadingOut || _portalHoldLatched;
        bool hasAdditive = Mathf.Abs(_additiveLens) > 1e-3f;
        if (!hasBursts && !hasPortal)
        {
            if (hasAdditive)
            {
                if (EnsureSettings())
                {
                    ApplyCenteredLens(_additiveLens);
                    _appliedAdditiveLens = true;
                }
            }
            else if (_appliedAdditiveLens)
            {
                if (EnsureSettings())
                    RestoreLensNeutral();
                _appliedAdditiveLens = false;
            }

            ApplyVoidPostExposure();
            ApplyCarLensOverride();
            return;
        }

        if (!EnsureSettings())
        {
            _bursts.Clear();
            ClearPortalDriveHoldImmediate();
            ApplyCarLensOverride();
            return;
        }

        float bloomAdd = 0f;
        float chromaSum = 0f;
        float lensSum = 0f;
        bool anyWobble = false;

        // Accumulate lens scale/center as an envelope-scaled DEVIATION FROM NEUTRAL (scale 1, center 0).
        float scaleDeviation = 0f;
        float centerX = 0f;
        float centerY = 0f;

        for (int i = _bursts.Count - 1; i >= 0; i--)
        {
            FxBurst b = _bursts[i];
            b.elapsed += dt;

            if (b.elapsed >= b.Total)
            {
                _bursts.RemoveAt(i);
                continue;
            }

            float e = b.Envelope(easeIn, easeOut);

            bloomAdd += (b.bloomPeak - _baseBloom) * e;
            chromaSum += b.chroma * e;
            lensSum += b.lens * e;
            if (b.allowWobble) anyWobble = true;

            if (Mathf.Abs(b.lens) > 1e-4f)
            {
                scaleDeviation += (1f - b.lensScale) * e;
                centerX += b.centerX * e;
                centerY += b.centerY * e;
            }
        }

        float bloom = _baseBloom + bloomAdd;
        if (_portalHoldWeight > 0f)
        {
            float portalBloom = Mathf.Lerp(_baseBloom, _portalBloomTarget, _portalHoldWeight);
            bloom = Mathf.Max(bloom, portalBloom);
            SetSaturation(Mathf.Lerp(_baseSaturation, _portalSaturationTarget, _portalHoldWeight));

            // Throttle hue between min/max while rings/rays are up; amplitude follows punch weight.
            _portalHueClock += dt * _portalHueScrollSpeed;
            float hueWave = 0.5f + 0.5f * Mathf.Sin(_portalHueClock * Mathf.PI * 2f);
            float hueTarget = Mathf.Lerp(_portalHueMin, _portalHueMax, hueWave);
            SetHueShift(Mathf.Lerp(_baseHueShift, hueTarget, _portalHoldWeight));
        }
        else
        {
            SetSaturation(_baseSaturation);
            SetHueShift(_baseHueShift);
        }

        SetBloom(bloom);
        SetCA(chromaSum);

        float scale = Mathf.Clamp(1f - scaleDeviation, 0.01f, 1f);
        float cx = Mathf.Clamp(centerX, -1f, 1f);
        float cy = Mathf.Clamp(centerY, -1f, 1f);

        if (wobbleCenter && anyWobble && wobbleAmplitude > 0f && wobbleFrequency > 0f && Mathf.Abs(lensSum) > 1e-4f)
        {
            _wobbleClock += dt;
            float wob = Mathf.Sin(_wobbleClock * Mathf.PI * 2f * wobbleFrequency) * wobbleAmplitude;
            cx = Mathf.Clamp(cx + wob, -1f, 1f);
            cy = Mathf.Clamp(cy - wob, -1f, 1f);
        }

        if (Mathf.Abs(_additiveLens) > 1e-3f)
        {
            lensSum += _additiveLens;
            _appliedAdditiveLens = true;
        }

        SetLD(lensSum, scale, cx, cy);

        if (_bursts.Count == 0 && _portalHoldWeight <= 0f && !_portalHoldActive && !_portalHoldFadingOut && !_portalHoldLatched)
        {
            _wobbleClock = 0f;
            if (Mathf.Abs(_additiveLens) > 1e-3f)
                ApplyCenteredLens(_additiveLens);
            else
            {
                _appliedAdditiveLens = false;
                SnapToBase();
            }
        }

        ApplyVoidPostExposure();
        ApplyCarLensOverride();
    }

    /// <summary>Car speed/boost lens. Applied again at the end of LateUpdate so a reset cannot clear it before the frame draws.</summary>
    public static void SetCarLens(float intensity)
    {
        s_carLens = Mathf.Clamp(intensity, -1f, 1f);
        s_carLensSet = true;
    }

    public static void ClearCarLens()
    {
        s_carLens = 0f;
        s_carLensSet = false;
    }

    private void ApplyCarLensOverride()
    {
        // While a car is driving the lens, its value is the only lens (0 included). Bursts can't add or zoom on top.
        if (s_carLensSet && (_ld != null || EnsureSettings()) && _ld != null)
        {
            SetLensIntensityOnly(s_carLens);
            RestoreLensShape();
        }
        debugVolumeLensIntensity = _ld != null ? _ld.intensity.value : 0f;
    }

    private void UpdatePortalHoldWeight(float dt)
    {
        // Once fully kicked in, stay pinned until ResetAllEffectsImmediate / ClearPortalDriveHold.
        if (_portalHoldLatched)
        {
            _portalHoldWeight = 1f;
            return;
        }

        if (_portalHoldActive)
        {
            _portalFadeElapsed += dt;
            float k = Mathf.Clamp01(_portalFadeElapsed / Mathf.Max(0.01f, _portalFadeDuration));
            // SmoothStep matches the void/rings engulf curve (slow bump → full when visuals own the frame).
            _portalHoldWeight = Mathf.SmoothStep(0f, 1f, k);
            if (k >= 1f)
            {
                _portalHoldWeight = 1f;
                _portalHoldLatched = true;
                _portalHoldActive = false; // latched hold; no fade unless explicitly ended
            }
            return;
        }

        if (!_portalHoldFadingOut)
            return;

        _portalFadeElapsed += dt;
        float t = Mathf.Clamp01(_portalFadeElapsed / Mathf.Max(0.01f, _portalFadeDuration));
        // easeOut is authored 1→0 in this component.
        float e = easeOut != null ? Mathf.Clamp01(easeOut.Evaluate(t)) : (1f - t);
        _portalHoldWeight = _portalFadeOutFrom * e;
        if (t >= 1f || _portalHoldWeight <= 0.001f)
        {
            _portalHoldFadingOut = false;
            _portalHoldWeight = 0f;
        }
    }

    public void SetChromaticIntensity(float v) => chromaticIntensity = Mathf.Clamp01(v);
    public void SetLensParams(float intensity, float scale, float centerX, float centerY)
    {
        lensIntensity = Mathf.Clamp(intensity, -1f, 1f);
        lensScale = Mathf.Clamp(scale, 0.01f, 1f);
        lensCenterX = Mathf.Clamp(centerX, -1f, 1f);
        lensCenterY = Mathf.Clamp(centerY, -1f, 1f);
    }

    private void SnapToBase()
    {
        if (!EnsureSettings()) return;
        SetCA(0f);
        RestoreLensNeutral();
        SetBloom(_baseBloom);
        SetSaturation(_baseSaturation);
        SetHueShift(_baseHueShift);
        ApplyVoidPostExposure();
    }

    private void UpdateSpeedDepthOfField(float dt)
    {
        if (s_speedDofFrame != Time.frameCount)
        {
            s_speedDofFrame = Time.frameCount;
            AdvanceSpeedDepthOfField(dt);
            AdvanceBoostExposure(dt);
        }

        ApplySpeedDepthOfField();
    }

    private void AdvanceSpeedDepthOfField(float dt)
    {
        bool affected = s_speedDofWanted || Time.unscaledTime < s_speedDofPulseUntil;
        // Fade in at the authored rate. Fade out in 20% of that time so trigger blur dies 80% sooner.
        float fadeSeconds = affected
            ? dofStartFadeSeconds
            : dofStartFadeSeconds * 0.2f;
        float step = dt / Mathf.Max(0.05f, fadeSeconds);

        if (affected)
            s_speedDofReleaseAt = -1f;
        else if (s_speedDofGaussian && s_speedDofReleaseAt < 0f && s_speedDofBlend > 0.02f)
            s_speedDofReleaseAt = Time.unscaledTime + Mathf.Max(0f, dofHoldAfterBoost);
        else if (!s_speedDofGaussian)
            s_speedDofReleaseAt = -1f;

        bool tail = !affected && s_speedDofReleaseAt >= 0f && Time.unscaledTime < s_speedDofReleaseAt;
        if (affected)
            s_speedDofBlend = Mathf.MoveTowards(s_speedDofBlend, 1f, step);
        else if (!tail)
            s_speedDofBlend = Mathf.MoveTowards(s_speedDofBlend, 0f, step);

        // Gaussian stays on through the tail and the fade back to the rest start.
        s_speedDofGaussian = affected || tail || s_speedDofBlend > 0.015f;
        if (!s_speedDofGaussian)
        {
            s_speedDofBlend = 0f;
            s_speedDofReleaseAt = -1f;
        }
    }

    private void ApplySpeedDepthOfField()
    {
        if (_dof == null && !EnsureSettings())
            return;
        if (_dof == null)
            return;

        float rest = Mathf.Max(0f, dofGaussianStartRest);
        float boost = Mathf.Max(0f, dofGaussianStartBoost);
        float start = Mathf.Lerp(rest, boost, Mathf.SmoothStep(0f, 1f, s_speedDofBlend));

        _dof.active = true;
        _dof.mode.overrideState = true;
        _dof.mode.value = s_speedDofGaussian ? DepthOfFieldMode.Gaussian : DepthOfFieldMode.Off;
        _dof.gaussianStart.overrideState = true;
        _dof.gaussianStart.value = start;
    }

    private void ApplyVoidPostExposure()
    {
        if (_colorAdj == null && !EnsureSettings())
            return;
        if (_colorAdj == null)
            return;

        float exposure = Mathf.Lerp(_basePostExposure, voidNearPostExposure, s_voidProximity01);
        exposure += boostExposureEv * s_boostExposureBlend;
        _colorAdj.postExposure.overrideState = true;
        _colorAdj.postExposure.value = exposure;
    }

    void AdvanceBoostExposure(float dt)
    {
        bool boosted = (s_speedDofWanted || Time.unscaledTime < s_speedDofPulseUntil)
            && !ActiveCarOutOfFuel();
        float seconds = boosted
            ? Mathf.Max(0.02f, boostExposureFadeIn)
            : Mathf.Max(0.05f, boostExposureFadeOut);
        float target = boosted ? 1f : 0f;
        s_boostExposureBlend = Mathf.MoveTowards(s_boostExposureBlend, target, dt / seconds);
    }

    static bool ActiveCarOutOfFuel()
    {
        CarController car = GameManager_Racing.Instance != null
            ? GameManager_Racing.Instance.ActiveCar
            : null;
        return car != null && car.IsOutOfFuel;
    }

    private void SetCA(float intensity)
    {
        if (_ca == null) return;

        _ca.intensity.overrideState = true;
        _ca.intensity.value = Mathf.Clamp01(intensity);
    }

    private void SetBloom(float intensity)
    {
        if (_bloom == null) return;
        _bloom.intensity.overrideState = true;
        _bloom.intensity.value = Mathf.Clamp(intensity, 0f, BloomHardMax);
    }

    private void SetSaturation(float saturation)
    {
        if (_colorAdj == null) return;
        _colorAdj.saturation.overrideState = true;
        _colorAdj.saturation.value = Mathf.Clamp(saturation, -100f, 100f);
    }

    private void SetHueShift(float hueShift)
    {
        if (_colorAdj == null) return;
        _colorAdj.hueShift.overrideState = true;
        _colorAdj.hueShift.value = Mathf.Clamp(hueShift, -180f, 180f);
    }

    private void ApplyCenteredLens(float authoredIntensity)
    {
        // Intensity only. Scale, center, and axis multipliers stay on the Volume,
        // so this number matches dragging Lens Distortion intensity in the inspector.
        SetLensIntensityOnly(authoredIntensity);
        RestoreLensShape();
    }

    private void SetLensIntensityOnly(float intensity)
    {
        if (_ld == null) return;
        _ld.active = true;
        _ld.intensity.overrideState = true;
        _ld.intensity.value = Mathf.Clamp(intensity, -1f, 1f);
    }

    /// <summary>Put scale, center, and axis multipliers back to the Volume profile. Does not change intensity.</summary>
    private void RestoreLensShape()
    {
        if (_ld == null || !_cachedLensBase) return;

        _ld.scale.overrideState = true;
        _ld.scale.value = Mathf.Clamp(_baseLensScale, 0.01f, 5f);
        _ld.center.overrideState = true;
        _ld.center.value = _baseLensCenter;
        _ld.xMultiplier.overrideState = true;
        _ld.xMultiplier.value = Mathf.Max(1e-4f, _baseLensX);
        _ld.yMultiplier.overrideState = true;
        _ld.yMultiplier.value = Mathf.Max(1e-4f, _baseLensY);
    }

    private void RestoreLensNeutral()
    {
        SetLensIntensityOnly(0f);
        RestoreLensShape();
    }

    /// <summary>
    /// Sustained lens stacked under one-shot bursts. Negative bulges outward (edges stretch, center stays put).
    /// </summary>
    public void SetAdditiveLens(float authoredIntensity)
    {
        _additiveLens = Mathf.Clamp(authoredIntensity, -1f, 1f);
    }

    /// <summary>Write the sustained lens immediately. LateUpdate also applies it; this covers whichever controller runs last.</summary>
    public void ApplyAdditiveLensNow()
    {
        if (!EnsureSettings()) return;
        if (Mathf.Abs(_additiveLens) > 1e-3f)
        {
            ApplyCenteredLens(_additiveLens);
            _appliedAdditiveLens = true;
        }
        else if (_appliedAdditiveLens)
        {
            RestoreLensNeutral();
            _appliedAdditiveLens = false;
        }
    }

    private void SetLD(float intensity, float scale, float cx, float cy)
    {
        if (_ld == null) return;

        _ld.intensity.overrideState = true;
        _ld.intensity.value = ToUrpLensIntensity(intensity);

        _ld.scale.overrideState = true;
        _ld.scale.value = Mathf.Clamp(scale, 0.01f, 1f);

        // cx/cy are offsets from the middle (0 = screen center). URP's center is a UV,
        // and (0.5, 0.5) is the middle. Writing 0 here aims the lens at the bottom-left corner.
        _ld.center.overrideState = true;
        _ld.center.value = new Vector2(
            Mathf.Clamp(0.5f + cx, 0f, 1f),
            Mathf.Clamp(0.5f + cy, 0f, 1f)
        );

        _ld.xMultiplier.overrideState = true;
        _ld.xMultiplier.value = 1f;
        _ld.yMultiplier.overrideState = true;
        _ld.yMultiplier.value = 1f;
    }

    /// <summary>Volume lens intensity is already -1..1. Negative bulges outward.</summary>
    private static float ToUrpLensIntensity(float authored)
    {
        return Mathf.Clamp(authored, -1f, 1f);
    }

    private bool EnsureSettings()
    {
        if (!volume) return false;

        // Create a runtime instance so we don't mutate the asset
        if (volume.profile == null && volume.sharedProfile != null)
            volume.profile = Instantiate(volume.sharedProfile);
        if (volume.profile == null) return false;

        EnsureOverridesExist(volume.profile);

        volume.profile.TryGet(out _ca);
        volume.profile.TryGet(out _ld);
        volume.profile.TryGet(out _bloom);
        volume.profile.TryGet(out _colorAdj);
        volume.profile.TryGet(out _dof);

        if (_ca != null)
            _ca.intensity.overrideState = true;

        if (_ld != null)
        {
            _ld.intensity.overrideState = true;
            _ld.scale.overrideState = true;
            _ld.center.overrideState = true;
            if (!_cachedLensBase)
            {
                _baseLensScale = _ld.scale.value;
                _baseLensCenter = _ld.center.value;
                _baseLensX = _ld.xMultiplier.value;
                _baseLensY = _ld.yMultiplier.value;
                _cachedLensBase = true;
            }
        }

        if (_bloom != null)
        {
            _bloom.intensity.overrideState = true;

            if (!_cachedBaseBloom)
            {
                _baseBloom = Mathf.Clamp(_bloom.intensity.value, 0f, BloomHardMax);
                if (_baseBloom <= 0f) _baseBloom = 1.3f;
                _cachedBaseBloom = true;
            }
        }

        if (_colorAdj != null)
        {
            _colorAdj.saturation.overrideState = true;
            _colorAdj.hueShift.overrideState = true;
            if (!_cachedBaseSaturation)
            {
                _baseSaturation = Mathf.Clamp(_colorAdj.saturation.value, -100f, 100f);
                _cachedBaseSaturation = true;
            }
            if (!_cachedBaseHueShift)
            {
                _baseHueShift = Mathf.Clamp(_colorAdj.hueShift.value, -180f, 180f);
                _cachedBaseHueShift = true;
            }
            _colorAdj.postExposure.overrideState = true;
            if (!_cachedBasePostExposure)
            {
                _basePostExposure = _colorAdj.postExposure.value;
                _cachedBasePostExposure = true;
            }
        }

        return (_ca != null) || (_ld != null) || (_bloom != null) || (_colorAdj != null);
    }

    private static void EnsureOverridesExist(VolumeProfile profile)
    {
        if (!profile.TryGet<ChromaticAberration>(out _)) profile.Add<ChromaticAberration>(true);
        if (!profile.TryGet<LensDistortion>(out _)) profile.Add<LensDistortion>(true);
        if (!profile.TryGet<Bloom>(out _)) profile.Add<Bloom>(true);
        if (!profile.TryGet<ColorAdjustments>(out _)) profile.Add<ColorAdjustments>(true);
        if (!profile.TryGet<DepthOfField>(out _)) profile.Add<DepthOfField>(true);
    }
}
