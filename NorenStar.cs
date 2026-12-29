using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;
using HarmonyLib;

namespace Radiance
{
    // Main-sequence stellar & orbital model for NOREN_STAR.
    // All planetary distances are preserved; setting N31 (0.10602 AU) to
    // 1.00 S_earth (1361 W/m^2) requires L = 0.01124 L_sun -> M3.2V main-
    // sequence star: M ~ 0.34 M_sun, R ~ 0.315 R_sun, T_eff ~ 3350 K
    // (Pecaut & Mamajek 2013).
    //
    // Binds exclusively to un-obfuscated public fields on xo.starSystem_Model
    // and xo.starSystem_Engine so minor game updates never break it.
    internal sealed class NorenStar
    {
        private const double G = 6.67430e-11;
        private const double SolarMassKg = 1.98847e30;
        private const double AU = 1.495978707e11;
        private const double N31SemiMajorM = StellarDisk.ReferenceDistance;
        private const double SecondsPerDay = 86400.0;
        internal const int StarIndex = 3;

        // A temporary missing transform may occur during scene changes.
        // Follow moons to their parent rather than using the moon's orbit.
        internal double OrbitDistance(GameBinding binding, int index)
        {
            if(!Resolve(binding)) return 0;
            var data=BodyData;
            for(int i=0;data!=null && i<data.Length;i++) {
                if(index<0 || index>=data.Length || index==StarIndex || !data[index]) break;
                var body=data[index];
                index=body.orbitingAroundThisBodyIndex;
                if(index==StarIndex) return body.orbitRadius_mioKm*1e9;
            }
            return 0;
        }

        public ConfigEntry<bool> Enabled;
        public ConfigEntry<bool> OverrideOrbits;
        public ConfigEntry<float> MassSolar;
        public ConfigEntry<float> TemperatureK;
        public ConfigEntry<float> SpectrumStrength;
        public ConfigEntry<float> ChromaticAdaptation;

        // Live overrides (null = follow config).
        public float? LiveMassSolar;
        public float? LiveTemperatureK;
        public float? LiveSpectrumStrength;
        public float? LiveAdaptation;

        public float EffectiveMassSolar => Mathf.Clamp(LiveMassSolar ?? MassSolar.Value, 0.05f, 10f);
        public float EffectiveTempK => LiveTemperatureK ?? TemperatureK.Value;
        public float EffectiveSpectrumStrength => Mathf.Clamp01(LiveSpectrumStrength ?? SpectrumStrength.Value);
        public float EffectiveAdaptation => Mathf.Clamp01(LiveAdaptation ?? ChromaticAdaptation.Value);
        public bool Active => Enabled.Value;
        public bool OrbitsActive => Enabled.Value && OverrideOrbits.Value;

        // Exact main-sequence luminosity implied by 1.0 S_earth at N31 (0.10602 AU).
        public const float CalibratedLuminositySolar = (float)((N31SemiMajorM / AU) * (N31SemiMajorM / AU));

        private object _boundSource;
        private object _model;
        private object _engine;
        private FieldInfo _fBodyData, _fStepBase, _fTimeScale, _fAngleStep;
        // Read live arrays and timing values every frame without boxing the
        // scalars. Preserve reflection fallback for other game builds.
        private AccessTools.FieldRef<object, StarSystemData_Body[]> _readBodies;
        private AccessTools.FieldRef<object, float[]> _readSteps;
        private AccessTools.FieldRef<object, float> _readStepBase;
        private AccessTools.FieldRef<object, int> _readTimeScale;
        private StarSystemData_Body[] BodyData => _readBodies != null
            ? _readBodies(_model) : _fBodyData.GetValue(_model) as StarSystemData_Body[];
        private float[] AngleSteps => _readSteps != null
            ? _readSteps(_engine) : _fAngleStep.GetValue(_engine) as float[];
        private FieldInfo _fPeriodVal, _fPeriodVal2, _fPeriodTitle, _fVelVal;
        private bool _resolveAttempted, _resolved;

        private float[] _stockPeriods;
        private float _lastAppliedMass = -1f;
        private int _lastTimeScale = int.MinValue;
        private bool _lastOrbitsActive;

        private float _cachedTempK = float.NaN;
        private Color _cachedLinear = Color.white;
        private Color _cachedGamma = Color.white;

        private Light _savedLight;
        private Camera _lightCamera;
        private Color _savedLightColor;
        private bool _lightApplied;

