using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    internal struct ExposureSettings
    {
        public float KeyValue;
        public float StarIrradiance;
        public float MeasuredLuminance;      // < 0 when no reading is available
        public float HistogramLight;
        public float MeterSmoothing, MeterDeadband;
        public float RenderScale;            // the exposure already applied to the frame
        public bool PreferMeasured, Settling;
        public float TauLight, TauDark;
        public float MinGain, MaxGain;
        public float EVBias;
        public float VesselFill, VesselAlbedo;
        public float SkyWeight;
    }

    // ===================================================================
    // Auto-exposure, predicted rather than measured.
    // ===================================================================
    // Dynamic Sky decided how dark the sky should be by asking "how much
    // atmosphere is above me, how big is that planet, is the star in
    // frame" and blending three fudge terms until the result looked right.
    // It worked, and every term in it was a stand-in for a quantity nobody
    // was computing.
    //
    // Once the scene model exists, that quantity is available directly.
    // Average frame luminance is
    //
    //     L = SUM over sources of (source radiance * fraction of frame it covers)
    //
    // and the model already produces the radiance of every body -- total
    // reflected irradiance over the solid angle it arrives across. So the
    // exposure system stops guessing and starts reading. This is the same
    // approach SpaceEngine takes, and it works for the same reason: in
    // space the scene content is unusually predictable, so predicting it
    // beats measuring it and costs no readback.
    //
    // Four sources, all in the model's units where direct starlight is 1:
    //
    //   bodies   mean radiance * frame coverage. A planet filling your
    //            view at close range dominates everything.
    //   star     a point source, so its contribution to the AVERAGE is
    //            its irradiance divided by the frame's solid angle -- tiny
    //            in area, enormous in flux, which is exactly why looking
    //            at the sun stops you seeing anything else.
    //   vessel   your own sunlit hull. In cockpit view this is a large
    //            part of the frame and it is why you do not dark-adapt
    //            while flying in daylight.
    //   sky      the ambient probe, which by now includes planetshine.
    //
    // Adaptation is integrated in the LOG domain, because adaptation is
    // multiplicative: going from 1 to 2 is the same perceptual step as 2
    // to 4, and a linear integrator would spend all its time on the bright
    // end. The two time constants are asymmetric -- fast to light, slow to
    // dark -- which is the whole perceptual effect. Real rod adaptation
    // takes twenty minutes; TauDark is a game-feel number and should stay
    // one.
    internal sealed class ExposureModel
    {
        public float SceneLuminance, AdaptedLuminance = -1f, EV, Gain = 1f;
        public float GainStops => Mathf.Log(Mathf.Max(1e-9f, Gain), 2f);
        public float PredictedLuminance, MeasuredLuminance = -1f;
        public bool UsingMeasured;
        public bool GainAtMin, GainAtMax;
        public float BodyTerm, StarTerm, VesselTerm, SkyTerm;
        public float FrameSolidAngle;
        public string Dominant = "<none>";

        private float _adaptedLog;
        private bool _seeded;
        readonly StopFilter _filter = new StopFilter();

        private static readonly Vector3[] OneDir = new Vector3[1];
        private static readonly Color[] OneResult = new Color[1];

        public void Evaluate(SceneModel m, Camera cam, SphericalHarmonicsL2 probe,
                             ExposureSettings s, float dt, bool seed = false, float startupFloor = 0f)
        {
            BodyTerm = StarTerm = VesselTerm = SkyTerm = 0f;
            Dominant = "<none>";

            if (cam == null) return;

            Vector3 fwd = cam.transform.forward;

            // Solid angle of the frame, exactly, for a rectangular pyramid.
            float vFov = Mathf.Max(1f, cam.fieldOfView) * Mathf.Deg2Rad;
            float hFov = 2f * Mathf.Atan(Mathf.Tan(vFov * 0.5f) * Mathf.Max(0.1f, cam.aspect));
            FrameSolidAngle = Mathf.Max(1e-4f,
                4f * Mathf.Asin(Mathf.Clamp(Mathf.Sin(hFov * 0.5f) * Mathf.Sin(vFov * 0.5f), -1f, 1f)));

            float halfDiag = Mathf.Sqrt(vFov * vFov + hFov * hFov) * 0.5f * Mathf.Rad2Deg;

            // --- bodies ---
            float covered = 0f;
            float best = 0f;
            for (int i = 0; i < m.Reports.Count; i++)
            {
                BodyReport r = m.Reports[i];
                if (r.SolidAngle <= 0f || r.MeanRadiance <= 0f) continue;

                float angle = Vector3.Angle(fwd, r.Direction);
                float edge = Mathf.Max(0f, angle - r.AngRadDeg);
                float weight = 1f - Mathf.Clamp01(edge / Mathf.Max(1f, halfDiag));
                if (weight <= 0f) continue;

                float coverage = Mathf.Clamp01(r.SolidAngle / FrameSolidAngle) * weight;
                float term = r.MeanRadiance * coverage;

                BodyTerm += term;
                covered = Mathf.Clamp01(covered + coverage);

                if (term > best) { best = term; Dominant = r.Name; }
            }

            // --- the star itself ---
            if (m.StarDir.sqrMagnitude > 1e-6f)
            {
                float angle = Vector3.Angle(fwd, m.StarDir);
                float weight = 1f - Mathf.Clamp01((angle - halfDiag * 0.5f) / Mathf.Max(1f, halfDiag));
                if (weight > 0f)
                {
                    StarTerm = Mathf.Max(0f, s.StarIrradiance) * m.EclipseFactor
                               * weight / FrameSolidAngle;
                    if (StarTerm > best) { best = StarTerm; Dominant = "<star>"; }
                }
            }

            // --- your own hull ---
            VesselTerm = Mathf.Clamp01(s.VesselFill) * Mathf.Max(0f, s.VesselAlbedo)
                         * Mathf.Max(0f, s.StarIrradiance) * m.EclipseFactor / Mathf.PI;

            // --- everything else: the ambient environment, planetshine included ---
            OneDir[0] = fwd;
            probe.Evaluate(OneDir, OneResult);
            Color c = OneResult[0];
            SkyTerm = Mathf.Max(0f, (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b))
                      / Mathf.PI * Mathf.Max(0f, s.SkyWeight) * (1f - covered);

            PredictedLuminance = Mathf.Max(1e-6f, BodyTerm + StarTerm + VesselTerm + SkyTerm);
            MeasuredLuminance = s.MeasuredLuminance;

            // Prediction is a model of the scene; measurement is the frame
            // the game actually drew. Where they disagree the measurement
            // wins, because it is the thing being looked at -- and the model
            // cannot see inside the planet shaders at all. It predicts a
            // Lambertian sphere; what those shaders actually render is their
            // own business, and metering is how the system finds out.
            UsingMeasured = s.PreferMeasured && MeasuredLuminance >= 0f;

            if (UsingMeasured)
            {
                // Normalize by the exposure of this exact readback. Filter
                // changes in stops before the eye adaptation model runs.
                float metered = s.HistogramLight / Mathf.Max(1e-6f, s.RenderScale);
                SceneLuminance = _filter.Step(metered,dt,s.MeterSmoothing,s.MeterDeadband,s.Settling);
            }
            else
            {
                SceneLuminance = Mathf.Max(PredictedLuminance, startupFloor);
            }

            // --- adaptation ---
            float target = Mathf.Log(SceneLuminance, 2f);
            if (!_seeded || seed)
            {
                _adaptedLog = target;
                _seeded = true;
            }
            else
            {
                float tau = target > _adaptedLog
                    ? Mathf.Max(0.01f, s.TauLight)
                    : Mathf.Max(0.01f, s.TauDark);
                _adaptedLog += (target - _adaptedLog)
                               * (1f - Mathf.Exp(-Mathf.Max(0f, dt) / tau));
            }

            AdaptedLuminance = Mathf.Pow(2f, _adaptedLog);
            EV = _adaptedLog + s.EVBias;

            // Classic key-value metering: put the adapted luminance at
            // mid-grey. MaxGain defaults to 1 so adaptation only ever
            // darkens relative to stock -- the game's content is LDR and
            // already exposed for daylight, so there is nothing above 1 to
            // recover and brightening would only amplify quantisation.
            float gain = Mathf.Max(0f, s.KeyValue) / Mathf.Max(1e-6f, Mathf.Pow(2f, EV));
            float lo = Mathf.Max(0f, s.MinGain), hi = Mathf.Max(0.01f, s.MaxGain);

            // Which limiter is binding, if any. Every time a clamp in this
            // system has gone unreported it has eventually been mistaken for
            // a property of the game -- an exposure that "will not go lower"
            // reads exactly like a scene that cannot get darker.
            GainAtMin = gain < lo;
            GainAtMax = gain > hi;
            Gain = Mathf.Clamp(gain, lo, hi);
        }

        public void ResetMeter() { _filter.Reset(); }

        public void Reset() { _seeded = false; Gain = 1f; _filter.Reset(); }
    }
}