        public void Bind(ConfigFile config)
        {
            Enabled = config.Bind("NorenStar", "UseMainSequenceModel", true,
                "Model NOREN_STAR as a main-sequence M3.2V star matching 1.0 S_earth " +
                "(1361 W/m^2) at N31's 0.106 AU orbit (L=0.01124 L_sun, M~0.34 M_sun, T~3350 K).");
            OverrideOrbits = config.Bind("NorenStar", "OverridePlanetOrbits", true,
                "Keep all planetary orbital distances unchanged while scaling orbital periods " +
                "and angular velocities around NOREN_STAR to match StarMassSolar (moons around N31 unchanged).");
            MassSolar = config.Bind("NorenStar", "StarMassSolar", 0.34f,
                "NOREN_STAR mass in solar masses for planetary orbit velocities/periods. " +
                "0.34 M_sun = empirical M3.2V main-sequence mass (Pecaut & Mamajek 2013); 1.0 restores stock periods.");
            TemperatureK = config.Bind("NorenStar", "StarTemperatureK", StellarDisk.ReferenceTemperature,
                "Blackbody effective temperature (K) used to tint NOREN_STAR sunlight. " +
                "3350 K = M3.2V, 4600 K = K4V, 5772 K = Earth Sun (G2V). Set 0 to keep stock light color.");
            SpectrumStrength = config.Bind("NorenStar", "StarSpectrumStrength", 1.0f,
                "0..1 blend from stock star color (0) toward the blackbody spectrum at StarTemperatureK (1).");
            ChromaticAdaptation = config.Bind("NorenStar", "ChromaticAdaptation", 0.75f,
                "0..1 eye/camera von Kries white-balance adaptation from D65 toward StarTemperatureK. " +
                "Applied strictly before the UI layer in HDR daylight and fades cleanly back to neutral in space/night.");
        }

        public void ResetLive()
        {
            LiveMassSolar = null;
            LiveTemperatureK = null;
            LiveSpectrumStrength = null;
            LiveAdaptation = null;
            _lastAppliedMass = -1f;
        }

        // Pre-UI linear diagonal von Kries white-balance gain from D65 toward the
        // effective star temperature, weighted by local daylight so stars and night
        // airglow keep their natural D65 colors.
        public Color WhiteBalanceGain(float daylightWeight)
        {
            if (!Active) return Color.white;
            float t = EffectiveTempK;
            float adapt = EffectiveAdaptation * Mathf.Clamp01(daylightWeight);
            if (t <= 100f || adapt <= 1e-4f) return Color.white;
            UpdateBlackbody(t);
            // Luminance-normalized illuminant (Y = 1).
            float ly = 0.2126f * _cachedLinear.r + 0.7152f * _cachedLinear.g + 0.0722f * _cachedLinear.b;
            float ir = _cachedLinear.r / Mathf.Max(ly, 1e-4f);
            float ig = _cachedLinear.g / Mathf.Max(ly, 1e-4f);
            float ib = _cachedLinear.b / Mathf.Max(ly, 1e-4f);
            float wr = 1f / Mathf.Max(ir, 0.05f);
            float wg = 1f / Mathf.Max(ig, 0.05f);
            float wb = 1f / Mathf.Max(ib, 0.05f);
            float wy = 0.2126f * wr + 0.7152f * wg + 0.0722f * wb;
            wr /= wy; wg /= wy; wb /= wy;
            return new Color(
                Mathf.Lerp(1f, wr, adapt),
                Mathf.Lerp(1f, wg, adapt),
                Mathf.Lerp(1f, wb, adapt),
                1f);
        }

        // Unblended blackbody colour (max=1) at EffectiveTempK for tint replacement.
        public Color BlackbodyGamma
        {
            get
            {
                if (!Active) return Color.white;
                float t = EffectiveTempK;
                if (t <= 100f) return Color.white;
                UpdateBlackbody(t);
                return _cachedGamma;
            }
        }

        // Replace the game's warm stock sunlight colour with the physical
        // blackbody tint instead of multiplying two warm colours together.
        public Color ApplyStarTint(Color stockColor)
        {
            if (!Active) return stockColor;
            float t = EffectiveTempK;
            float w = EffectiveSpectrumStrength;
            if (t <= 100f || w <= 0f) return stockColor;
            UpdateBlackbody(t);
            return new Color(
                Mathf.Lerp(stockColor.r, _cachedGamma.r, w),
                Mathf.Lerp(stockColor.g, _cachedGamma.g, w),
                Mathf.Lerp(stockColor.b, _cachedGamma.b, w),
                stockColor.a);
        }

        // Returns Gamma-space RGB tint (max=1) normalized from CIE 1931 Planck blackbody.
        // Color.white when disabled or strength=0 or temp<=0.
        public Color StarTintGamma
        {
            get
            {
                if (!Active) return Color.white;
                float t = EffectiveTempK;
                float w = EffectiveSpectrumStrength;
                if (t <= 100f || w <= 0f) return Color.white;
                UpdateBlackbody(t);
                return Color.Lerp(Color.white, _cachedGamma, w);
            }
        }

        // Returns linear RGB tint (luminance Y=1, peak scaled safely to avoid hot clipping).
        public Color StarTintLinear
        {
            get
            {
                if (!Active) return Color.white;
                float t = EffectiveTempK;
                float w = EffectiveSpectrumStrength;
                if (t <= 100f || w <= 0f) return Color.white;
                UpdateBlackbody(t);
                return Color.Lerp(Color.white, _cachedLinear, w);
            }
        }

        private void UpdateBlackbody(float T)
        {
            if (Mathf.Abs(T - _cachedTempK) < 1f) return;
            _cachedTempK = T;
            T = Mathf.Clamp(T, 1500f, 15000f);

            const double h = 6.62607e-34;
            const double c = 2.99792458e8;
            const double k = 1.38065e-23;

            double X = 0, Y = 0, Z = 0;
            for (int w = 380; w <= 780; w += 5)
            {
                double lam = w * 1e-9;
                double p = (2.0 * h * c * c / Math.Pow(lam, 5.0))
                         / (Math.Exp(h * c / (lam * k * T)) - 1.0);
                X += p * XFit(w);
                Y += p * YFit(w);
                Z += p * ZFit(w);
            }

            // XYZ -> linear sRGB (D65)
            double r = Math.Max(0.0,  3.2406 * X - 1.5372 * Y - 0.4986 * Z);
            double g = Math.Max(0.0, -0.9689 * X + 1.8758 * Y + 0.0415 * Z);
            double b = Math.Max(0.0,  0.0557 * X - 0.2040 * Y + 1.0570 * Z);
            double mx = Math.Max(r, Math.Max(g, b));
            if (mx < 1e-9) { _cachedLinear = _cachedGamma = Color.white; return; }

            float lr = (float)(r / mx), lg = (float)(g / mx), lb = (float)(b / mx);
            _cachedLinear = new Color(lr, lg, lb, 1f);
            // Flight of Nova runs in Gamma color space (pow 1/2.2).
            _cachedGamma = new Color(
                Mathf.Pow(lr, 1f / 2.2f),
                Mathf.Pow(lg, 1f / 2.2f),
                Mathf.Pow(lb, 1f / 2.2f),
                1f);
        }

        // Wyman, Sloan & Shirley (2013) analytical CIE 1931 2-deg color matching fits.
        private static double XFit(double w)
        {
            double t1 = (w - 442.0) * (w < 442.0 ? 0.0624 : 0.0374);
            double t2 = (w - 599.8) * (w < 599.8 ? 0.0264 : 0.0323);
            double t3 = (w - 501.1) * (w < 501.1 ? 0.0490 : 0.0382);
            return 0.362 * Math.Exp(-0.5 * t1 * t1)
                 + 1.056 * Math.Exp(-0.5 * t2 * t2)
                 - 0.065 * Math.Exp(-0.5 * t3 * t3);
        }
        private static double YFit(double w)
        {
            double t1 = (w - 568.8) * (w < 568.8 ? 0.0213 : 0.0247);
            double t2 = (w - 530.9) * (w < 530.9 ? 0.0613 : 0.0322);
            return 0.821 * Math.Exp(-0.5 * t1 * t1)
                 + 0.286 * Math.Exp(-0.5 * t2 * t2);
        }
        private static double ZFit(double w)
        {
            double t1 = (w - 437.0) * (w < 437.0 ? 0.0845 : 0.0278);
            double t2 = (w - 459.0) * (w < 459.0 ? 0.0385 : 0.0725);
            return 1.217 * Math.Exp(-0.5 * t1 * t1)
                 + 0.681 * Math.Exp(-0.5 * t2 * t2);
        }

        // Save/restore Light.color strictly per camera render so the game's FixedUpdate
        // never compounds our spectrum tint across frames. Skipped whenever BrunetonOrbit
        // already owns Light.color for the active camera stack so the two never fight.
        public void ApplyLightPreCull(Camera cam, Light starLight, bool skip)
        {
            if (skip || _lightApplied || !cam || !starLight) return;
            if (!Active || EffectiveTempK <= 100f || EffectiveSpectrumStrength <= 0f) return;
            _lightCamera = cam;
            _savedLight = starLight;
            _savedLightColor = starLight.color;
            starLight.color = ApplyStarTint(_savedLightColor);
            _lightApplied = true;
        }

        public void RestoreLightPostRender(Camera cam = null)
        {
            if (!_lightApplied) return;
            if (cam != null && _lightCamera != null && cam != _lightCamera) return;
            if (_savedLight) _savedLight.color = _savedLightColor;
            _savedLight = null;
            _lightCamera = null;
            _lightApplied = false;
        }

        private bool Resolve(GameBinding binding)
        {
            object src = binding?.BodySource;
            if (src == null) return false;
            if (src == _boundSource && _resolveAttempted) return _resolved;
            _boundSource = src;
            _resolveAttempted = true;
            _resolved = false;
            _stockPeriods = null;
            _lastAppliedMass = -1f;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type bt = src.GetType();
            _model = bt.GetField("starSystem_Model", flags)?.GetValue(src);
            _engine = bt.GetField("starSystem_Engine", flags)?.GetValue(src);
            if (_model == null || _engine == null) return false;

            Type mt = _model.GetType();
            Type et = _engine.GetType();
            _fBodyData = mt.GetField("starSystem_BodyData", flags);
            _fStepBase = mt.GetField("orbitAngleTimeStepBase", flags);
            _fTimeScale = mt.GetField("sideralTimeScale", flags);
            _fPeriodVal = mt.GetField("text_OrbitPeriod_val", flags);
            _fPeriodVal2 = mt.GetField("text_OrbitPeriod_val2", flags);
            _fPeriodTitle = mt.GetField("text_OrbitPeriod_title", flags);
            _fVelVal = mt.GetField("text_Velocity_val", flags);
            _fAngleStep = et.GetField("starSystemModel_orbitAngleStep", flags);

            _resolved = _fBodyData != null && _fStepBase != null && _fTimeScale != null && _fAngleStep != null;
            _readBodies = GameBinding.Fast<StarSystemData_Body[]>(_fBodyData);
            _readSteps = GameBinding.Fast<float[]>(_fAngleStep);
            _readStepBase = GameBinding.Fast<float>(_fStepBase);
            _readTimeScale = GameBinding.Fast<int>(_fTimeScale);
            return _resolved;
        }

        public void UpdateOrbits(GameBinding binding, BepInEx.Logging.ManualLogSource log = null)
        {
            if (!Resolve(binding)) return;
            var bodyData = BodyData;
            var steps = AngleSteps;
            if (bodyData == null || steps == null) return;

            if (_stockPeriods == null || _stockPeriods.Length != bodyData.Length)
            {
                _stockPeriods = new float[bodyData.Length];
                for (int i = 0; i < bodyData.Length; i++)
                    _stockPeriods[i] = bodyData[i] ? bodyData[i].period_days : 0f;
            }

            float stepBase = _readStepBase != null ? _readStepBase(_model) : Convert.ToSingle(_fStepBase.GetValue(_model));
            int timeScale = _readTimeScale != null ? _readTimeScale(_model) : Convert.ToInt32(_fTimeScale.GetValue(_model));
            bool active = OrbitsActive;
            float mass = EffectiveMassSolar;
            double mKg = mass * SolarMassKg;

            bool needsUpdate = active != _lastOrbitsActive || timeScale != _lastTimeScale || Mathf.Abs(mass - _lastAppliedMass) >= 1e-5f;
            if (!needsUpdate)
            {
                // Detect if the game's own star-system initializer overwrote period_days or steps[i].
                for (int i = 0; i < bodyData.Length; i++)
                {
                    var bd = bodyData[i];
                    if (!bd || bd.orbitingAroundThisBodyIndex != StarIndex || bd.orbitRadius_mioKm <= 0f) continue;
                    double aM = bd.orbitRadius_mioKm * 1e9;
                    float expectedDays = active
                        ? (float)(2.0 * Math.PI * Math.Sqrt(aM * aM * aM / (G * mKg)) / SecondsPerDay)
                        : _stockPeriods[i];
                    if (expectedDays <= 0f) continue;
                    float expectedStep = stepBase / expectedDays * timeScale;
                    if (Mathf.Abs(bd.period_days - expectedDays) > Mathf.Max(0.01f, expectedDays * 1e-3f)
                        || (i < steps.Length && Mathf.Abs(steps[i] - expectedStep) > Mathf.Max(1e-7f, Mathf.Abs(expectedStep) * 1e-3f)))
                    {
                        needsUpdate = true;
                        break;
                    }
                }
            }
            if (!needsUpdate) return;

            _lastOrbitsActive = active;
            _lastTimeScale = timeScale;
            _lastAppliedMass = mass;

            var pVal = _fPeriodVal?.GetValue(_model) as Array;
            var pVal2 = _fPeriodVal2?.GetValue(_model) as Array;
            var vVal = _fVelVal?.GetValue(_model) as Array;

            int updated = 0;
            for (int i = 0; i < bodyData.Length; i++)
            {
                var bd = bodyData[i];
                if (!bd || bd.orbitingAroundThisBodyIndex != StarIndex || bd.orbitRadius_mioKm <= 0f) continue;

                double aM = bd.orbitRadius_mioKm * 1e9;
                float targetDays;
                double velKms = 0;
                if (active)
                {
                    double tSec = 2.0 * Math.PI * Math.Sqrt(aM * aM * aM / (G * mKg));
                    targetDays = (float)(tSec / SecondsPerDay);
                    velKms = Math.Sqrt(G * mKg / aM) / 1000.0;
                }
                else
                {
                    targetDays = _stockPeriods[i];
                    if (targetDays > 0f)
                        velKms = (2.0 * Math.PI * aM / (targetDays * SecondsPerDay)) / 1000.0;
                }

                if (targetDays <= 0f) continue;
                bd.period_days = targetDays;
                if (i < steps.Length)
                    steps[i] = stepBase / targetDays * timeScale;

                SetText(pVal, i, targetDays < 2f ? Math.Round(targetDays * 24f, 1).ToString()
                                 : targetDays < 20f ? Math.Round(targetDays, 1).ToString()
                                 : Mathf.RoundToInt(targetDays).ToString());
                SetText(pVal2, i, targetDays < 2f ? ""
                                  : Math.Round(targetDays / 365f, 2).ToString());
                SetText(vVal, i, velKms.ToString("F2"));
                updated++;
            }

            if (log != null)
                log.LogInfo($"NorenStar orbits {(active ? $"M={mass:F3} M_sun" : "stock")} (timeScale={timeScale}): updated {updated} planet(s), tint={StarTintGamma}.");
        }

        private static void SetText(Array texts, int index, string value)
        {
            if (texts == null || index < 0 || index >= texts.Length) return;
            object item = texts.GetValue(index);
            if (item == null) return;
            var prop = item.GetType().GetProperty("text");
            if (prop != null && prop.CanWrite) prop.SetValue(item, value, null);
        }

        public string Summary(GameBinding binding)
        {
            Color g = StarTintGamma;
            var sb = new System.Text.StringBuilder();
            sb.Append($"model={(Active ? "on" : "off")} orbits={(OrbitsActive ? "on" : "off")} ");
            sb.Append($"M={EffectiveMassSolar:F3}Msun L={CalibratedLuminositySolar:F5}Lsun ");
            sb.Append($"T={EffectiveTempK:F0}K spec={EffectiveSpectrumStrength:F2} adapt={EffectiveAdaptation:F2} ");
            sb.Append($"tint=({g.r:F3},{g.g:F3},{g.b:F3})");

            if (Resolve(binding))
            {
                var bodyData = BodyData;
                var steps = AngleSteps;
                var bodies = binding.Bodies;
                if (bodyData != null && steps != null)
                {
                    double mKg = EffectiveMassSolar * SolarMassKg;
                    for (int i = 0; i < bodyData.Length; i++)
                    {
                        var bd = bodyData[i];
                        if (!bd || bd.orbitingAroundThisBodyIndex != StarIndex || bd.orbitRadius_mioKm <= 0f) continue;
                        string name = (bodies != null && i < bodies.Length && bodies[i]) ? bodies[i].bodyName.ToString() : $"B{i}";
                        double aM = bd.orbitRadius_mioKm * 1e9;
                        double vKms = Math.Sqrt(G * mKg / aM) / 1000.0;
                        float st = i < steps.Length ? steps[i] : 0f;
                        float flux = (float)((N31SemiMajorM * N31SemiMajorM) / (aM * aM));
                        sb.Append($" | {name}:a={bd.orbitRadius_mioKm:F2}Mkm,T={bd.period_days:F2}d,v={vKms:F1}km/s,S={flux:F2}x,step={st:G4}");
                    }
                }
            }
            return sb.ToString();
        }
    }
}
