using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    // ===================================================================
    // Radiance 0.1 -- a lighting model, not a lighting effect
    // ===================================================================
    // Flight of Nova lights its entire universe with ONE directional light
    // plus ambient. That is the whole system: yo.dayLight, and whatever
    // RenderSettings is holding. Everything else -- the atmosphere, the
    // planet shaders, the grader -- is shading on top of those two.
    //
    // Both are driven by curves that know only one variable each:
    //
    //   lightIntensityOverSun01   sun elevation, floors at 0.101, so the
    //                             star never actually switches off
    //   ambientLightOverAltitude  altitude, with no day/night term at all
    //
    // Neither knows where any other body is. So a moon hanging over a lit
    // planet is lit exactly as brightly as one in interstellar space, and
    // nothing in the game has ever cast a shadow across a vessel.
    //
    // Radiance replaces the inputs, not the renderer. One model evaluates
    // the scene in radiometric terms -- irradiance from the star, the
    // reflected irradiance from every body in view, and who is standing in
    // whose shadow -- and adapters map that state onto the engine's knobs.
    // The model never names a knob; the adapters never do physics.
    //
    // 0.1 ships two adapters:
    //
    //   AMBIENT PROBE  planetshine, integrated over each body's visible
    //                  lit cap and projected into SH L2. This is the one
    //                  genuinely new light source in the game.
    //
    //   STAR LIGHT     real umbra geometry, replacing the 0.101 floor, so
    //                  a vessel in a planet's shadow is actually dark and
    //                  planetshine becomes the only illumination. Default
    //                  OFF -- it is the one change here that alters how
    //                  the game plays to look at.
    //
    // The safety property that makes this testable: with PlanetshineGain
    // at 0 and the star adapter off, the scene is bit-identical to stock,
    // because the probe is seeded from the stock probe. Everything is a
    // departure from a known-good baseline rather than a reconstruction.
    [BepInPlugin(Guid, "Radiance", "0.52.21")]
    public partial class RadiancePlugin : BaseUnityPlugin
    {
        public const string Guid = "owen.floo.radiance";
        private const string DynamicSkyGuid = "owen.floo.dynamic_sky";

        // --- config ---
        private ConfigEntry<bool> _enabled, _allowWithDynamicSky;
        private ConfigEntry<bool> _planetshine, _planetshineOnly, _flipDirections, _useColourTables;
        private ConfigEntry<float> _albedo, _gain, _skyGain, _penumbra;
        private ConfigEntry<int> _samples, _maxBodies;
        private ConfigEntry<bool> _pinAmbientIntensity, _applyEclipse, _skipProbeOnLegacy;
        private ConfigEntry<bool> _autoExposure, _neutraliseBlackLift;
        private ConfigEntry<float> _keyValue, _tauLight, _tauDark, _minGain, _maxGain, _evBias;
        private ConfigEntry<float> _vesselFill, _vesselAlbedo, _skyWeight;
        private readonly NorenStar _norenStar = new NorenStar();
        private ConfigEntry<bool> _driveStarIntensity, _inverseSquare, _driveDistantBodies, _enableHDR;
        private ConfigEntry<float> _maxFalloff, _distantTrim, _distantAmbient, _shineOnTerrain;
        private ConfigEntry<float> _nightSideNearKm, _nightSideFarKm;
        private ConfigEntry<float> _starIntensity;
        private ConfigEntry<bool> _preferMeasured, _bypassColourLut;
        private ConfigEntry<float> _highlightPriority;
        private ConfigEntry<bool> _tonemapOn, _bloomOn, _protectExternalHud, _removeAirRushCfg;
        private ConfigEntry<float> _bloomIntensityCfg, _thresholdCfg, _kneeCfg;
        private ConfigEntry<int> _bloomDownsampleCfg, _bloomBlurCfg;
        private ConfigEntry<float> _tonemapStrengthCfg, _tonemapWhiteCfg;
        private ConfigEntry<bool> _preExposeDistant, _preExposeAtmosphere;
        private ConfigEntry<bool> _preExposeSgtSky, _scaleAtmosphereESun;
        private ConfigEntry<bool> _preExposeFog, _atmosphereEveryFrame;
        private ConfigEntry<float> _atmosphereFloor;
        private ConfigEntry<string> _planetProperties;
        private ConfigEntry<bool> _preExposure, _skyboxPreExposure;
        private ConfigEntry<float> _skyboxContrastExp;
        private float? _liveSkyExp;
        private ConfigEntry<float> _renderReference;
        private ConfigEntry<int> _meterInterval, _meterResolution;
        private ConfigEntry<float> _meterSmoothing, _meterDeadband;
        private ConfigEntry<KeyboardShortcut> _soloKey;
        private ConfigEntry<bool> _showOverlay, _showSphere;
        private ConfigEntry<float> _sphereSize;
        private ConfigEntry<KeyboardShortcut> _dumpKey, _calibrateKey;
        private ConfigEntry<KeyboardShortcut> _brighterKey, _darkerKey, _resetExposureKey;
        private ConfigEntry<KeyboardShortcut> _toggleOverlayKey;
        private ConfigEntry<KeyboardShortcut> _probeNextKey, _probeModeKey;
        private ConfigEntry<float> _exposureStep, _exposureHoldRate;

        // --- state ---
        private static RadiancePlugin _instance;
        private GameBinding _binding;
        private readonly SceneModel _model = new SceneModel();
        private readonly ExposureModel _exposure = new ExposureModel();
        private PlanetLighting _planetLighting;
        private AtmosphereLighting _atmosphere;
        private SkyLighting _sky;
        private FogLighting _fog;
        private static Tonemapper _tonemap;
        private static Bloom _bloom;
        private static bool _bloomWanted, _bloomBypass;
        private static float _bloomIntensity, _threshold, _knee;
        private static int _bloomDownsample, _bloomBlur;
        private static bool _tonemapWanted;
        private static float _tonemapStrength = 1f, _tonemapWhite = 2f;
        private float _nextAtmoDiscover;
        private float _nextPlanetDiscover;
        private float _nextAtmoReport, _nextPlanetReport, _nextWindReport;

        private Harmony _harmony;

        // Grading is the exposure adapter: the game's own grader multiplies
        // the whole composited frame by (Brightness + 1), which is exactly
        // a gain stage, and it sits on the camera that renders last.
        private Type _graderType;
        private bool _graderPatched;
        private static bool _gradeLive;
        private static float _gradeBrightness, _gradeContrast;
        private static bool _pinContrast;
        private static AccessTools.FieldRef<object, float> _rBrightness, _rContrast, _rAmount;
        private static bool _bypassLut;

        private GameObject _probeSphere;
        private bool _solo;

        // Framebuffer metering. The chain runs inside the grader prefix,
        // where `source` is the composited frame before grading -- the
        // closest thing to "what the player is looking at" that any code
        // in this process can reach.
        private static RenderTexture _meterRT;
        private static float _measuredLuminance = -1f;
        private static float _measuredMax = -1f, _measuredP99 = -1f, _measuredOverOne;
        private static float _measuredClipped;
        private static RenderTextureFormat _sourceFormat;
        private static float _captureDaylight, _captureScale, _measuredScale = 1f;
        private static int _captureBody, _lastBody = int.MinValue;
        private static bool _captureGamma;
        private static readonly Action<AsyncGPUReadbackRequest> MeterCallback = OnMeterRead;
        private static int _sourceW, _sourceH;
        private static int _meterFrames;
        private static int _meterEvery = 4;
        private static int _meterSize = 64;
        private static bool _meterWanted, _meterPending, _meterUnsupported;
        private static readonly AdaptiveMeter _histogram = new AdaptiveMeter();
        private static float _histLight, _darkFraction;
        private static int _readErrors;
        private static int _lastMeterValid, _lastMeterTotal, _lastMeterNaN;
        private static int _skippedSecondaryMeters;
        private static string _lastSecondaryCamName = "<none>";
        private static int _lastSecondaryCamW, _lastSecondaryCamH;
        private readonly SkyAdaptation _nightVision = new SkyAdaptation();
        private float _starBoost=1f;
        private const float StockPeakIntensity = 1f;
        private const float PlanetDiscoverSeconds = 10f;
        private float SceneCeiling => Mathf.Max(.01f, _liveGainCap ?? _maxGain.Value);
        private static float[] _lumBuffer = new float[0];
        private GUIStyle _overlayStyle;
        private string _overlayText = "RADIANCE  waiting for the game's lighting sources...";
        private float _nextOverlayBuild;
        private string _conflictNote = "";

        private bool _armed, _driveAmbient = true, _starPatched;
        private bool _baselineCaptured;
        private SphericalHarmonicsL2 _baselineProbe;
        private Material _baselineSkybox;
        private float _trackSmoothed = -1f;
        private int _recaptures;
        private AmbientMode _stockAmbientMode;
        private float _stockAmbientIntensity = -1f;

        // Written by the star-light patch, applied by LateUpdate. Same
        // shape as the ambient hook in Dynamic Sky 0.8, and for the same
        // reason: the game writes on its own schedule, we scale every
        // frame, and the two must not be the same write.
        private static float _stockStarIntensity = -1f;

        // What the game's altitude curve WANTS ambient to be. In Custom
        // mode the engine stops deriving the probe from the skybox, so the
        // altitude variation would freeze at whatever it was when the
        // baseline was captured. Watching the writers keeps that variation
        // alive: the probe is the captured one, rescaled by how far the
        // game has moved its own number since.
        private static float _gameAmbientIntensity = -1f;
        private bool _ambientPatched;

        private Camera[] _cameraBuffer = new Camera[8];
        private Camera _cachedCamera;
        private int _cachedCameraFrame = -1;

        private void Awake()
        {
            _instance = this;
            _binding = new GameBinding(Logger);

            _enabled = Config.Bind("General", "Enabled", true, "Master switch.");
            _outpostGain = Config.Bind("Outposts", "Intensity", 1f, "Night point intensity, 0 disables, range 0 to 3.");
            LoadOutposts();
            _allowWithDynamicSky = Config.Bind("General", "AllowAlongsideDynamicSky", false,
                "Dynamic Sky scales RenderSettings.ambientIntensity on its own. Radiance " +
                "drives the ambient PROBE instead, and the two double up. Leave this false " +
                "and run one or the other; the ambient adapter disables itself if Dynamic " +
                "Sky is loaded.");

            _planetshine = Config.Bind("Planetshine", "Enabled", true,
                "Light reflected off nearby bodies, added to the ambient probe.");
            _albedo = Config.Bind("Planetshine", "Albedo", 0.3f,
                "Bond albedo of the reflecting body. 0.3 is Earth-like; 0.12 is Moon-like " +
                "rock; 0.7 would be an ice world. Per-body values come later -- " +
                "CelestialBodyProperties carries no albedo field, so this is one number " +
                "for every world until Radiance ships its own table.");
            _gain = Config.Bind("Planetshine", "Gain", 1f,
                "Scales the whole planetshine term. The model is radiometrically " +
                "self-consistent but the game's units are arbitrary, so this is the dial " +
                "that ties the two together. 1 is the physically scaled starting point; " +
                "0 makes the scene provably identical to stock, which is the baseline to " +
                "A/B against when judging whether a lit planet reads right.");
            _samples = Config.Bind("Planetshine", "Samples", 24,
                "Directions integrated over each body's visible cap. 24 is smooth enough " +
                "for a hemisphere-filling planet; below ~12 the terminator gets steppy.");
            _maxBodies = Config.Bind("Planetshine", "MaxBodies", 2,
                "How many bodies get integrated, largest apparent size first. Shadow is " +
                "still evaluated for every body regardless.");
            _useColourTables = Config.Bind("Planetshine", "UseGameColourTables", true,
                "Tint reflected light using game ground colors, with a cool atmospheric tint " +
                "for N31 in orbit. Disable for neutral reflected light.");
            _planetshineOnly = Config.Bind("Planetshine", "PlanetshineOnly", false,
                "DEBUG. Drop the stock sky ambient and show planetshine alone, so its " +
                "direction and colour can be checked against where the planet actually is.");
            _flipDirections = Config.Bind("Planetshine", "FlipProbeDirections", false,
                "DEBUG. Negate the SH sample directions. If planetshine lights the side " +
                "of the ship facing AWAY from the planet, set this and report it.");

            _skipProbeOnLegacy = Config.Bind("Ambient", "SkipProbeOnLegacyTerrain", true,
                "Keep stock ambient on Legacy terrain except while unified local N31 supplies its own sky irradiance. " +
                "Legacy terrain reads the same probe as the craft. PlanetForge uses separate terrain lighting.");

            _skyGain = Config.Bind("Ambient", "SkyGain", 1f,
                "Scales the stock sky ambient that planetshine is added to. 1 = untouched.");
            _removeAirRushCfg = Config.Bind("Visuals", "RemoveAirRushStreaks", true,
                "Hide the broad translucent radial air-rush streaks (windBall) during high-speed atmospheric flight while preserving trailing air particles, dust, vapour trails, haze, and engine exhaust.");
            _pinAmbientIntensity = Config.Bind("Ambient", "PinAmbientIntensity", true,
                "Hold ambientIntensity at 1 while driving a custom probe, so the game's " +
                "altitude curve cannot rescale the model's output. The probe carries all " +
                "the magnitude.");

            _applyEclipse = Config.Bind("StarLight", "ApplyEclipse", true,
                "Replace the stock 0.101 'moonlight' floor with real umbra geometry: the " +
                "star switches off when a body is between you and it. This is what makes " +
                "planetshine the only light source on a night side.");
            _penumbra = Config.Bind("StarLight", "PenumbraFraction", 0.02f,
                "Width of the shadow's soft edge, as a fraction of body radius. This is " +
                "the penumbra, and on a body with air it is also twilight -- it is what " +
                "stops the terminator being a hard line.");

            _autoExposure = Config.Bind("Exposure", "AutoExposure", true,
                "Drive the frame's gain from the model's predicted scene luminance, with " +
                "eye-adaptation dynamics. This is the real version of what Dynamic Sky " +
                "approximates: instead of three fudge terms deciding how dark the sky " +
                "should look, the model says how much light is actually arriving and the " +
                "exposure follows it.");
            _keyValue = Config.Bind("Exposure", "KeyValue", 0.334508f,
                "The scene luminance that maps to gain 1 at EVBias=0. Matches the " +
                "calibrated desktop baseline (equivalent to 109.0843 / 2^8.349188). Press " +
                "the calibrate key to re-anchor this view to gain 1.");
            _tauLight = Config.Bind("Exposure", "AdaptSecondsToLight", 0.4f,
                "Time constant when the scene gets BRIGHTER. Fast, like a real eye.");
            _tauDark = Config.Bind("Exposure", "AdaptSecondsToDark", 8f,
                "Time constant when the scene gets DARKER. Slow, like a real eye -- real " +
                "rod adaptation is twenty minutes, so this is a game-feel number and " +
                "should stay one. Long values are dramatic entering a planet's shadow and " +
                "punishing if you need the instruments.");
            _minGain = Config.Bind("Exposure", "MinGain", 0.000001f,
                "Floor on the gain, i.e. how far down the exposure can stop. 0.0001 is " +
                "about -13 stops. The old default of 0.08 was barely three and a half " +
                "stops, which is why a scene 200x too bright stayed blown out: the " +
                "exposure had already hit the bottom of its travel. With PreExposure on " +
                "this floor is what bounds the range the system can carry, so it should be " +
                "small.");
            _maxGain = Config.Bind("Exposure", "MaxGain", 1f,
                "Ceiling on the gain. 1 means adaptation only ever DARKENS relative to " +
                "stock, which is the right anchor for LDR content: the game's frame is " +
                "already exposed for daylight, so there is nothing above 1 to recover and " +
                "brightening only amplifies quantisation. Raise it if you want the dark " +
                "side lifted beyond how the game ships.");
            _evBias = Config.Bind("Exposure", "EVBias", 0f,
                "Manual exposure compensation in stops, added after adaptation.");
            _vesselFill = Config.Bind("Exposure", "VesselFrameFill", 0.15f,
                "How much of the frame your own sunlit hull covers. It is why you do not " +
                "dark-adapt while flying in daylight, and there is no cheap way to measure " +
                "it, so it is a number. ~0.3 in cockpit view, ~0.05 chase.");
            _vesselAlbedo = Config.Bind("Exposure", "VesselAlbedo", 0.4f,
                "Reflectance of your own hull, for the term above.");
            _skyWeight = Config.Bind("Exposure", "SkyWeight", 1f,
                "How much the ambient environment (planetshine included) counts toward " +
                "the metered luminance.");
            _neutraliseBlackLift = Config.Bind("Exposure", "NeutraliseBlackLift", true,
                "Pin the grader's Contrast to 0. Stock ships -0.07, which lifts black to " +
                "about 0x0a -- with that in place no amount of exposure work will give " +
                "you a black sky, because black is not black.");

            _driveStarIntensity = Config.Bind("StarLight", "DriveIntensity", true,
                "Take ownership of the star light's intensity instead of scaling what the " +
                "game's curve produces. Raise StarIntensity until the terrain reads like " +
                "daylight, and let auto-exposure hold the image.");
            _starIntensity = Config.Bind("StarLight", "StarIntensity", 200f,
                "Physical star light intensity at N31 reference distance.");
            _maxFalloff = Config.Bind("StarLight", "MaxFalloffRatio", 16f,
                "Hard limit on how far the inverse square may push a body either way. A " +
                "real system spans maybe 10x between inner and outer worlds; anything " +
                "wildly beyond that is a units bug, and this stops it becoming a wall of " +
                "white before you can read the diagnostics.");
            _preExposeAtmosphere = Config.Bind("Exposure", "PreExposeAtmosphere", true,
                "Drive the atmosphere's own m_hdrExposure with the same gain as everything " +
                "else. The O'Neill scattering shader ends in 1 - exp(-exposure * light), " +
                "which saturates at white INSIDE the pass -- so a bright sky over a bright " +
                "surface loses its detail before any render target is involved, and no " +
                "amount of camera HDR or post-exposure brings it back. Lowering the " +
                "shader's own exposure puts the same scattered light further down the " +
                "curve, where the gradient still exists.");
            _preExposeFog = Config.Bind("Exposure", "PreExposeFog", false,
                "Scale RenderSettings.fogColor with the exposure. Fog is scattered daylight " +
                "painted over distant and shaded geometry, so an unexposed one is a light " +
                "source that survives the star being switched off, appears where nothing is " +
                "lit, and only exists on worlds with an atmosphere. Turn it off to see the " +
                "difference; the haze will go back to sitting at its shipped brightness no " +
                "matter how dark the scene is.");

            _scaleAtmosphereESun = Config.Bind("Exposure", "ScaleAtmosphereIrradiance", true,
                "Feed the star's actual irradiance into the atmosphere's m_ESun, the way it " +
                "is fed into every other lit thing. Without this the atmosphere scatters at " +
                "its stock strength while the ground is lit by the driven star, so stopping " +
                "down to expose the ground takes the sky to black with it. The shader's " +
                "output depends on m_ESun times m_hdrExposure, so scaling the input here " +
                "and the exposure there keeps the sky and the ground in the same relation " +
                "at any exposure.");

            _atmosphereEveryFrame = Config.Bind("Exposure", "AtmosphereUpdateEveryFrame", true,
                "Zero the atmosphere component's own refresh timer so it copies its values " +
                "into the shader every frame. It ships at 0.1s, which is fine for values " +
                "that change slowly and wrong for an exposure that moves continuously -- " +
                "the terrain updates smoothly while the sky arrives in ten steps a second, " +
                "and the mismatch reads as the sky flickering against ground that is not. " +
                "Costs about twenty material writes a frame.");

            _atmosphereFloor = Config.Bind("Exposure", "AtmosphereExposureFloor", 0.00001f,
                "Lower limit for the above. This used to default to 0.002, which against a " +
                "stock m_hdrExposure of 0.8 binds about nine stops down -- so the sky " +
                "stopped darkening there while every number on the overlay kept moving. A " +
                "floor that is reached in normal use is not a safety net, it is a ceiling.");

            _preExposeDistant = Config.Bind("StarLight", "PreExposeDistantBodies", true,
                "Apply the exposure to the planet materials as well as to the star light. " +
                "Turn it OFF to test whether those materials are ALSO being lit by the " +
                "Unity light: if they are, both are being scaled and the planets receive " +
                "the exposure twice, which shows up as colour saturating toward white as " +
                "the number rises.");
            _planetProperties = Config.Bind("StarLight", "PlanetProperties", "",
                "Comma-separated shader property names to drive on planet materials, e.g. " +
                "'_LocalStarIntensity'. Empty means match by pattern, which is a guess. " +
                "Press the dump key to list every property currently being driven with its " +
                "stock and live value, then pin the right one here.");
            _shineOnTerrain = Config.Bind("Planetshine", "TerrainResponse", 1f,
                "How much planetshine reaches terrain that cannot read the ambient probe. " +
                "Near-field detail meshes use standard shaders and pick the probe up like " +
                "the craft does; the procedural terrain past them does not, so on a night " +
                "side lit by a planet overhead the ground fell dark exactly where one " +
                "renderer handed over to the other. This feeds the same irradiance into " +
                "the terrain's own ambient input. 0 restores the old behaviour.");

            _distantAmbient = Config.Bind("StarLight", "DistantNightSideScale", 0.008f,
                "How bright a distant body's UNLIT hemisphere is, as a fraction of its day " +
                "side. The stock value was authored to keep night sides visible in a game " +
                "with no exposure system, so with one it reads far too bright -- a properly " +
                "exposed planet whose night half refuses to fall into the sky behind it. " +
                "Earthshine on our own Moon is around 0.01 of daylight; 0.008 keeps a hint " +
                "of the limb without pretending the dark side is lit. Raise it if night " +
                "sides vanish entirely.");
            _nightSideNearKm = Config.Bind("StarLight", "NightSideFullBrightBelowKm", 30f,
                "Below this altitude the world you are at keeps its stock night-side " +
                "brightness. That value is what makes terrain readable when you are " +
                "standing on the dark side, and crushing it is precisely how Black Sky made " +
                "its nights unflyable.");
            _nightSideFarKm = Config.Bind("StarLight", "NightSideFullyDimmedAboveKm", 400f,
                "Above this altitude the world you are at is dimmed past its terminator " +
                "like any other body. In between, the two blend. Being 'the active body' " +
                "is not the same as being underfoot -- at 5000 km you are looking at a " +
                "planet, and it should fall into the sky behind it like every other one.");
            _distantTrim = Config.Bind("StarLight", "DistantBodyScale", 1f,
                "Trim for distant bodies only, relative to the star light driving nearby " +
                "geometry. The planet shaders take their intensity in their own units, and " +
                "there is no guarantee those match the Unity light's. If near objects look " +
                "right while planets are too hot, this is the knob.");
            _inverseSquare = Config.Bind("StarLight", "InverseSquareFalloff", true,
                "Fall the intensity off as 1/d^2 from the star, using NOREN_STAR's actual " +
                "position. The game models no falloff at all: every body is lit identically " +
                "regardless of how far out it orbits.");

            _norenStar.Bind(Config);
            BindSolar();
            _driveDistantBodies = Config.Bind("StarLight", "DriveDistantBodies", true,
                "Distant planets are not lit by the Unity light at all -- the game pushes " +
                "CelestialBodyProperties.solidPlanetStarLightIntensity into their materials, " +
                "at a flat 0.9 for every body regardless of orbit. This drives that " +
                "quantity from the same model, per body, from each body's own distance to " +
                "the star. It is why StarIntensity alone changed the terrain under you and " +
                "left the planet in your window untouched.");

            _preExposure = Config.Bind("Exposure", "PreExposure", true,
                "Apply the exposure to the LIGHTS instead of to the finished frame. This " +
                "is the difference between a system that can carry astronomical dynamic " +
                "range and one that cannot.\n\n" +
                "Exposing afterwards multiplies a frame that was already clipped: a sunlit " +
                "surface driven to 200x renders as flat white, and white times any gain is " +
                "grey. Exposing beforehand scales the star light, the planet materials, the " +
                "ambient probe and the skybox by the gain BEFORE anything is drawn, so the " +
                "rendered values land inside [0,1] no matter what the physical numbers are. " +
                "A million to one range then costs nothing, because the renderer never sees " +
                "the range -- only the slice of it the current adaptation has selected.\n\n" +
                "With this on, StarIntensity stops being a brightness knob and becomes a " +
                "physical scale: raising it makes everything driven by it brighter TOGETHER, " +
                "which adaptation then cancels out. Absolute scale is invisible under " +
                "adaptation, exactly as it is to your eye. What you see is the ratios -- lit " +
                "against unlit, planetshine against starlight, sky against surface.");
            _renderReference = Config.Bind("Exposure", "RenderReference", 1f,
                "Where a fully lit, correctly exposed surface lands in the frame. 1.0 puts " +
                "it at white. Lower it if highlights still clip.");
            _preExposeSgtSky = Config.Bind("Exposure", "PreExposeSgtSky", true,
                "Drive the Space Graphics Toolkit sky layer as well as the skybox material. " +
                "The sun manager writes a brightness and an exposure into that layer every " +
                "frame from its own curves, so anything written to the skybox material is " +
                "irrelevant to whatever this one draws. If the stars will not go out no " +
                "matter how far the exposure stops down, this is why.");

            _skyboxPreExposure = Config.Bind("Exposure", "PreExposeSkybox", true,
                "Scale the skybox's _Exposure by the same gain. Without it the starfield " +
                "stays at full brightness while everything else stops down, and daylight " +
                "never gets a black sky.");
            _skyboxContrastExp = Config.Bind("Exposure", "SkyboxContrastExponent", 3f,
                "Maps Radiance's compressed exposure gain to the true physical luminance gap " +
                "between daylight/zenith scattering and the Milky Way (1.0=linear, 3.0=~10^-6 at " +
                "scale=0.01 so the skybox vanishes behind thin Telios daylight while remaining " +
                "1.0x at night scale=1.0).");

            _enableHDR = Config.Bind("Exposure", "EnableHDR", true,
                "Desktop D3D11 floating scene stack and highlight compression before grading. Left Ctrl+F8 toggles for this session.");

            _useBruneton = Config.Bind("Bruneton", "N31Orbit", true,
                "Experimental N31 orbital atmosphere with desktop HDR. Left Ctrl+B toggles for this session.");
            _continuousAir = Config.Bind("Bruneton", "ContinuousN31", true,
                "Use the N31 scattering tables through descent, including terrain and the surface sky. Disable for the original orbital handoff.");
            _physicalAir = Config.Bind("Bruneton", "UnifiedN31", true,
                "Experimental unified radiance path with ContinuousN31. Left Ctrl+Shift+B compares with 0.42.5 for this session.");
            _globeGlint = Config.Bind("Bruneton", "N31GlobeSpecular", 0f,
                "Fraction of stock specular color on the unified N31 globe. 0 disables the highlight (default: avoids SolidPlanetGamma_III's unclamped back-side Phong glare bleeding onto the night side).");
            _teliosGlobeGlint = Config.Bind("Bruneton", "TeliosGlobeSpecular", 0f,
                "Fraction of stock specular color on the Telios globe. 0 disables SolidPlanetGamma_III's unclamped back-side Phong glare on the night side.");
            BindTeliosConfig();
            BindAshirConfig();
            BindVrHdrConfig();
            _airGain = Config.Bind("Bruneton", "ScatteringGain", 1f,
                "Scale scattered sunlight only (0 to 8). Atmospheric transmission stays independent of exposure.");
            _bloomOn = Config.Bind("Bloom", "Bloom", true,
                "Add a soft glow to graded highlights with D3D11. Requires Radiance auto-exposure.");
            _protectExternalHud = Config.Bind("Bloom", "ProtectExternalHUD", true,
                "Render the third-person HUD (including 3D Orbit Draw lines) on a dedicated post-grader camera so it skips both bloom and white balance.");
            _bloomIntensityCfg = Config.Bind("Bloom", "Intensity", 0.55f,
                "Strength of the glow from 0 to 1.");
            _thresholdCfg = Config.Bind("Bloom", "Threshold", 0.72f,
                "Highlight luminance from 0 to 1. Raise to restrict the glow to brighter details.");
            _kneeCfg = Config.Bind("Bloom", "SoftKnee", 0.18f,
                "Gradual transition around the threshold from 0 to 1.");
            _bloomDownsampleCfg = Config.Bind("Bloom", "Downsample", 1,
                "Start at half resolution (1) or quarter resolution (2) for lower GPU cost.");
            _bloomBlurCfg = Config.Bind("Bloom", "BlurPasses", 6,
                "Number of blur levels from 3 to 6. Higher values spread light farther.");

            _tonemapOn = Config.Bind("Exposure", "Tonemap", true,
                "Shape the exposed frame with a filmic curve instead of leaving it linear. " +
                "A straight exposure is a line with a corner at white: highlights approach " +
                "it and then stop dead. A filmic curve has a shoulder, so the top few stops " +
                "compress smoothly and keep their colour, and a toe, so shadows fall off " +
                "instead of crushing. It is baked into the grader's own lookup table, so it " +
                "costs no shader and no extra pass -- but that table is only 16 cubed, and " +
                "gentle gradients may band. Turn it off if they do.");
            _tonemapStrengthCfg = Config.Bind("Exposure", "TonemapStrength", 1f,
                "Blend between the linear response (0) and the full curve (1).");
            _tonemapWhiteCfg = Config.Bind("Exposure", "TonemapWhitePoint", 2f,
                "How much of the curve's shoulder is used. Higher puts more compression " +
                "into the highlights and more contrast into the midtones; 1 is nearly " +
                "linear.");

            _bypassColourLut = Config.Bind("Exposure", "BypassColourLUT", true,
                "Hold the grader's LUT blend at 0. The grader ALWAYS runs a 3D lookup -- it " +
                "builds a neutral one if the game supplies none -- and a LUT lookup clamps " +
                "its input to [0,1] with a Clamp wrap mode. So everything above 1.0 is " +
                "flattened inside the grader before the exposure gain multiplies it, which " +
                "makes HDR targets pointless on their own. Zeroing the blend takes the " +
                "clamp out of the path. It also removes whatever look the stock LUT was " +
                "applying, so turn it off if the colour goes somewhere you dislike.");

            _preferMeasured = Config.Bind("Exposure", "PreferMeasuredLuminance", true,
                "Meter the real framebuffer instead of the model's prediction. ON by " +
                "default now, because the model cannot see inside the planet shaders: it " +
                "predicts a Lambertian sphere, those shaders do something else, and the " +
                "gap between the two is exactly why planets blow out while nearby geometry " +
                "looks right. The frame knows what was actually drawn. Under PreExposure " +
                "the reading is divided by the exposure already applied, so the loop " +
                "measures the SCENE rather than its own output.");
            _highlightPriority = Config.Bind("Exposure", "HighlightPriority", 0.5f,
                "Blend the center-weighted mean with the bright 97.5 to 99.75 percentile band. Range 0 to 1.");
            _meterResolution = Config.Bind("Exposure", "MeterResolution", 64,
                "Edge length the frame is downsampled to before readback. 4 would give a " +
                "mean and nothing else; 64 keeps enough pixels to report the MAXIMUM and " +
                "the fraction above 1.0, which is the number that says whether there is " +
                "any highlight detail in the frame for exposure to recover.");
            _meterSmoothing = Config.Bind("Exposure", "MeterSmoothingSeconds", 0.5f,
                "Damping on the framebuffer reading before it reaches adaptation. Metering " +
                "the frame while the exposure drives what is in the frame is a control " +
                "loop, and the readback is several frames old -- delay plus gain is how a " +
                "loop oscillates. Raise this if the picture pulses at about a second; lower " +
                "it if the exposure feels sluggish to a change of scene.");
            _meterDeadband = Config.Bind("Exposure", "MeterDeadband", 0.02f,
                "Fractional change in the reading below which nothing moves. A reading that " +
                "has barely shifted is noise, and chasing it is what makes lighting buzz.");

            _meterInterval = Config.Bind("Exposure", "MeterEveryNFrames", 4,
                "How often the framebuffer is sampled. Adaptation runs on time constants " +
                "of a second and up, so there is no reason to read every frame.");

            _probeNextKey = Config.Bind("Diagnostics", "ProbeNextChannelKey",
                new KeyboardShortcut(KeyCode.F3, KeyCode.LeftShift),
                "Step through the lighting channels one at a time: star light, ambient " +
                "probe, terrain starlight, terrain night side, fog, atmosphere, SGT sky, " +
                "skybox, and every other Light in the scene. Combined with the mode key " +
                "this attributes any stray illumination in seconds instead of a build.");
            _probeModeKey = Config.Bind("Diagnostics", "ProbeModeKey",
                new KeyboardShortcut(KeyCode.F4, KeyCode.LeftShift),
                "Cycle the probe between off, MUTE (switch the selected channel off and " +
                "leave the rest) and SOLO (switch everything off except the selected one).");

            _soloKey = Config.Bind("Diagnostics", "SoloPlanetshineKey",
                new KeyboardShortcut(KeyCode.F11, KeyCode.LeftShift),
                "Toggle the star light off entirely. Whatever is still lighting the scene " +
                "is planetshine, which makes it an A/B test rather than a judgement call.");

            _toggleOverlayKey = Config.Bind("Diagnostics", "ToggleOverlayKey",
                new KeyboardShortcut(KeyCode.F8),
                "Show or hide the on-screen readout. F1/F2 adjust exposure, Shift+F11 " +
                "solos planetshine, Shift+F12 calibrates and Ctrl+F11 dumps -- and Dynamic Sky, if it " +
                "is ever run alongside, owns F10.");

            _showOverlay = Config.Bind("Diagnostics", "ShowOverlay", false,
                "On-screen readout of the model: what it thinks is in view, what it is " +
                "metering, and what the exposure is doing.");
            _showSphere = Config.Bind("Diagnostics", "ShowProbeSphere", false,
                "Put a matte white sphere in front of the camera. It is a light meter you " +
                "can see: it is lit by nothing but the ambient probe and the star, so if " +
                "planetshine is working the sphere's shaded side glows with the planet's " +
                "colour, and if it is not, the sphere tells you that too.");
            _sphereSize = Config.Bind("Diagnostics", "ProbeSphereSize", 0.25f,
                "Diameter of that sphere, in metres.");

            _brighterKey = Config.Bind("Exposure", "BrighterKey",
                new KeyboardShortcut(KeyCode.F1),
                "Open up the exposure by hand. Tap for one step; hold to run continuously. " +
                "This is exposure COMPENSATION -- it biases the automatic exposure rather " +
                "than replacing it, so adaptation keeps working and your correction rides " +
                "on top of it, exactly like the dial on a camera.");
            _darkerKey = Config.Bind("Exposure", "DarkerKey",
                new KeyboardShortcut(KeyCode.F2),
                "Stop the exposure down by hand. Tap for one step; hold to run continuously.");
            _resetExposureKey = Config.Bind("Exposure", "ResetCompensationKey",
                new KeyboardShortcut(KeyCode.None),
                "Return the manual compensation to zero. Unbound by default.");
            _exposureStep = Config.Bind("Exposure", "CompensationStepStops", 0.25f,
                "Stops per tap. A quarter stop is a fine trim; a full stop is a doubling.");
            _exposureHoldRate = Config.Bind("Exposure", "CompensationHoldStopsPerSecond", 2f,
                "Stops per second while a key is held, after a short delay.");

            _calibrateKey = Config.Bind("Diagnostics", "CalibrateKey",
                new KeyboardShortcut(KeyCode.F12, KeyCode.LeftShift),
                "Set KeyValue to the scene luminance in view right now, making this scene " +
                "the reference the exposure holds at gain 1.");
            _dumpKey = Config.Bind("Diagnostics", "DumpKey", new KeyboardShortcut(KeyCode.F11, KeyCode.LeftControl),
                "Dump the model: per-body irradiance, eclipse, and a light-meter read of " +
                "the probe. Ctrl+F11 avoids the dev panel and VR camera diagnostics.");

            MigrateLimits();

            if (!_enabled.Value)
            {
                Logger.LogInfo("Radiance disabled via config.");
                return;
            }

            if (Chainloader.PluginInfos.ContainsKey(DynamicSkyGuid) && !_allowWithDynamicSky.Value)
            {
                _driveAmbient = false;
                _conflictNote = " (Dynamic Sky is loaded)";
                Logger.LogWarning("Dynamic Sky is loaded. It scales ambientIntensity and " +
                                  "patches the same grader Radiance drives, so BOTH the " +
                                  "ambient and exposure adapters are OFF -- two prefixes " +
                                  "writing the same field is a coin toss, not a blend. " +
                                  "Disable Dynamic Sky, or set AllowAlongsideDynamicSky.");
            }

            _vrBias = Config.Bind("Exposure", "CockpitVREVBias", _evBias.Value,
                "Independent cockpit VR exposure bias in stops. F1 brightens and F2 darkens while flying in VR.");
            _bias = _evBias.Value;
            Logger.LogInfo($"Radiance {Info.Metadata.Version} loading. {_brighterKey.Value}/{_darkerKey.Value} " +
                           $"adjust exposure, {_toggleOverlayKey.Value} toggles the overlay, " +
                           $"{_dumpKey.Value} dumps the model.");
#if SCREENSHOT_BUILD
            Logger.LogInfo("Screenshot build. Left Alt+V switches stock graphics and Radiance.");
#endif
            StartCoroutine(BringUp());
            StartCoroutine(ApplyTeliosFixRoutine());
            StartCoroutine(ApplyAshirFixRoutine());
        }

        private IEnumerator BringUp()
        {
            _binding.ResolveTypes();
            _planetLighting = new PlanetLighting(Logger);
            _atmosphere = new AtmosphereLighting(Logger);
            _sky = new SkyLighting(Logger);
            _fog = new FogLighting(Logger);
            _tonemap = new Tonemapper(Logger);
            _bloom = new Bloom(Logger, Info.Location);
            yield return null;

            if (Chainloader.PluginInfos.TryGetValue("soymonster.flightofnova.cockpitvr", out var vrInfo)
                && vrInfo.Instance != null)
            {
                _vrPlugin=vrInfo.Instance;
                _moonEyes=AccessTools.Field(_vrPlugin.GetType(),"eyes")?.GetValue(_vrPlugin) as RenderTexture[];
                _vrRunning=AccessTools.Field(_vrPlugin.GetType(),"running");
                _readVrRunning=GameBinding.Fast<bool>(_vrRunning);
                var getter = vrInfo.Instance.GetType().GetProperty("HeadsetCamera",
                    BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
                if (getter != null && getter.ReturnType == typeof(Camera))
                    _headsetCamera = (Func<Camera>)Delegate.CreateDelegate(typeof(Func<Camera>), getter);
            }
            SetUpPatches();
            InstallEyeBridge();

            for (int attempt = 0; attempt < 640; attempt++)
            {
                if (_binding.ResolveInstances())
                {
                    CaptureBaseline();
                    _armed = true;
                    Logger.LogInfo("Radiance armed. Planetshine gain " +
                                   $"{_gain.Value:F2}, ambient adapter " +
                                   (_driveAmbient ? "on." : "OFF (conflict)."));
                    LogEffectiveLimits();

                    yield break;
                }
                yield return new WaitForSecondsRealtime(attempt < 40 ? 0.05f : 0.5f);
            }

            Logger.LogWarning("Game lighting sources never went live; Radiance stays idle.");
        }

        // The stock probe IS the baseline. Reading it while the mode is
        // still Skybox gives the skybox convolved to SH exactly as the game
        // has been using it, so planetshine is added to a known-good value
        // rather than to a reconstruction of one. It also means gain 0 is
        // provably identical to stock, which is the property that makes
        // everything else here safe to test.
        private void CaptureBaseline()
        {
            if (_baselineCaptured) return;

            _stockAmbientMode = RenderSettings.ambientMode;
            _stockAmbientIntensity = RenderSettings.ambientIntensity;
            _baselineProbe = RenderSettings.ambientProbe;
            _baselineSkybox = RenderSettings.skybox;
            _baselineCaptured = true;

            Logger.LogInfo($"Ambient baseline: mode={_stockAmbientMode} " +
                           $"intensity={_stockAmbientIntensity:F3}");
            LogProbe("  stock probe", _baselineProbe);
        }

        // ---------------------------------------------------------------
        // Patches
        // ---------------------------------------------------------------
        // Ambient needs none. Nothing in the game writes ambientMode or
        // ambientProbe, so switching to Custom takes the quantity away
        // from the altitude curve outright -- the intensity writers are
        // left alone and simply stop mattering, with a per-frame pin as
        // the belt to that braces.
        //
        // The star light is the opposite case: three methods on the sun
        // manager write Light.intensity from the elevation curve, and they
        // have to be seen for the eclipse term to survive contact with
        // them.
        private void SetUpPatches()
        {
            bool wantAmbient = _driveAmbient && _planetshine.Value;
            bool wantStar = _applyEclipse.Value || _driveStarIntensity.Value
                            || (_preExposure.Value && _autoExposure.Value);
            if (!wantAmbient && !wantStar) return;

            try
            {
                _harmony = new Harmony(Guid);
            }
            catch (Exception e)
            {
                Logger.LogWarning($"Harmony unavailable ({e.GetType().Name}: {e.Message}); " +
                                  "adapters fall back to frozen ambient and no eclipse.");
                return;
            }

            if (wantAmbient) PatchAmbientWriters();
            if (_preExposeFog.Value && _fog != null) _fog.Patch(_harmony, _binding);
            if (wantStar) PatchStarWriters();
            if (_driveAmbient && _autoExposure.Value) PatchGrader();
        }

        // The grader reads its own fields in OnRenderImage and pushes them
        // into the material every frame, so writing them from outside on a
        // timer is a race. A prefix writes them in the instant before it
        // looks -- last-writer-wins by construction, every instance, every
        // camera rig, with no scanning and no enforcement loop.
        private void PatchGrader()
        {
            _graderType = _binding.ResolveComponent("colour grader",
                "LookupTexture", "Amount", "TintColor", "Hue", "Saturation",
                "Brightness", "Contrast", "Sharpness");
            if (_graderType == null) return;

            var flags = BindingFlags.Public | BindingFlags.Instance;
            _rBrightness = GameBinding.Fast<float>(_graderType.GetField("Brightness", flags));
            _rContrast = GameBinding.Fast<float>(_graderType.GetField("Contrast", flags));
            _rAmount = GameBinding.Fast<float>(_graderType.GetField("Amount", flags));

            // What the grader ships with decides how much of this matters.
            UnityEngine.Object live = GameBinding.FindLive(_graderType);
            if (live != null)
            {
                FieldInfo fLut = _graderType.GetField("LookupTexture", flags);
                object lut = fLut != null ? fLut.GetValue(live) : null;
                Logger.LogInfo($"Grader stock state: Brightness=" +
                               $"{(_rBrightness != null ? _rBrightness(live) : -1f):F3} " +
                               $"Contrast={(_rContrast != null ? _rContrast(live) : -1f):F3} " +
                               $"Amount={(_rAmount != null ? _rAmount(live) : -1f):F3} " +
                               $"LookupTexture={(lut != null ? "set" : "none (neutral LUT built)")}");
            }
            if (_rBrightness == null)
            {
                Logger.LogWarning("Grader Brightness is not accessible; exposure cannot drive.");
                return;
            }

            MethodInfo target = AccessTools.Method(_graderType, "OnRenderImage",
                new[] { typeof(RenderTexture), typeof(RenderTexture) });
            if (target == null)
            {
                Logger.LogWarning($"'{_graderType.Name}.OnRenderImage' not found; exposure " +
                                  "cannot drive.");
                return;
            }

            try
            {
#if SCREENSHOT_BUILD
                _harmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(RadiancePlugin), nameof(PhotoGradePrefix)),
                    postfix: new HarmonyMethod(typeof(RadiancePlugin), nameof(PhotoGradePostfix)));
#else
                _harmony.Patch(target,
                    prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(RadiancePlugin), nameof(GraderPrefix))),
                    postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(RadiancePlugin), nameof(GraderPostfix))));
#endif
                _graderPatched = true;
                Logger.LogInfo($"Exposure drives '{_graderType.Name}' gain each frame.");
            }
            catch (Exception e)
            {
                Logger.LogWarning($"Could not patch the grader ({e.GetType().Name}: " +
                                  $"{e.Message}); exposure cannot drive.");
            }
        }

        // Hot: once per grading camera per frame. Two field stores, plus
        // -- every few frames, and only if asked -- a downsample of the
        // frame for metering. `source` here is the composited image before
        // grading, which is the honest thing to meter.
        private static void GraderPrefix(object __instance, ref RenderTexture __0, ref RenderTexture __1, out Bloom.Pass __state)
        {
            __state = default;
            if (!_gradeLive || __instance == null) return;

            if (_rBrightness != null) _rBrightness(__instance) = _gradeBrightness;
            if (_pinContrast && _rContrast != null) _rContrast(__instance) = _gradeContrast;
            if (_tonemapWanted && _tonemap != null)
            {
                _tonemap.Install(__instance, _tonemapStrength, _tonemapWhite);

                // The curve IS the lookup table now, so the blend has to be
                // on -- this is the one case where bypassing it is wrong.
                if (_tonemap.Ready && _rAmount != null) _rAmount(__instance) = 1f;
            }
            else if (_bypassLut && _rAmount != null)
            {
                _rAmount(__instance) = 0f;
            }
            if (_desktop != null && _desktop.IsScene(__instance))
            {
                if (_desktop._vrActiveEye == 0 && !_desktop._vrDiagDone)
                    _desktop.Logger.LogInfo($"VR DIAG GraderPrefix IsScene=True src={__0?.name}({__0?.width}x{__0?.height}/{__0?.format}) dst={__1?.name}({__1?.width}x{__1?.height}/{__1?.format}) solar={(_desktop.SolarFrame()!=null)}");
                _desktop.Sample(__0,"grader input");
                // Adapt uniformly across any sunlit world (including airless Ashir),
                // fading smoothly to neutral D65 across twilight/night so stars and
                // airglow keep their natural colors.
                float wbWeight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.08f, 0.15f, _desktop._model.SunUp));
                _bloom.WhiteBalance(_desktop._norenStar.WhiteBalanceGain(wbWeight));
                __state=_bloom.PrepareScene(ref __0,__1,_bloomWanted ? _bloomIntensity : 0f,
                    _threshold,_knee,_bloomDownsample,_bloomBlur,_desktop.SolarFrame());
                _desktop.ReportEyeGrade(__state.original ?? __0, __state.original != null);
                if (__state.original != null) _desktop._hdrSubmittedFrame = Time.frameCount;
                _desktop.Sample(__0,"shoulder output");
                return;
            }
            if (_bloomWanted && _bloom != null) __state = _bloom.Begin(__0, ref __1);
        }

        // Metering happens AFTER the grader has drawn, not before it.
        // Running a blit chain inside OnRenderImage ahead of the effect's own
        // blit means reassigning render targets in the middle of someone
        // else's pass -- and the symptom of that is a subtle wobble with the
        // period of the metering interval, which is exactly what a few-frame
        // flicker looks like. The source texture is still valid here.
        private static void GraderPostfix(object __instance, RenderTexture __0, Bloom.Pass __state)
        {
            if (_desktop != null && __state.original != null) _desktop.CaptureGrade(__state);
            bool mainFrame = _desktop == null || __state.original != null;
            try
            {
                if (_meterWanted)
                {
                    if (mainFrame) Meter(__state.original ?? __0);
                    else
                    {
                        _skippedSecondaryMeters++;
                        var comp = __instance as Component;
                        if (comp != null && comp.gameObject != null)
                        {
                            string n = comp.gameObject.name;
                            if (n != _lastSecondaryCamName) _lastSecondaryCamName = n;
                        }
                        if (__0 != null) { _lastSecondaryCamW = __0.width; _lastSecondaryCamH = __0.height; }
                    }
                }
            }
            finally
            {
                if (__state.slot != null && __state.original == null)
                    _bloom.Finish(__state, _bloomIntensity, _threshold, _knee, _bloomDownsample, _bloomBlur);
            }
        }

        // Halve until tiny, then read back asynchronously. Halving is what
        // makes this an average rather than a sample: a bilinear blit that
        // shrinks by two reads every texel it skips, and one that shrinks
        // by more does not.
        private static void Meter(RenderTexture source)
        {
            if (source == null || _meterUnsupported || _meterPending) return;
            if (++_meterFrames < Mathf.Max(1, _meterEvery)) return;
            _meterFrames = 0;

            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                _meterUnsupported = true;
                return;
            }

            // What the effect chain actually handed us. If this says ARGB32
            // then the HDR target never reached the grader and nothing above
            // 1.0 exists to recover, whatever the camera flags say.
            _sourceFormat = source.format;
            _sourceW = source.width;
            _sourceH = source.height;

            int size = Mathf.Clamp(_meterSize, 4, 256);

            if (_meterRT != null && _meterRT.width != size)
            {
                _meterRT.Release();
                UnityEngine.Object.Destroy(_meterRT);
                _meterRT = null;
            }

            if (_meterRT == null)
            {
                _meterRT = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat)
                {
                    name = "RadianceMeter",
                    filterMode = FilterMode.Bilinear
                };
                if (!_meterRT.Create())
                {
                    _meterUnsupported = true;
                    _instance.Logger.LogWarning("Meter target unavailable. Using scene prediction.");
                    return;
                }
            }

            var active = RenderTexture.active;
            RenderTexture owned = null;
            try
            {
                var current = source;
                // Keep the final step within 2:1 on each axis. A larger
                // reduction skips pixels and makes small highlights shimmer.
                while (current.width > size * 2 || current.height > size * 2)
                {
                    int w = Mathf.Max(size, (current.width + 1) / 2);
                    int h = Mathf.Max(size, (current.height + 1) / 2);
                    var next = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
                    try
                    {
                        next.filterMode = FilterMode.Bilinear;
                        Graphics.Blit(current, next);
                    }
                    catch
                    {
                        RenderTexture.ReleaseTemporary(next);
                        throw;
                    }
                    if (owned != null) RenderTexture.ReleaseTemporary(owned);
                    owned = current = next;
                }
                Graphics.Blit(current, _meterRT);
                _captureScale = _instance._renderScale;
                _captureDaylight = _instance._skyProbeFrame == Time.frameCount
                    ? _instance._meterDaylight * _instance._dayMeter : 0f;
                _captureBody = _lastBody;
                _capturedView = _viewGeneration;
                _captureGamma = QualitySettings.activeColorSpace == ColorSpace.Gamma;
                _meterPending = true;
                AsyncGPUReadback.Request(_meterRT, 0, TextureFormat.RGBAFloat, MeterCallback);
            }
            catch (Exception e)
            {
                _meterPending = false;
                _meterUnsupported = true;
                _measuredLuminance = -1f;
                _instance.Logger.LogWarning("Meter unavailable. Using scene prediction. " + e.Message);
            }
            finally
            {
                RenderTexture.active = active;
                if (owned != null) RenderTexture.ReleaseTemporary(owned);
            }
        }

        private static void OnMeterRead(AsyncGPUReadbackRequest req)
        {
            _meterPending = false;
            if (!_meterWanted || _captureBody != _lastBody || _capturedView != _viewGeneration) return;
            if (req.hasError || _captureScale <= 0f)
            {
                if (++_readErrors>=3) _measuredLuminance=-1f;
                return;
            }
            NativeArray<Color> data = req.GetData<Color>();
            if (data.Length == 0 || _instance==null) return;
            _readErrors=0;
            _histogram.Begin(req.width);

            if (_lumBuffer.Length != data.Length) _lumBuffer = new float[data.Length];

            // Only linearise gamma projects. GammaToLinearSpace is
            // only defined on [0,1], so anything above white is left alone:
            // it is already linear-ish there and, more to the point, its
            // existence is the thing being measured.
            double sum = 0;
            float max = 0f;
            int over = 0, clipped = 0, valid = 0, nans = 0;

            for (int i = 0; i < data.Length; i++)
            {
                Color c = data[i];
                float r = Linearise(c.r), g = Linearise(c.g), b = Linearise(c.b);
                float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;

                if (float.IsNaN(lum) || float.IsInfinity(lum)) { nans++; continue; }
                _histogram.Add(i,lum);
                _lumBuffer[valid++] = lum;
                sum += lum;
                if (lum > max) max = lum;
                if (c.r > 1f || c.g > 1f || c.b > 1f) over++;

                // In an LDR frame nothing is ever above 1.0, so "over" reads
                // zero and says nothing. What matters there is how much of
                // the frame is PINNED at white -- detail that has already
                // been destroyed, which no exposure can recover.
                if (c.r >= 0.995f || c.g >= 0.995f || c.b >= 0.995f) clipped++;
            }

            _lastMeterValid = valid;
            _lastMeterTotal = data.Length;
            _lastMeterNaN = nans;
            if (valid == 0) return;
            float light = _histogram.Read(_instance._highlightPriority.Value, _captureDaylight);
            if (_instance._arrival.Pending && !_instance._arrival.Accept(light)) return;
            _histLight = light;
            _darkFraction = _histogram.DarkFraction;
            _measuredScale = _captureScale;
            _measuredLuminance = (float)(sum / valid);
            _measuredMax = max;
            _measuredOverOne = (float)over / valid;
            _measuredClipped = (float)clipped / valid;
            _measuredP99 = MeterStatistics.Percentile99(_lumBuffer, valid);
        }

        private static float Linearise(float v)
        {
            if (v <= 0f) return 0f;
            return _captureGamma && v <= 1f ? Mathf.GammaToLinearSpace(v) : v;
        }

        private void PatchAmbientWriters()
        {
            if (_binding.BodyType == null || Seize.AmbientIntensitySetter == null)
            {
                Logger.LogWarning("Cannot find the ambient writers; ambient will not track " +
                                  "altitude while the custom probe is driving.");
                return;
            }

            var prefix = new HarmonyMethod(
                AccessTools.Method(typeof(RadiancePlugin), nameof(AmbientWritePrefix)));
            var postfix = new HarmonyMethod(
                AccessTools.Method(typeof(RadiancePlugin), nameof(AmbientWritePostfix)));

            int patched = 0;
            List<Type> candidates = Seize.TypesHoldingFieldOfType(_binding.BodyType);
            foreach (MethodBase m in Seize.FindCallers(candidates, Seize.AmbientIntensitySetter))
            {
                try
                {
                    _harmony.Patch(m, prefix: prefix, postfix: postfix);
                    patched++;
                    Logger.LogInfo($"  ambient writer patched: {m.DeclaringType?.Name}.{m.Name}");
                }
                catch (Exception e)
                {
                    Logger.LogWarning($"  could not patch {m.DeclaringType?.Name}.{m.Name}: " +
                                      e.Message);
                }
            }

            _ambientPatched = patched > 0;
            Logger.LogInfo(_ambientPatched
                ? $"Ambient tracks the game's own curve through {patched} writer(s)."
                : "No ambient writers found; ambient will hold at its captured value.");
        }

        private void PatchStarWriters()
        {
            if (_binding.SunType == null || Seize.LightIntensitySetter == null)
            {
                Logger.LogWarning("No sun manager type; the eclipse adapter cannot run.");
                return;
            }

            var prefix = new HarmonyMethod(
                AccessTools.Method(typeof(RadiancePlugin), nameof(StarWritePrefix)));
            var postfix = new HarmonyMethod(
                AccessTools.Method(typeof(RadiancePlugin), nameof(StarWritePostfix)));


            int patched = 0;
            foreach (MethodBase m in Seize.FindCallers(
                         new List<Type> { _binding.SunType }, Seize.LightIntensitySetter))
            {
                try
                {
                    _harmony.Patch(m, prefix: prefix, postfix: postfix);
                    patched++;
                    Logger.LogInfo($"  star light writer patched: {m.DeclaringType?.Name}.{m.Name}");
                }
                catch (Exception e)
                {
                    Logger.LogWarning($"  could not patch {m.DeclaringType?.Name}.{m.Name}: " +
                                      e.Message);
                }
            }

            _starPatched = patched > 0;
            if (!_starPatched)
                Logger.LogWarning("No star light writers found; the eclipse adapter is off.");
        }

        // Same discipline as Dynamic Sky 0.8: being inside a writer is not
        // the same as the writer having written. Sample either side and
        // take the value only when it moved, or the scaled value we wrote
        // last frame gets adopted as the new stock one and decays.
        private static void AmbientWritePrefix(out float __state)
        {
            __state = RenderSettings.ambientIntensity;
        }

        private static void AmbientWritePostfix(float __state)
        {
            float after = RenderSettings.ambientIntensity;
            if (Mathf.Abs(after - __state) < 1e-6f) return;   // no assignment this call
            _gameAmbientIntensity = after;
        }

        private static void StarWritePrefix(out float __state)
        {
            RadiancePlugin p = _instance;
            Light l = p != null ? p._binding.StarLight : null;
            __state = l != null ? l.intensity : -1f;
        }

        private static void StarWritePostfix(float __state)
        {
            RadiancePlugin p = _instance;
            if (p == null || __state < 0f) return;

            Light l = p._binding.StarLight;
            if (l == null) return;

            float after = l.intensity;
            if (Mathf.Abs(after - __state) < 1e-6f) return;

            _stockStarIntensity = after;
        }

        // ---------------------------------------------------------------
        // Per-frame
        // ---------------------------------------------------------------
        // The external fuel and flight readouts (including Orbit Draw's 3D
        // LineRenderers and sprites) are siblings of the vessel's Cameras
        // group, drawn in ScreenSpaceCamera mode inside Camera Mid. Moving
        // them onto a dedicated depth-only camera after Camera Near's grader
        // keeps every element pixel-aligned while skipping both bloom and
        // white balance.
        private Canvas _externalHud;
        private Camera _hudCamera, _hudNearCamera, _uiCamera;
        private int _hudOrder, _hudLayer = -1;
        private readonly Dictionary<Transform, int> _hudLayerBackup = new Dictionary<Transform, int>();
        private readonly Dictionary<Camera, int> _hudMaskBackup = new Dictionary<Camera, int>();
        private readonly List<Transform> _hudChildren = new List<Transform>(128);
        private Camera[] _hudCameras = new Camera[16];
        private float _nextHudSearch, _nextHudSync;

        private int PickHudLayer()
        {
            var used = new bool[32];
            foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r) used[r.gameObject.layer & 31] = true;
            for (int l = 31; l >= 8; l--)
                if (!used[l] && string.IsNullOrEmpty(LayerMask.LayerToName(l))) return l;
            for (int l = 31; l >= 8; l--)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(l))) return l;
            return 31;
        }

        private void ExcludeHudLayer(Camera c, int layer)
        {
            if (!c || c == _uiCamera) return;
            int bit = 1 << layer;
            // Loading uses UI-only masks. Never replay those over the flight
            // masks when F6 hands the cameras to CockpitVR.
            int mask = c.cullingMask;
            if ((mask & bit) != 0)
            {
                _hudMaskBackup[c] = mask;
                c.cullingMask = mask & ~bit;
            }
            else if (_hudMaskBackup.TryGetValue(c, out int saved) && mask != (saved & ~bit))
                _hudMaskBackup.Remove(c); // game took ownership again
        }

        private void SyncHudLayers()
        {
            if (!_externalHud || _hudLayer < 0) return;
            _hudChildren.Clear();
            _externalHud.GetComponentsInChildren(true, _hudChildren);
            for (int i = 0; i < _hudChildren.Count; i++)
            {
                var t = _hudChildren[i];
                if (!t) continue;
                var go = t.gameObject;
                if (!_hudLayerBackup.ContainsKey(t)) _hudLayerBackup[t] = go.layer;
                if (go.layer != _hudLayer) go.layer = _hudLayer;
            }
        }

        private void SyncHudCamera()
        {
            if (!_uiCamera || !_hudCamera) return;
            _uiCamera.fieldOfView = _hudCamera.fieldOfView;
            _uiCamera.nearClipPlane = _hudCamera.nearClipPlane;
            _uiCamera.farClipPlane = _hudCamera.farClipPlane;
            _uiCamera.orthographic = _hudCamera.orthographic;
            _uiCamera.orthographicSize = _hudCamera.orthographicSize;
            _uiCamera.rect = _hudCamera.rect;
            _uiCamera.targetDisplay = _hudCamera.targetDisplay;
            _uiCamera.targetTexture = null;
            _uiCamera.allowHDR = false;
            _uiCamera.allowMSAA = false;
            _uiCamera.clearFlags = CameraClearFlags.Depth;
            _uiCamera.cullingMask = 1 << _hudLayer;
            float baseDepth = _hudNearCamera ? _hudNearCamera.depth : (_near ? _near.depth : _hudCamera.depth + 1f);
            _uiCamera.depth = baseDepth + 1f;
            _uiCamera.enabled = _hudCamera.isActiveAndEnabled && _externalHud && _externalHud.isActiveAndEnabled;
            ExcludeHudLayer(_hudCamera, _hudLayer);
            ExcludeHudLayer(_hudNearCamera, _hudLayer);
            ExcludeHudLayer(_far, _hudLayer);
        }

        private void RestoreExternalHud()
        {
            if (_externalHud)
            {
                if (_hudCamera) _externalHud.worldCamera = _hudCamera;
                _externalHud.sortingOrder = _hudOrder;
            }
            foreach (var kv in _hudLayerBackup)
                if (kv.Key) kv.Key.gameObject.layer = kv.Value;
            _hudLayerBackup.Clear();
            if (_hudLayer >= 0)
            {
                int bit = 1 << _hudLayer;
                foreach (var kv in _hudMaskBackup)
                    if (kv.Key && kv.Key.cullingMask == (kv.Value & ~bit))
                        kv.Key.cullingMask |= bit;
            }
            _hudMaskBackup.Clear();
            if (_uiCamera) Destroy(_uiCamera.gameObject);
            _uiCamera = null;
            _externalHud = null;
            _hudCamera = null;
            _hudNearCamera = null;
            _hudLayer = -1;
            _nextHudSearch = 0;
        }

        private void UpdateExternalHud(bool protect)
        {
            if (!protect) { RestoreExternalHud(); return; }
            if (_externalHud && _hudCamera && _uiCamera && _hudCamera.isActiveAndEnabled &&
                _externalHud.renderMode == RenderMode.ScreenSpaceCamera)
            {
                if (Time.unscaledTime >= _nextHudSync)
                {
                    _nextHudSync = Time.unscaledTime + 0.25f;
                    SyncHudLayers();
                }
                SyncHudCamera();
                return;
            }
            if (_externalHud || _hudCamera || _uiCamera) RestoreExternalHud();
            if (Time.unscaledTime < _nextHudSearch) return;
            _nextHudSearch = Time.unscaledTime + 0.5f;
            int count = Camera.allCamerasCount;
            if (_hudCameras.Length < count) _hudCameras = new Camera[count + 4];
            count = Camera.GetAllCameras(_hudCameras);
            for (int i = 0; i < count; i++)
            {
                Camera camera = _hudCameras[i];
                if (!camera || camera.cameraType != CameraType.Game ||
                    (camera.targetTexture != null && camera.targetTexture != _world) ||
                    camera.targetDisplay != 0 || camera.name != "Camera Mid") continue;
                for (Transform parent = camera.transform.parent; parent; parent = parent.parent)
                {
                    Transform panel = parent.Find("Canvas External Cam View");
                    if (!panel) continue;
                    Canvas canvas = panel.GetComponent<Canvas>();
                    if (!canvas || !canvas.isRootCanvas || canvas.renderMode != RenderMode.ScreenSpaceCamera ||
                        canvas.worldCamera != camera || !panel.Find("ThirdCam UI subroot")) break;
                    Camera nearCam = null;
                    for (int j = 0; j < count; j++)
                    {
                        var cand = _hudCameras[j];
                        if (cand && cand.name == "Camera Near" && cand.transform.parent == camera.transform.parent)
                        { nearCam = cand; break; }
                    }
                    _hudCamera = camera;
                    _hudNearCamera = nearCam;
                    _externalHud = canvas;
                    _hudOrder = canvas.sortingOrder;
                    _hudLayer = PickHudLayer();
                    var go = new GameObject("RadianceExternalHudCamera") { hideFlags = HideFlags.HideAndDontSave };
                    go.transform.SetParent(camera.transform, false);
                    go.transform.localPosition = Vector3.zero;
                    go.transform.localRotation = Quaternion.identity;
                    go.transform.localScale = Vector3.one;
                    _uiCamera = go.AddComponent<Camera>();
                    SyncHudLayers();
                    SyncHudCamera();
                    canvas.worldCamera = _uiCamera;
                    _nextHudSync = Time.unscaledTime + 0.25f;
                    Logger.LogInfo($"Post-grader external HUD camera ready on {parent.name} (layer={_hudLayer}, objects={_hudLayerBackup.Count}, depth={_uiCamera.depth:F1})");
                    return;
                }
            }
        }

        private void OnEnable() { Camera.onPreCull+=PreparePoints; Camera.onPreRender+=SchedulePointRestore; Camera.onPreCull+=ApplyOpposition; Camera.onPostRender+=RestoreStarLight; Camera.onPostRender+=DrawOutposts; }
        private void OnDisable() { Camera.onPreCull-=PreparePoints; Camera.onPreRender-=SchedulePointRestore; StopPoints(); EndDiskProbe(); Camera.onPostRender-=DrawOutposts; if (_pointMaterial) Destroy(_pointMaterial); Camera.onPostRender-=RestoreStarLight; StopMoons(); EndSurvey(); StopDesktop(); RestoreExternalHud(); }
        private void RestoreStarLight(Camera c) { _norenStar.RestoreLightPostRender(c); }

        private readonly SceneArrival _arrival = new SceneArrival();
        private bq _missionLoader;
        private xo _loaderRoot;
        private GameObject _initialScreen;
        private bool _logSeed;

        private void TrackArrival()
        {
            var root = _binding.BodySource as xo;
            if (root != _loaderRoot)
            {
                _loaderRoot = root;
                _missionLoader = root ? root.GetComponent<bq>() : null;
                var environment = root ? root.GetComponent<xz>() : null;
                _initialScreen = environment ? environment.initialLoadingScreen : null;
            }
            bool loading = (_missionLoader && _missionLoader.missionLoadingInProgress) ||
                           (_initialScreen && _initialScreen.activeInHierarchy);
            if (!_arrival.Update(loading, _missionLoader ? _missionLoader.gameLoadStartTime : 0,
                                 _missionLoader ? _missionLoader.gameLoadFinishedTime : 0)) return;
            // Invalidate queued GPU work even for two destinations on N31.
            _viewGeneration++;
            _meterWanted = false;
            _measuredLuminance = _measuredP99 = -1f;
            _darkFraction = 0;
            _exposure.ResetMeter();
            _nightVision.Reset();
            _starBoost = 1f;
            _meterFrames = _meterEvery;
            _logSeed = !loading;
            _nextScan = 0; // Retry the camera stack immediately on this transition.
        }

        private void LateUpdate()
        {
            if (!_enabled.Value) { RestoreExternalHud(); return; }
#if SCREENSHOT_BUILD
            if (ComparisonFrame()) return;
#endif
            if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.B))
            {
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                {
                    _compareAir=!_compareAir;
                    _stockOverride=false;
                    Logger.LogInfo("Unified N31 requested="+UnifiedAir);
                }
                else _stockOverride=!_stockOverride;
                _airView=0;
                _airNotice=Time.realtimeSinceStartup+2.5f;
                Logger.LogInfo("Bruneton N31 requested="+(_useBruneton.Value && !_stockOverride));
            }
            if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.F8))
            {
                if (_enableHDR.Value) _hdrBypass=!_hdrBypass;
                _hdrNoticeUntil = Time.realtimeSinceStartup + 2f;
                Logger.LogInfo("Desktop HDR requested="+(_enableHDR.Value && !_hdrBypass));
            }
            else if (Input.GetKey(KeyCode.LeftShift) && Input.GetKeyDown(KeyCode.F8))
            {
                _bloomBypass = !_bloomBypass;
                Logger.LogInfo(_bloomBypass ? "Bloom bypassed for comparison." : "Bloom config restored.");
            }
            else if (_toggleOverlayKey.Value.IsDown())
            {
                _showOverlay.Value = !_showOverlay.Value;
                Logger.LogInfo($"Overlay {(_showOverlay.Value ? "shown" : "hidden")}.");
            }
            if (_probeNextKey.Value.IsDown())
            {
                Probe.Next();
                Logger.LogInfo($"Probe: {Probe.Status}");
            }
            if (_probeModeKey.Value.IsDown())
            {
                Probe.CycleMode();
                Logger.LogInfo($"Probe: {Probe.Status}");
            }
            bool dump = _dumpKey.Value.IsDown();
            if (dump) Dump();
            if (_calibrateKey.Value.IsDown()) Calibrate();
            if (_soloKey.Value.IsDown())
            {
                _solo = !_solo;
                Logger.LogInfo(_solo
                    ? "SOLO: star light off. Everything still lit is planetshine."
                    : "SOLO off: star light restored.");
            }
            if (!_armed) return;

            TrackArrival();
            Camera cam = ResolveCamera();
            if (cam == null) return;

            SelectView(_headsetCamera != null && cam == _headsetCamera());
            HandleExposureKeys();

            // Irradiance first: everything reflected in the scene is a
            // fraction of it, so the model has to be told what the star is
            // actually doing before it can scale anything to it.
            int body = _binding.ActiveIndex;
            if (body != _lastBody)
            {
                _airView=0;
                _holdGain=false;
                _lastBody = body;
                _measuredLuminance = _measuredP99 = -1f;
                _exposure.ResetMeter(); _nightVision.Reset(); _starBoost=1f;
                _meterFrames = _meterEvery;
                _nextAtmoDiscover = _nextPlanetDiscover = 0f;
                _nextAirRushScan = 0f;
                _skyProbeFrame = -2;
            }
            _lastCameraPos = cam.transform.position;
            _model.PrepareGeometry(_binding, _lastCameraPos);
            _starIrradianceNow = StarIrradiance();
            _model.EvaluateLighting(_binding, Settings());
            UpdateBodyShine();
            UpdateAirRush();
            _norenStar.UpdateOrbits(_binding, Logger);

            // Hold exposure while inspecting the components. Never meter a diagnostic.
            if (!DesktopOnly() || _airFrame<Time.frameCount-1 || !_unifiedFrame || _stockOverride)
                _airView=0;
            else if (Input.GetKey(KeyCode.LeftControl) && (Input.GetKeyDown(KeyCode.G) || Input.GetKeyDown(KeyCode.H)))
            {
                bool reset=Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (reset) _airView=0;
                else if (Input.GetKeyDown(KeyCode.H)) _airView=_airView==7 ? 8 : 7;
                else _airView=(_airView+1)%AirViews.Length;
                _airNotice=Time.realtimeSinceStartup+2.5f;
                Logger.LogInfo($"N31 view={AirViews[_airView]} gain={_exposure.Gain:G5}");
            }
            _meterWanted = !_arrival.Loading && _airView==0 && _graderPatched && ((_autoExposure.Value && _preferMeasured.Value) || _showOverlay.Value);
            if (!_meterWanted) _measuredLuminance = -1f;
            _meterEvery = Mathf.Max(1, _meterInterval.Value);
            _meterSize = _meterResolution.Value;

            // Exposure is decided BEFORE anything is written, because under
            // pre-exposure every adapter below needs the gain. It meters
            // against last frame's probe, which matters not at all on
            // adaptation time constants measured in seconds.
            if (!DesktopOnly()) _holdGain=false;
            else if (Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.F10))
            {
                _holdGain=!_holdGain;
                Logger.LogInfo($"Desktop exposure hold={_holdGain} gain={_exposure.Gain:G5}");
                _nextSample=0;
            }
            if (!_holdGain && !_liveHold && _airView==0)
            {
                var config = ExposureConfig();
                bool measure = _graderPatched && config.PreferMeasured && !_meterUnsupported;
                bool wasSettling = _arrival.Settling;
                bool seed = _arrival.Seed(config.PreferMeasured && config.MeasuredLuminance >= 0, measure, Time.unscaledDeltaTime);
                float floor = seed && measure
                    ? SceneArrival.DaylightFloor(config.StarIrradiance, _model.SunUp, _model.EclipseFactor)
                    : 0f;
                // Follow late lighting changes during scene assembly without
                // snapping to each GPU sample or altering in-flight time constants.
                config.Settling = _arrival.Settling;
                if (config.Settling)
                {
                    config.MeterSmoothing = Mathf.Min(config.MeterSmoothing, .04f);
                    config.TauLight = Mathf.Min(config.TauLight, .04f);
                    config.TauDark = Mathf.Min(config.TauDark, .10f);
                }
                _exposure.Evaluate(_model, cam, RenderSettings.ambientProbe, config,
                    config.Settling ? Time.unscaledDeltaTime : Time.deltaTime, seed, floor);
                if (wasSettling && !config.Settling)
                    Logger.LogInfo($"Arrival settled frame={Time.frameCount} body={body} target={_exposure.SceneLuminance:G5} gain={_exposure.Gain:G5} clipped={_measuredClipped:P2}");
                if (seed && !_arrival.Loading && (_logSeed || _exposure.UsingMeasured))
                {
                    _logSeed = false;
                    Logger.LogInfo($"Arrival frame={Time.frameCount} body={body} camera={cam.name} " +
                        $"predicted={_exposure.PredictedLuminance:G5} measured={_exposure.UsingMeasured} " +
                        $"target={_exposure.SceneLuminance:G5} gain={_exposure.Gain:G5}");
                }
            }

            _renderScale = _preExposure.Value && _autoExposure.Value
                ? _exposure.Gain * Mathf.Max(0f, _renderReference.Value)
                : 1f;

            if (_liveEV!=0) _renderScale*=Mathf.Pow(2,_liveEV);
            if (_preExposure.Value && _autoExposure.Value)
                _renderScale=SkyAdaptation.LimitedGain(_renderScale,SceneCeiling);
            ApplyStarLight();
            ApplyPlanetLighting();
            ApplyAtmosphere();
            if (_fog != null)
                _fog.Apply(_renderScale * Probe.Scale(Probe.Channel.Fog),
                           _preExposeFog.Value && _preExposure.Value && _autoExposure.Value);

            if (!Probe.Active(Probe.Channel.Fog) && RenderSettings.fog) RenderSettings.fog = false;
            Probe.ApplyOtherLights(_binding.StarLight);
            ApplySkyboxExposure(cam);
            ApplySgtSky();


            if (_driveAmbient && _autoExposure.Value)
            {
                // Pre-exposed frames arrive already correct, so the grader
                // stays neutral -- multiplying again afterwards would apply
                // the same exposure twice.
                _gradeBrightness = _preExposure.Value ? 0f : _exposure.Gain - 1f;
                _gradeContrast = 0f;
                _pinContrast = _neutraliseBlackLift.Value;
                _bypassLut = _bypassColourLut.Value;
                _tonemapStrength = Mathf.Clamp01(_tonemapStrengthCfg.Value);
                _tonemapWhite = Mathf.Max(1.01f, _tonemapWhiteCfg.Value);
                _tonemapWanted = _tonemapOn.Value && _tonemapStrength > 0.001f
                                 && _tonemap != null && _tonemap.Resolve(_graderType);

                _bloomIntensity = Mathf.Max(0f, _liveBloomIntensity ?? _bloomIntensityCfg.Value);
                _threshold = _liveBloomThreshold ?? _thresholdCfg.Value;
                _knee = _kneeCfg.Value;
                _bloomDownsample = _bloomDownsampleCfg.Value;
                _bloomBlur = _bloomBlurCfg.Value;
                _bloomWanted = !_bloomBypass && (_liveBloom ?? _bloomOn.Value) && _bloomIntensity > 0.001f
                               && _bloom != null && _bloom.Resolve();
                _gradeLive = _graderPatched;
            }
            else
            {
                _gradeLive = _bloomWanted = _tonemapWanted = false;
            }
            UpdateExternalHud(_protectExternalHud.Value && _gradeLive && (_bloomWanted || _enableHDR.Value) && DesktopOnly());
            if (!_tonemapWanted && _tonemap != null && _tonemap.Ready)
                _tonemap.Restore(GameBinding.FindLive(_graderType));

            EnsureSphere(cam);
            ApplyHDR();
            // Desktop queues here. VR queues later, once per eye or panel.
            // Keep the probe across consecutive draws without toggling Unity's
            // ambient mode every eye. A missed draw expires on the next update.
            bool lateSky = !_skyQueued && _skyProbeFrame >= Time.frameCount - 1 &&
                           !DesktopOnly() && _vrEnableHdr.Value && !_vrHdrFault;
            bool localSky = ((_skyQueued && UnifiedLocal) || lateSky) && !_planetshineOnly.Value;
            if (_driveAmbient && (localSky || (_planetshine.Value && !SkipProbeHere())))
                ApplyProbe();
            else RestoreStockAmbient();
            if (dump) CaptureOrbit();

            // The overlay is read by eye; rebuilding its string every frame
            // is a few hundred bytes of garbage per frame for numbers nobody
            // can follow that fast.
            if (_showOverlay.Value && Time.unscaledTime >= _nextOverlayBuild)
            {
                _nextOverlayBuild = Time.unscaledTime + 0.1f;
                BuildOverlay();
            }
        }

        private float _brighterHeld, _darkerHeld;

        // The live compensation value. Held here rather than in the
        // ConfigEntry because BepInEx writes the config file on every set,
        // and a held key sets it every frame -- which would be a disk write
        // per frame for as long as you lean on it. The entry is updated when
        // the key comes up.
        private ConfigEntry<float> _vrBias;
        private Func<Camera> _headsetCamera;
        private bool _inHeadset;
        private static int _viewGeneration, _capturedView;
        private ConfigEntry<float> ActiveBias => _inHeadset ? _vrBias : _evBias;

        private void SelectView(bool headset)
        {
            if (_inHeadset == headset) return;
            if (_biasDirty) ActiveBias.Value = _bias;
            _biasDirty = false;
            _brighterHeld = _darkerHeld = 0f;
            _inHeadset = headset;
            _bias = ActiveBias.Value;
            // A GPU readback from the previous camera can arrive after F6.
            _viewGeneration++;
            _measuredLuminance = _measuredP99 = -1f;
            _exposure.ResetMeter(); _nightVision.Reset(); _starBoost=1f;
            _meterFrames = _meterEvery;
            Logger.LogInfo($"Exposure view {(headset ? "cockpit VR" : "desktop")} EVBias={_bias:F2} probe={Probe.Status}");
        }

        private float _bias;
        private bool _biasDirty;

        // Manual compensation range. Wide, because the whole point of
        // pre-exposure is that the system carries astronomical range and a
        // limit reached in normal use is indistinguishable from a bug.
        private const float BiasLimit = 24f;

        // Exposure compensation, in stops. EVBias is added to the metered EV
        // and gain is KeyValue / 2^EV, so MORE bias means a darker image --
        // hence brighter subtracts. Tap for a step, hold to run.
        private void HandleExposureKeys()
        {
            // Adopt outside edits (config file, reset) when we are not the
            // one making changes.
            if (!_biasDirty && !Mathf.Approximately(ActiveBias.Value, _bias))
                _bias = ActiveBias.Value;

            float step = Mathf.Max(0.01f, _exposureStep.Value);

            if (_brighterKey.Value.IsDown()) Compensate(-step, true);
            if (_darkerKey.Value.IsDown()) Compensate(step, true);

            if (_resetExposureKey.Value.MainKey != KeyCode.None
                && _resetExposureKey.Value.IsDown())
            {
                _bias = 0f;
                ActiveBias.Value = 0f;
                _biasDirty = false;
                Logger.LogInfo("Exposure compensation reset to 0.0 stops.");
            }

            float dt = Time.unscaledDeltaTime;
            float rate = Mathf.Max(0f, _exposureHoldRate.Value);

            _brighterHeld = Input.GetKey(_brighterKey.Value.MainKey) ? _brighterHeld + dt : 0f;
            _darkerHeld = Input.GetKey(_darkerKey.Value.MainKey) ? _darkerHeld + dt : 0f;

            // Short delay before the hold takes over, so a tap stays a tap.
            if (_brighterHeld > 0.4f) Compensate(-rate * dt, false);
            if (_darkerHeld > 0.4f) Compensate(rate * dt, false);

            // Persist once the keys are released, not while they are down.
            if (_biasDirty && _brighterHeld <= 0f && _darkerHeld <= 0f)
            {
                ActiveBias.Value = _bias;
                _biasDirty = false;
                Logger.LogInfo($"Exposure compensation {(-_bias):+0.00;-0.00} stops.");
            }
        }

        private void Compensate(float stops, bool log)
        {
            _bias = Mathf.Clamp(_bias + stops, -BiasLimit, BiasLimit);
            _biasDirty = true;

            if (log)
                Logger.LogInfo($"Exposure compensation {(-_bias):+0.00;-0.00} stops " +
                               $"(gain {_exposure.Gain:F4}x).");
        }

        // A limiter that silently survives an upgrade is worse than no
        // limiter at all. BepInEx writes a default only when the key is
        // ABSENT, so an old MinGain sits in the file forever, quietly
        // capping a system built to span twenty stops -- and it presents as
        // a game that will not get darker rather than as a stale setting.
        //
        // So the safety limits, and only those, are reset when the config
        // was written by an older build. Anything expressing a preference --
        // intensities, key value, gains, toggles -- is left alone.
        private void MigrateLimits()
        {
            const int currentVersion = 16;
            ConfigEntry<int> stamp = Config.Bind("General", "ConfigVersion", 0,
                "Which build last wrote the safety limits below. Do not edit.");

            if (stamp.Value >= currentVersion) return;

            if (stamp.Value < 14) {
                Reset(_minGain, e => (float)e.DefaultValue, "MinGain");
                Reset(_atmosphereFloor, e => (float)e.DefaultValue, "AtmosphereExposureFloor");
            }
            // Migrate the old defaults once, leaving custom tuning intact.
            if (stamp.Value < 14 || _maxGain.Value == 4f)
                Reset(_maxGain, e => (float)e.DefaultValue, "MaxGain");
            if (Mathf.Approximately(_globeGlint.Value, 0.18f))
                Reset(_globeGlint, e => (float)e.DefaultValue, "N31GlobeSpecular");

            stamp.Value = currentVersion;
        }

        private void Reset(ConfigEntry<float> entry, Func<ConfigEntry<float>, float> defaultOf,
                           string label)
        {
            float was = entry.Value;
            float now = defaultOf(entry);
            if (Mathf.Approximately(was, now)) return;

            entry.Value = now;
            Logger.LogWarning($"  {label}: {was:G4} -> {now:G4}");
        }

        // BepInEx applies a default ONLY when the key is missing from the
        // config file. Every value below may therefore be one this plugin
        // shipped with months ago, and a stale limiter is invisible until
        // something stops responding -- which is exactly how it presents:
        // not as a wrong number, but as a game that cannot get any darker.
        private void LogEffectiveLimits()
        {
            Logger.LogInfo("--- Effective limits (from the CONFIG FILE, not the defaults) ---");
            Logger.LogInfo($"  MinGain={_minGain.Value:G4} " +
                           $"({Mathf.Log(Mathf.Max(1e-12f, _minGain.Value), 2f):F1} stops)  " +
                           $"MaxGain={_maxGain.Value:G4}");
            Logger.LogInfo($"  KeyValue={_keyValue.Value:G4} " +
                           $"HighlightPriority={_highlightPriority.Value:F2} " +
                           $"EVBias={_evBias.Value:F2}");
            Logger.LogInfo($"  AtmosphereExposureFloor={_atmosphereFloor.Value:G4} " +
                           $"MaxFalloffRatio={_maxFalloff.Value:G4} " +
                           $"DistantBodyScale={_distantTrim.Value:G4}");
            Logger.LogInfo($"  PreExposure={_preExposure.Value} " +
                           $"RenderReference={_renderReference.Value:G4} " +
                           $"PreferMeasured={_preferMeasured.Value}");

            float stops = Mathf.Log(Mathf.Max(1e-12f, _minGain.Value), 2f);
            if (stops > -10f)
                Logger.LogWarning($"  MinGain only allows {(-stops):F1} stops of stop-down. " +
                                  "If the picture stops darkening while the numbers keep " +
                                  "moving, this is the reason -- delete the entry from the " +
                                  "config file to pick up the current default.");
        }

        // Ties the model's arbitrary units to this game's image: whatever
        // is on screen when you press it becomes the exposure's reference.
        private void Calibrate()
        {
            if (_exposure.SceneLuminance <= 0f) return;

            float before = _keyValue.Value;
            _keyValue.Value = _exposure.SceneLuminance;
            Logger.LogInfo($"Exposure calibrated: KeyValue {before:F4} -> " +
                           $"{_keyValue.Value:F4}. This view is now gain 1.0.");
        }

        private ExposureSettings ExposureConfig()
        {
            return new ExposureSettings
            {
                KeyValue = _keyValue.Value,
                StarIrradiance = _starIrradianceNow,
                MeasuredLuminance = _measuredLuminance,
                HistogramLight = _histLight,
                MeterSmoothing = _meterSmoothing.Value,
                MeterDeadband = _meterDeadband.Value,
                RenderScale = _measuredScale,
                PreferMeasured = _preferMeasured.Value,
                TauLight = _tauLight.Value,
                TauDark = _tauDark.Value,
                MinGain = _minGain.Value,
                MaxGain = SceneCeiling,
                EVBias = _bias,
                VesselFill = _vesselFill.Value,
                VesselAlbedo = _vesselAlbedo.Value,
                SkyWeight = _skyWeight.Value
            };
        }

        private float _starIrradianceNow = 1f;
        private float _renderScale = 1f;
        private Vector3 _lastCameraPos;
        private float _autoReferenceM = -1f;
        private readonly Dictionary<Material, float> _skyboxBaseline = new Dictionary<Material, float>();

        // What the star is worth in the renderer's units. When Radiance is
        // driving the light this is the value it is about to write; when it
        // is not, it is whatever the game's curve last produced. Either way
        // the model and the frame agree on the same number, which is the
        // bug this fixes: everything reflected was previously computed
        // against a notional irradiance of 1.0 while the game lit the scene
        // with something quite different.
        private float StarIrradiance()
        {
            if (_driveStarIntensity.Value)
                return Mathf.Max(0f, _starIntensity.Value) * DistanceFalloff();

            if (_stockStarIntensity >= 0f) return _stockStarIntensity;

            Light l = _binding.StarLight;
            return l != null ? l.intensity : 1f;
        }

        private bool _tracePlanets;

        // Planetshine as a fraction of direct sunlight, which is the form the
        // terrain shader's inputs are already expressed in.
        private float ShineRatio()
        {
            if (!ShineEnabled) return 0f;
            // In this system local tiles use the same incident light as the globe.
            if (_n31Shine.Known || _ashShine.Known || _tosShine.Known)
                return _n31Shine.Local+_ashShine.Local+_tosShine.Local;
            float response = Mathf.Max(0f, _shineOnTerrain.Value)
                             * Probe.Scale(Probe.Channel.Planetshine);
            if (response <= 0f) return 0f;

            // Never reflect the active body's light onto its own surface.
            float total = _model.TotalPlanetshine;
            int active = _binding.ActiveIndex;
            for (int i = 0; i < _model.Reports.Count; i++)
                if (_model.Reports[i].Index == active) { total -= _model.Reports[i].Irradiance; break; }

            float star = Mathf.Max(1e-4f, _starIrradianceNow);
            return Mathf.Clamp(Mathf.Max(0f, total) / star, 0f, 1f) * response;
        }

        // 0 at the surface (stock night side, terrain stays readable), 1 well
        // above it (dimmed like any other body).
        private float ActiveBodyNightFactor()
        {
            float near = Mathf.Max(0f, _nightSideNearKm.Value) * 1000f;
            float far = Mathf.Max(near + 1f, _nightSideFarKm.Value * 1000f);
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(near, far, _binding.Altitude));
        }

        // Measured, not assumed. The reference is whatever the body you
        // started at actually sits at, so the falloff is a pure ratio
        // between bodies and never depends on knowing what a world unit is
        // worth. Captured once so that flying to another world does not
        // quietly redefine "normal" underneath you.
        private float ReferenceDistanceM()
        {
            if (_norenStar.Active) return (float)StellarDisk.ReferenceDistance;
            if (_autoReferenceM > 0f) return _autoReferenceM;

            GameObject[] real = _binding.Locations;
            int active = _binding.ActiveIndex;
            if (real == null || _model.StarDistance <= 0f
                || active < 0 || active >= real.Length || real[active] == null)
                return 1f;

            float d = (real[active].transform.position - _model.StarPosition).magnitude;
            if (d <= 1f) return 1f;

            _autoReferenceM = d;
            Logger.LogInfo($"Reference distance captured: {d / 1000f:F0} km " +
                           $"(the active body's actual distance to '{_model.StarBodyName}'). " +
                           "Every other body's irradiance is now a ratio against this.");
            return _autoReferenceM;
        }

        // 1/d^2 from the star's real position. The game applies no falloff
        // whatsoever, so an outer body is lit exactly as hard as an inner
        // one; this is what makes the system's lighting internally
        // consistent once a single reference is set.
        private float DistanceFalloff()
        {
            if (!_inverseSquare.Value) return 1f;
            if (_model.StarDistance <= 0f) return 1f;

            float refM = ReferenceDistanceM();
            float ratio = refM / _model.StarDistance;
            float ceiling = Mathf.Max(1f, _maxFalloff.Value);
            return Mathf.Clamp(ratio * ratio, 1f / ceiling, ceiling);
        }

        // How much of the sky the ground is taking up, and which way is up.
        // Both fade out with altitude: on the surface the planet blocks half
        // of everything, and from orbit it blocks almost nothing.
        private void GroundFrame(Vector3 camPos, out Vector3 up, out float occlusion, out int bodyIndex)
        {
            up = Vector3.zero;
            occlusion = 0f;
            bodyIndex = -1;

            GameObject planet = _binding.Planet;
            if (planet == null) return;

            Vector3 delta = camPos - planet.transform.position;
            float d = delta.magnitude;
            if (d < 1f) return;

            up = delta / d;
            int active = _binding.ActiveIndex;
            bodyIndex = active;

            // Full occlusion at the surface, gone by a couple of radii out.
            float radius = 0f;
            if (_binding.Bodies != null && active >= 0 && active < _binding.Bodies.Length
                && _binding.Bodies[active] != null)
                radius = _binding.Bodies[active].radius;
            if (radius < 1f)
                foreach (BodyReport r in _model.Reports)
                    if (r.Radius > radius) radius = r.Radius;
            if (radius < 1f) radius = d;

            occlusion = Mathf.Clamp01(1f - Mathf.InverseLerp(radius * 1.02f, radius * 2f, d));
        }

        private ModelSettings Settings()
        {
            GroundFrame(_lastCameraPos, out Vector3 up, out float occlusion, out int groundBody);

            return new ModelSettings
            {
                GroundNormal = up,
                GroundOcclusion = occlusion,
                GroundBodyIndex = groundBody,
                StarIrradiance = _starIrradianceNow,
                Albedo = Mathf.Max(0f, _albedo.Value),
                Gain = Mathf.Max(0f, _gain.Value),
                Samples = _samples.Value,
                MaxBodies = _maxBodies.Value,
                PenumbraFraction = _penumbra.Value,
                SolarHalfAngle = (_solarOptics != null && _solarOptics.Value && _norenStar.Active)
                    ? (_solarRatio > 0f ? _solarRatio : StellarDisk.BakedAngularRadius) : 0f,
                UseColourTables = _useColourTables.Value,
                FlipProbeDirections = _flipDirections.Value
            };
        }

        // The distant-body half of the star light. Discovery walks the body
        // hierarchy and is slow, so it runs rarely; applying is a handful of
        // SetFloat calls and can run often enough to track an orbit.
        // Keep timings out of per-frame work. Rate-limit each scan separately
        // so a slow terrain refresh cannot mask a simultaneous atmosphere scan.
        private void ReportSlowScan(string source, double start, ref float nextReport)
        {
            double ms = (Time.realtimeSinceStartupAsDouble - start) * 1000;
            if (ms < 2 || Time.unscaledTime < nextReport) return;
            nextReport = Time.unscaledTime + 30;
            Logger.LogInfo($"Discovery frame={Time.frameCount} source={source} ms={ms:F2}");
        }

        private void ApplyPlanetLighting()
        {
            if (_planetLighting == null) return;
            if (!_driveStarIntensity.Value || !_driveDistantBodies.Value)
            {
                if (_planetLighting.TrackedMaterials > 0) _planetLighting.Restore();
                _nextPlanetDiscover = 0f;
                return;
            }

            if (_planetLighting.SetExplicitProperties(_planetProperties.Value))
                _nextPlanetDiscover = 0f;
            if (Time.time >= _nextPlanetDiscover)
            {
                _nextPlanetDiscover = Time.time + PlanetDiscoverSeconds;
                double started = Time.realtimeSinceStartupAsDouble;
                _planetLighting.Discover(_binding);
                ReportSlowScan("terrain", started, ref _nextPlanetReport);
            }

            float distantScale = _preExposeDistant.Value ? _renderScale : 1f;

            _planetLighting.Apply(_binding, _model,
                Mathf.Max(0f, _starIntensity.Value) * distantScale
                    * Probe.Scale(Probe.Channel.TerrainStar),
                ReferenceDistanceM(),
                StockPeakIntensity,
                _inverseSquare.Value,
                _maxFalloff.Value,
                _distantTrim.Value,
                _tracePlanets,
                _distantAmbient.Value * Probe.Scale(Probe.Channel.TerrainAmbient),
                ActiveBodyNightFactor(),
                ShineRatio(),
                _useBruneton.Value && UnifiedAir && !_stockOverride,
                _norenStar.BlackbodyGamma,
                _norenStar.Active && _norenStar.EffectiveTempK > 100f ? _norenStar.EffectiveSpectrumStrength : 0f);
            _tracePlanets = false;
        }

        private bool _skyDriven;

        private void ApplyAtmosphere()
        {
            if (!_preExposeAtmosphere.Value || !_preExposure.Value || !_autoExposure.Value)
            {
                if (_atmosphere != null && _atmosphere.Instances > 0) _atmosphere.Restore();
                _nextAtmoDiscover = 0f;
                return;
            }
            if (_atmosphere == null || !_atmosphere.Resolve(_binding)) return;

            if (Time.time >= _nextAtmoDiscover)
            {
                _nextAtmoDiscover = Time.time + 5f;
                double started = Time.realtimeSinceStartupAsDouble;
                _atmosphere.Discover();
                ReportSlowScan("atmosphere", started, ref _nextAtmoReport);
            }

            // The same physical irradiance the star light is getting,
            // expressed relative to the stock star so the stock ESun stays
            // the reference point.
            float irradianceScale = _starIrradianceNow / StockPeakIntensity;

            _atmosphere.Apply(_renderScale * Probe.Scale(Probe.Channel.Atmosphere),
                              Mathf.Max(0f, _atmosphereFloor.Value),
                              irradianceScale * Probe.Scale(Probe.Channel.Atmosphere),
                              _scaleAtmosphereESun.Value,
                              _atmosphereEveryFrame.Value);
        }

        private void ApplySgtSky()
        {
            if (!_preExposeSgtSky.Value || !_preExposure.Value || !_autoExposure.Value)
            {
                if (_skyDriven) _sky.Restore(_binding);
                _skyDriven = false;
                return;
            }
            if (_sky == null || !_sky.Resolve(_binding)) return;

            _skyDriven = true;
            _sky.Apply(_binding, _renderScale * Probe.Scale(Probe.Channel.SgtSky), false);
        }

        // The starfield is a light source like any other and has to stop
        // down with everything else, or daylight keeps a sky full of stars.
        // Dynamic Sky drove this lever from a heuristic; here it gets the
        // same number every other source is getting.
        private void ApplySkyboxExposure(Camera cam)
        {
            if (!_skyboxPreExposure.Value || !_preExposure.Value || !_autoExposure.Value) return;

            Material sky = RenderSettings.skybox;
            if (sky == null || !sky.HasProperty("_Exposure")) return;

            if (!_skyboxBaseline.TryGetValue(sky, out float baseExposure))
            {
                baseExposure = sky.GetFloat("_Exposure");
                _skyboxBaseline[sky] = baseExposure;
                Logger.LogInfo($"Skybox '{sky.name}' stock _Exposure = {baseExposure:F3}.");
            }

            // Require an unobstructed central view of dark sky. Darkness
            // from looking into the hull or at night terrain is insufficient.
            var fwd=cam.transform.forward;
            float open=1f;
            foreach (var body in _model.Reports)
            {
                if (body.AngRadDeg<3f || body.Direction.sqrMagnitude<1e-6f) continue;
                float edge=Vector3.Angle(fwd,body.Direction)-body.AngRadDeg;
                open=Mathf.Min(open,Mathf.Clamp01(edge/18f));
            }
            float sun=0f;
            if (_model.StarDir.sqrMagnitude>1e-6f)
                sun=Mathf.Clamp01((cam.fieldOfView*.65f-Vector3.Angle(fwd,_model.StarDir))/15f)
                    * Mathf.Clamp01(_model.EclipseFactor);
            _starBoost=_nightVision.Step(_exposure.UsingMeasured?_darkFraction:0f,
                open,sun,Time.deltaTime,0f);
            float skyScale=SkyAdaptation.LimitedGain(_renderScale,SceneCeiling,_starBoost);
            float exp=Mathf.Clamp(_liveSkyExp ?? _skyboxContrastExp.Value,1f,6f);
            float physScale=skyScale<1f ? Mathf.Pow(skyScale,exp) : skyScale;
            sky.SetFloat("_Exposure",baseExposure*physScale*Probe.Scale(Probe.Channel.Skybox));
        }

        // The stock probe is the skybox convolved to SH -- and the game
        // swaps the skybox per body. Captured once and held, it is a probe
        // of whichever sky happened to be up when Radiance armed, which on
        // any other world is the wrong colour AND the wrong brightness. The
        // ratio against the game's ambient curve was then extrapolating
        // between two different planets' curves, which is where the
        // instability came from.
        //
        // Custom mode stops Unity maintaining that probe, so re-reading it
        // means handing the environment back for one frame:
        // DynamicGI.UpdateEnvironment forces the convolution, and nothing
        // in the game contests that call.
        private void RecaptureBaseline()
        {
            Material sky = RenderSettings.skybox;

            bool skyChanged = sky != _baselineSkybox;
            bool drifted = false;
            if (_stockAmbientIntensity > 1e-4f && _gameAmbientIntensity > 0f)
            {
                float ratio = _gameAmbientIntensity / _stockAmbientIntensity;
                drifted = ratio > 2f || ratio < 0.5f;
            }

            if (!skyChanged && !drifted) return;

            AmbientMode previous = RenderSettings.ambientMode;
            float previousIntensity = RenderSettings.ambientIntensity;

            RenderSettings.ambientMode = AmbientMode.Skybox;
            if (_gameAmbientIntensity > 0f)
                RenderSettings.ambientIntensity = _gameAmbientIntensity;

            DynamicGI.UpdateEnvironment();

            _baselineProbe = RenderSettings.ambientProbe;
            _baselineSkybox = sky;
            _stockAmbientIntensity = RenderSettings.ambientIntensity;
            _trackSmoothed = 1f;
            _recaptures++;

            RenderSettings.ambientMode = previous;
            RenderSettings.ambientIntensity = previousIntensity;

            Logger.LogInfo($"Ambient baseline recaptured ({(skyChanged ? "skybox changed" : "drifted")}): " +
                           $"skybox='{(sky != null ? sky.name : "<none>")}' " +
                           $"intensity={_stockAmbientIntensity:F3}");
        }

        // Legacy-terrain worlds hand the probe straight to the ground, so
        // until the probe is right for that case they keep the stock one.
        private bool SkipProbeHere()
        {
            if (!_skipProbeOnLegacy.Value) return false;
            return _binding.ActiveTerrainSystem == "Legacy";
        }

        private bool _ambientHandedBack;

        private void RestoreStockAmbient()
        {
            if (!_baselineCaptured || _ambientHandedBack) return;

            RenderSettings.ambientMode = _stockAmbientMode;
            if (_stockAmbientIntensity >= 0f)
                RenderSettings.ambientIntensity = _stockAmbientIntensity;

            _ambientHandedBack = true;
            Logger.LogInfo($"Ambient handed back to the game " +
                           $"(terrain system '{_binding.ActiveTerrainSystem}').");
        }

        private bool ShineEnabled => _planetshine.Value && _liveShine && Probe.Active(Probe.Channel.Planetshine);

        private SphericalHarmonicsL2 ReflectedLight()
        {
            return ShineEnabled ? _model.Planetshine : default(SphericalHarmonicsL2);
        }

        private void ApplyProbe()
        {
            if (_ambientHandedBack)
            {
                _ambientHandedBack = false;
                Logger.LogInfo("Ambient probe taken back over.");
            }

            RecaptureBaseline();

            SphericalHarmonicsL2 probe = ReflectedLight();
            if (!_planetshineOnly.Value)
            {
                // The captured probe already has the game's ambientIntensity
                // baked into it -- in Skybox mode the engine folds it in when
                // it convolves the cubemap. So tracking the curve is a ratio
                // against the value in force at capture time, not a multiply.
                float track = 1f;
                if (_ambientPatched && _stockAmbientIntensity > 1e-4f && _gameAmbientIntensity > 0f)
                    track = _gameAmbientIntensity / _stockAmbientIntensity;

                // The game refreshes its ambient on a timer, so the ratio
                // arrives as a step. Eased, or the sky ambient visibly jumps
                // once a second.
                if (_trackSmoothed <= 0f) _trackSmoothed = track;
                _trackSmoothed = Mathf.Lerp(_trackSmoothed, track,
                                            1f - Mathf.Exp(-Time.deltaTime / 0.35f));

                probe += _baselineProbe * (Mathf.Max(0f, _skyGain.Value) * _trackSmoothed
                                           * Probe.Scale(Probe.Channel.SkyAmbient));
            }

            // The probe carries a stock-unit term (the captured sky) and a
            // physical one (planetshine). Exposing the sum is right for both:
            // at the reference exposure the gain is 1 and the sky is
            // untouched, and as the scene brightens they stop down together.
            if (_preExposure.Value && _autoExposure.Value) probe *= _renderScale;

            RenderSettings.ambientProbe = probe;

            if (RenderSettings.ambientMode != AmbientMode.Custom)
                RenderSettings.ambientMode = AmbientMode.Custom;

            // The probe carries the magnitude, so the intensity multiplier
            // has to be neutral. Whether Unity applies it to a custom probe
            // at all is version-dependent; pinning it to 1 makes the
            // question moot instead of researched.
            if (_pinAmbientIntensity.Value && Mathf.Abs(RenderSettings.ambientIntensity - 1f) > 1e-4f)
                RenderSettings.ambientIntensity = 1f;
        }

        private float? _directWithoutLocalShadow;
        private void ApplyStarLight()
        {
            _directWithoutLocalShadow=null;
            Light l = _binding.StarLight;
            if (l == null) return;

            if (_solo || !Probe.Active(Probe.Channel.StarLight)) { l.intensity = 0f; return; }

            bool drive = _driveStarIntensity.Value;
            bool preExpose = _preExposure.Value && _autoExposure.Value;
            bool eclipse = _applyEclipse.Value;

            if (!drive && !preExpose && !eclipse) return;

            // Scaling the game's own value requires knowing what it was.
            // Without the patch the only readable number is the one WE wrote
            // last frame, and multiplying that again every frame is the
            // compounding decay from Dynamic Sky 0.2.0 in a new costume.
            if (!drive && _stockStarIntensity < 0f) return;

            // Physical irradiance times the exposure. Whatever the physical
            // number is -- 1, 200, a million -- what reaches the renderer is
            // the exposed slice of it, which stays in range by construction.
            float target = (drive ? _starIrradianceNow : _stockStarIntensity) * _renderScale;

            // Driving the intensity means owning the day/night ramp too --
            // the game's curve was the only thing turning the light down at
            // night, and a constant would leave the night side in full sun.
            // The umbra term does that job, and does it geometrically.
            float shade = (eclipse || drive) ? _model.EclipseFactor : 1f;

            if (eclipse || drive) _directWithoutLocalShadow=target*_model.ExternalEclipse;
            l.intensity = target * shade;
        }

        // The camera that draws the sky: the one clearing to Skybox with
        // the lowest depth. Camera.main is the wrong question here -- the
        // first-person rig swaps cameras in and out on view change.
        private Camera ResolveCamera()
        {
            if (_cachedCameraFrame == Time.frameCount && _cachedCamera != null)
                return _cachedCamera;

            int count = Camera.allCamerasCount;
            if (_cameraBuffer.Length < count) _cameraBuffer = new Camera[count + 4];
            Camera.GetAllCameras(_cameraBuffer);

            Camera best = null;
            for (int i = 0; i < count; i++)
            {
                Camera c = _cameraBuffer[i];
                if (c == null || !c.isActiveAndEnabled || c.targetTexture != null || c.cameraType != CameraType.Game) continue;

                if (best == null) { best = c; continue; }

                bool cSky = c.clearFlags == CameraClearFlags.Skybox;
                bool bSky = best.clearFlags == CameraClearFlags.Skybox;
                if (cSky && !bSky) best = c;
                else if (cSky == bSky && c.depth < best.depth) best = c;
            }

            _cachedCamera = best;
            _cachedCameraFrame = Time.frameCount;
            return best;
        }

        // ---------------------------------------------------------------
        // Seeing it work
        // ---------------------------------------------------------------
        // A lighting model that changes nothing you can point at is
        // indistinguishable from a lighting model that is not running. The
        // overlay answers "is it alive and what does it think it sees";
        // the sphere answers "is the light actually arriving, and from
        // where". The sphere is the more useful of the two: it is lit by
        // nothing but the ambient probe and the star, so if its shaded
        // side glows in a planet's colour then planetshine is reaching
        // real geometry -- and if the sphere lights up while the ship does
        // not, the ship's shaders are not reading the probe, which is a
        // different bug entirely and one worth knowing about early.
        private void EnsureSphere(Camera cam)
        {
            if (!_showSphere.Value)
            {
                if (_probeSphere != null) { Destroy(_probeSphere); _probeSphere = null; }
                return;
            }

            if (_probeSphere == null)
            {
                Shader sh = Shader.Find("Standard")
                            ?? Shader.Find("Legacy Shaders/Diffuse")
                            ?? Shader.Find("Diffuse");
                if (sh == null)
                {
                    Logger.LogWarning("No lit shader available for the probe sphere.");
                    _showSphere.Value = false;
                    return;
                }

                _probeSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                _probeSphere.name = "RadianceProbeSphere";

                Collider col = _probeSphere.GetComponent<Collider>();
                if (col != null) Destroy(col);

                var mat = new Material(sh) { color = Color.white };
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);

                MeshRenderer mr = _probeSphere.GetComponent<MeshRenderer>();
                mr.material = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;

                // Whatever layer this camera actually draws, so it cannot be
                // culled into invisibility.
                _probeSphere.layer = LowestLayer(cam.cullingMask);
                Logger.LogInfo($"Probe sphere up: shader '{sh.name}', layer {_probeSphere.layer}.");
            }

            Transform t = _probeSphere.transform;
            Transform c = cam.transform;
            t.position = c.position + c.forward * 2f + c.right * 0.6f - c.up * 0.35f;
            t.localScale = Vector3.one * Mathf.Max(0.01f, _sphereSize.Value);
        }

        private static int LowestLayer(int mask)
        {
            for (int i = 0; i < 32; i++)
                if ((mask & (1 << i)) != 0) return i;
            return 0;
        }

        // Built once a frame; OnGUI runs several times per frame and must
        // not be allocating strings on each of them.
        private void BuildOverlay()
        {
            BodyReport top = _model.Reports.Count > 0 ? _model.Reports[0] : default(BodyReport);

            _overlayText =
                $"RADIANCE {Info.Metadata.Version} armed={_armed}  ambient={(_driveAmbient ? "on" : "OFF")}" +
                $"{_conflictNote}  " +
                $"exposure={(_graderPatched && _autoExposure.Value ? "on" : "off")}\n" +
                $"star  sun01={_binding.Sun01:F2}  eclipse={_model.EclipseFactor:F2}  " +
                $"stock={_stockStarIntensity:F2}\n" +
                $"body  {(_model.Reports.Count > 0 ? top.Name : "<none>")}  " +
                $"[{(_model.Reports.Count > 0 ? top.TerrainSystem : "-")}]  " +
                $"angRad={top.AngRadDeg:F1}deg  E={top.Irradiance:F4}  " +
                $"L={top.MeanRadiance:F4}\n" +
                $"      tint=({top.Tint.r:F2},{top.Tint.g:F2},{top.Tint.b:F2})  " +
                $"shadow={top.ShadowFactor:F2}  bodies={_model.BodiesConsidered}\n" +
                $"meter body={_exposure.BodyTerm:F4} star={_exposure.StarTerm:F4} " +
                $"hull={_exposure.VesselTerm:F4} sky={_exposure.SkyTerm:F4}\n" +
                $"L  predicted={_exposure.PredictedLuminance:F4}  measured=" +
                $"{(_measuredLuminance >= 0f ? _measuredLuminance.ToString("F4") : "--")}" +
                $"{(_exposure.UsingMeasured ? " (metering)" : "")}  " +
                $"ratio={(_measuredLuminance > 0f ? (_exposure.PredictedLuminance / _measuredLuminance) : 0f):F2}\n" +
                $"frame {_sourceFormat} {_sourceW}x{_sourceH}  max={_measuredMax:F2}  " +
                $"p99={_measuredP99:F2}  over1={_measuredOverOne * 100f:F1}%  " +
                $"clip={_measuredClipped * 100f:F1}% sky={_starBoost:F1}x\n" +
                $"planet mats={(_planetLighting != null ? _planetLighting.TrackedMaterials : 0)} " +
                $"terrain={(_planetLighting != null ? _planetLighting.TerrainMaterials : 0)} " +
                $"skipped={(_planetLighting != null ? _planetLighting.SkippedFrames : 0)} " +
                $"props={(_planetLighting != null ? _planetLighting.DrivenProperties : 0)}" +
                $"+{(_planetLighting != null ? _planetLighting.AmbientProperties : 0)}amb " +
                $"scale={(_planetLighting != null ? _planetLighting.LastScale : 0f):G3} " +
                $"night={(_planetLighting != null ? _planetLighting.LastAmbient : -1f):G3}  " +
                $"hdr={(_desktop != null ? "desktop" : "off")}  " +
                $"atmo={(_atmosphere != null && _atmosphere.Instances > 0 ? $"{_atmosphere.LastValue:G3}/{_atmosphere.StockValue:F2}" : "-")}  " +
                $"esun={(_atmosphere != null && _atmosphere.LastESun >= 0f ? $"{_atmosphere.LastESun:G4}/{_atmosphere.StockESun:F0}" : "-")}\n" +
                $"tone  {(_tonemapWanted && _tonemap != null && _tonemap.Ready ? $"on {_tonemap.Size}^3 w={_tonemapWhite:F1} s={_tonemapStrength:F2}" : "off")}  " +
                $"bloom={(_bloomWanted && _bloom != null && _bloom.Available ? $"{_bloomIntensity:F2} D3D11 {_bloom.State}" : "off")}\n" +
                $"amb   sky={Lum(BaselineLuminance()) * _trackSmoothed * _renderScale:F5} " +
                $"shine={Lum(ShineLuminance()):F5} ratio={ShineRatio():F4} " +
                $"terrain={_binding.ActiveTerrainSystem} body={_binding.ActiveBodyName}" +
                $"{(_ambientHandedBack ? " (probe handed back)" : "")}\n" +
                $"PROBE {Probe.Status}\n" +
                $"fog   {(RenderSettings.fog ? $"ON {RenderSettings.fogMode} lum={Lum(RenderSettings.fogColor):F4}" : "off")}" +
                $"{(RenderSettings.fog ? $" d={RenderSettings.fogDensity:G3} " +
                                          $"{RenderSettings.fogStartDistance:F0}-{RenderSettings.fogEndDistance:F0}m" : "")}\n" +
                $"sky   skybox={SkyboxExposureNow():F4}  sgt=" +
                $"{(_sky != null && _sky.Resolved ? $"{_sky.LiveBrightness:F4}/{_sky.StockBrightness:F2}" : "not found")}\n" +
                $"star  E={_starIrradianceNow:F3}  falloff={DistanceFalloff():F3}  " +
                $"d={(_model.StarDistance > 0f ? _model.StarDistance / 1000f : -1f):F0}km" +
                $"{(_solo ? "   [SOLO]" : "")}\n" +
                $"limits {Limits()}\n" +
                $"gain{(_holdGain ? " HOLD" : "")}  {_exposure.Gain:F4}x ({_exposure.GainStops:F1} stops)  " +
                $"{(_preExposure.Value ? "PRE" : "post")}  render={_renderScale:F4}\n" +
                $"adapted={_exposure.AdaptedLuminance:F4}  EV={_exposure.EV:F2}  " +
                $"comp={(-_bias):+0.00;-0.00} stops  dominant={_exposure.Dominant}";
        }

        // Anything currently pinned against a limit. If the picture stops
        // responding while the numbers keep moving, the answer is here.
        // What the skybox material is actually holding right now, as
        // opposed to what we believe we wrote to it.
        private float SkyboxExposureNow()
        {
            Material sky = RenderSettings.skybox;
            return sky != null && sky.HasProperty("_Exposure") ? sky.GetFloat("_Exposure") : -1f;
        }

        private static readonly Vector3[] OneUp = { Vector3.up };
        private readonly Color[] _oneResult = new Color[1];

        private Color BaselineLuminance()
        {
            _baselineProbe.Evaluate(OneUp, _oneResult);
            return _oneResult[0];
        }

        // The planetshine half on its own, before the sky is added to it.
        private Color ShineLuminance()
        {
            SphericalHarmonicsL2 shine = _model.Planetshine;
            shine.Evaluate(OneUp, _oneResult);
            return _oneResult[0];
        }

        private string Limits()
        {
            var hit = new List<string>();

            if (_exposure.GainAtMin) hit.Add($"GAIN-MIN({_minGain.Value:G3})");
            if (_exposure.GainAtMax) hit.Add($"GAIN-MAX({SceneCeiling:G3})");
            if (Mathf.Abs(_bias) >= BiasLimit - 0.01f) hit.Add($"COMP-MAX({BiasLimit:F0})");
            if (_atmosphere != null && _atmosphere.AtFloor) hit.Add("ATMO-FLOOR");
            if (_planetLighting != null && _planetLighting.FalloffClamped) hit.Add("FALLOFF");
            if (_measuredClipped > 0.02f) hit.Add($"CLIP {_measuredClipped * 100f:F0}%");

            return hit.Count == 0 ? "none" : string.Join(" ", hit.ToArray());
        }

        private void OnGUI()
        {
            if (!_enabled.Value) return;
#if SCREENSHOT_BUILD
            if (_stockPhoto) return;
#endif
            if (Event.current.type == EventType.Repaint && Time.realtimeSinceStartup < _hdrNoticeUntil)
                DrawHdrNotice();
            if (!_clean && Event.current.type == EventType.Repaint && (_airView!=0 || Time.realtimeSinceStartup < _airNotice))
                DrawAirNotice();
            if (!_showOverlay.Value || _clean) return;

            if (_overlayStyle == null)
            {
                _overlayStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 12,
                    alignment = TextAnchor.UpperLeft,
                    wordWrap = false
                };
                _overlayStyle.normal.textColor = Color.white;
            }

            GUI.Box(new Rect(8f, 8f, 500f, 312f), GUIContent.none);
            GUI.Label(new Rect(14f, 12f, 490f, 306f), _overlayText, _overlayStyle);
        }

        private void OnDestroy()
        {
            RestoreExternalHud();
            _gradeLive = false;
            _meterWanted = false;
            Probe.Restore();
            if (_probeSphere != null) { Destroy(_probeSphere); _probeSphere = null; }
            if (_meterRT != null) { _meterRT.Release(); Destroy(_meterRT); _meterRT = null; }

            if (_baselineCaptured)
            {
                RenderSettings.ambientMode = _stockAmbientMode;
                RenderSettings.ambientProbe = _baselineProbe;
                if (_stockAmbientIntensity >= 0f)
                    RenderSettings.ambientIntensity = _stockAmbientIntensity;
            }

            Light l = _binding != null ? _binding.StarLight : null;
            if (l != null && _stockStarIntensity >= 0f) l.intensity = _stockStarIntensity;

            if (_planetLighting != null) _planetLighting.Restore();
            if (_atmosphere != null) _atmosphere.Restore();
            if (_sky != null) _sky.Restore(_binding);
            if (_fog != null) _fog.Restore();
            RestoreAirRush();

            _bloomWanted = false;
            if (_bloom != null) { _bloom.Dispose(); _bloom = null; }

            if (_tonemap != null && _graderType != null)
            {
                _tonemap.Restore(GameBinding.FindLive(_graderType));
                _tonemapWanted = false;
            }

            foreach (var kv in _skyboxBaseline)
                if (kv.Key != null) kv.Key.SetFloat("_Exposure", kv.Value);
            _skyboxBaseline.Clear();


            StopDesktop();

            if (_harmony != null)
            {
                try { _harmony.UnpatchSelf(); }
                catch (Exception e) { Logger.LogWarning($"Unpatch failed: {e.Message}"); }
                _harmony = null;
            }

            if (_instance == this) _instance = null;
        }

        // ---------------------------------------------------------------
        // Diagnostics
        // ---------------------------------------------------------------
        private static readonly Vector3[] MeterDirs =
        {
            Vector3.up, Vector3.down, Vector3.forward, Vector3.back, Vector3.right, Vector3.left
        };
        private readonly Color[] _meterResults = new Color[6];

        private void Dump()
        {
            Logger.LogInfo($"=========== RADIANCE {Info.Metadata.Version} MODEL ===========");
            Logger.LogInfo($"armed={_armed} ambientAdapter={_driveAmbient} " +
                           $"eclipseAdapter={(_starPatched && _applyEclipse.Value)}");
            Logger.LogInfo($"types: sun={Name(_binding.SunType)} atmo={Name(_binding.AtmoType)} " +
                           $"body={Name(_binding.BodyType)} env={Name(_binding.EnvType)} " +
                           $"colours={Name(_binding.ColourType)}");

            Logger.LogInfo("--- Star ---");
            Logger.LogInfo($"  direction=({_model.StarDir.x:F2},{_model.StarDir.y:F2}," +
                           $"{_model.StarDir.z:F2}) sun01={_binding.Sun01:F3} " +
                           $"sunUp={_model.SunUp:F3}");
            Logger.LogInfo($"  light={(_binding.StarLight != null ? _binding.StarLight.name : "<none>")} " +
                           $"stock={_stockStarIntensity:F3} live=" +
                           $"{(_binding.StarLight != null ? _binding.StarLight.intensity : -1f):F3} " +
                           $"eclipse={_model.EclipseFactor:F3}");

            Logger.LogInfo($"--- Bodies ({_model.BodiesConsidered} considered) ---");
            foreach (BodyReport r in _model.Reports)
            {
                Logger.LogInfo($"  '{r.Name}' [{r.Index}] d={r.Distance / 1000f:F0}km " +
                               $"r={r.Radius / 1000f:F0}km angRad={r.AngRadDeg:F2}deg");
                Logger.LogInfo($"      irradiance={r.Irradiance:F5} lit={r.LitFraction:F3} " +
                               $"shadow={r.ShadowFactor:F3} " +
                               $"tint=({r.Tint.r:F2},{r.Tint.g:F2},{r.Tint.b:F2})");
            }

            Logger.LogInfo("--- Exposure ---");
            Logger.LogInfo($"  metered: body={_exposure.BodyTerm:F5} star={_exposure.StarTerm:F5} " +
                           $"hull={_exposure.VesselTerm:F5} sky={_exposure.SkyTerm:F5}");
            Logger.LogInfo($"  scene L={_exposure.SceneLuminance:F5} " +
                           $"adapted={_exposure.AdaptedLuminance:F5} EV={_exposure.EV:F2} " +
                           $"dominant={_exposure.Dominant}");
            Logger.LogInfo($"  mode={(_preExposure.Value ? "PRE-EXPOSURE (lights scaled)" : "post (frame scaled)")} " +
                           $"renderScale={_renderScale:F5} stops={_exposure.GainStops:F2}");
            Logger.LogInfo($"  gain={_exposure.Gain:F3}x -> grader Brightness=" +
                           $"{_gradeBrightness:F3} (patched={_graderPatched}, live={_gradeLive})");
            Logger.LogInfo($"  frame solid angle={_exposure.FrameSolidAngle:F3} sr");
            Logger.LogInfo($"  predicted={_exposure.PredictedLuminance:F5} " +
                           $"measured={_measuredLuminance:F5} " +
                           (_measuredLuminance > 0f
                               ? $"ratio={_exposure.PredictedLuminance / _measuredLuminance:F3} "
                               : "(no reading) ") +
                           (_meterUnsupported ? "[async readback unsupported]" : ""));
            Logger.LogInfo($"  star irradiance={_starIrradianceNow:F4} " +
                           $"falloff={DistanceFalloff():F4} " +
                           $"star='{_model.StarBodyName}' d=" +
                           $"{(_model.StarDistance > 0f ? _model.StarDistance / 1000f : -1f):F0}km");
            if (_planetLighting != null)
            {
                Logger.LogInfo("--- Planet properties being driven ---");
                _planetLighting.Report(line => Logger.LogInfo(line));
            }

            _tracePlanets = true;      // next apply tick records per-body numbers
            if (_planetLighting != null && _planetLighting.Trace.Count > 0)
            {
                Logger.LogInfo("--- Distant body scaling (previous tick) ---");
                foreach (string line in _planetLighting.Trace) Logger.LogInfo(line);
            }
            Logger.LogInfo($"  reference distance={ReferenceDistanceM() / 1000f:F0}km");
            Logger.LogInfo($"  distant bodies: {(_planetLighting != null ? _planetLighting.TrackedMaterials : 0)} " +
                           $"materials, {(_planetLighting != null ? _planetLighting.DrivenProperties : 0)} " +
                           $"properties written last tick, latest '" +
                           $"{(_planetLighting != null ? _planetLighting.LastProperty : "-")}'");
            Logger.LogInfo($"  HDR: {(_desktop != null ? "desktop stack active" : "off")}");
            Material skyMat = RenderSettings.skybox;
            Logger.LogInfo($"  skybox material: " +
                           $"{(skyMat != null ? $"'{skyMat.name}' shader='{skyMat.shader.name}' " +
                                                 $"_Exposure={SkyboxExposureNow():F4}" : "<none>")}");
            Logger.LogInfo($"  SGT sky layer: " +
                           (_sky != null && _sky.Resolved
                               ? $"brightness '{_sky.BrightnessName}' {_sky.StockBrightness:F3} -> " +
                                 $"{_sky.LiveBrightness:F4}, exposure field '{_sky.ExposureName}'"
                               : "not resolved"));
            Probe.Dump(line => Logger.LogInfo(line), _binding.StarLight);
            Logger.LogInfo($"  fog: enabled={RenderSettings.fog} mode={RenderSettings.fogMode} " +
                           $"colour={RenderSettings.fogColor} (luminance " +
                           $"{Lum(RenderSettings.fogColor):F4}) stock={FogLighting.Stock}");
            Logger.LogInfo($"       density={RenderSettings.fogDensity:G4} " +
                           $"start={RenderSettings.fogStartDistance:F0}m " +
                           $"end={RenderSettings.fogEndDistance:F0}m " +
                           $"patched={(_fog != null && _fog.Patched)}");
            Logger.LogInfo($"       camera far clip=" +
                           $"{(ResolveCamera() != null ? ResolveCamera().farClipPlane : -1f):F0}m");
            Logger.LogInfo($"  limits binding: {Limits()}");
            Logger.LogInfo($"  atmosphere: {(_atmosphere != null ? _atmosphere.Instances : 0)} instance(s), " +
                           $"m_hdrExposure {(_atmosphere != null ? _atmosphere.StockValue : -1f):F3} -> " +
                           $"{(_atmosphere != null ? _atmosphere.LastValue : -1f):G4}, " +
                           $"updateStep {(_atmosphere != null ? _atmosphere.StockStep : -1f):F3} -> " +
                           $"{(_atmosphereEveryFrame.Value ? "0 (every frame)" : "stock")}, " +
                           $"m_ESun {(_atmosphere != null ? _atmosphere.StockESun : -1f):F1} -> " +
                           $"{(_atmosphere != null ? _atmosphere.LastESun : -1f):G4}");
            Logger.LogInfo($"  frame handed to the grader: {_sourceFormat} {_sourceW}x{_sourceH}");
            Logger.LogInfo($"  Histogram={_histLight:F5} weightedDark={_darkFraction:P1} skyBoost={_starBoost:F2}x captureScale={_measuredScale:F6}");
            Logger.LogInfo($"  measured mean={_measuredLuminance:F4} max={_measuredMax:F4} " +
                           $"p99={_measuredP99:F4} over 1.0={_measuredOverOne * 100f:F2}% " +
                           $"pinned at white={_measuredClipped * 100f:F2}%");
            Logger.LogInfo(_measuredMax > 1.01f
                ? "  -> there IS content above white; exposure has something to recover."
                : "  -> nothing above white in this frame. Either HDR is not reaching the " +
                  "grader (check the format above), or the shaders saturate before it.");
            Logger.LogInfo($"  bloom: {(_bloom != null && _bloom.Available ? $"D3D11 threshold={_threshold:F2} knee={_knee:F2}" : "unavailable")}");
            LogBlitShaders();
            DumpPlanetShaderProperties();

            Logger.LogInfo("--- Ambient ---");
            Logger.LogInfo($"  mode={RenderSettings.ambientMode} " +
                           $"live intensity={RenderSettings.ambientIntensity:F3}");
            Logger.LogInfo($"  captured at {_stockAmbientIntensity:F3}, game now wants " +
                           $"{_gameAmbientIntensity:F3} " +
                           (_ambientPatched ? "(tracked)" : "(NOT tracked -- frozen)"));
            LogProbe("  stock probe", _baselineProbe);
            LogProbe("  planetshine", _model.Planetshine);
            LogProbe("  live probe", RenderSettings.ambientProbe);
            Logger.LogInfo("=========== END ===========");
        }

        // The light meter. A probe is six numbers per band and unreadable
        // as coefficients, so evaluate it along the axes instead: this is
        // what a matte white sphere would show, which is the only way to
        // tell whether planetshine is arriving from the right side.
        private void LogProbe(string label, SphericalHarmonicsL2 sh)
        {
            sh.Evaluate(MeterDirs, _meterResults);
            Logger.LogInfo($"{label}: " +
                           $"up={Lum(_meterResults[0]):F4} down={Lum(_meterResults[1]):F4} " +
                           $"fwd={Lum(_meterResults[2]):F4} back={Lum(_meterResults[3]):F4} " +
                           $"right={Lum(_meterResults[4]):F4} left={Lum(_meterResults[5]):F4}");
        }

        private static float Lum(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

        // If the grader turns out to saturate internally, the fallback is to
        // expose BEFORE it -- a prefix that swaps `source` for a
        // pre-multiplied copy. That needs a material to blit through, and a
        // build only contains the shaders it shipped with. Report which of
        // the usual candidates actually exist here, so that decision is made
        // on facts rather than hope.
        private void LogBlitShaders()
        {
            string[] candidates =
            {
                "Hidden/BlitCopy", "Sprites/Default", "UI/Default", "Unlit/Texture",
                "Unlit/Transparent", "Legacy Shaders/Transparent/Diffuse", "Standard",
                // Additive blending is what a bloom composite needs, and a
                // build only contains the shaders it shipped with.
                "Particles/Additive", "Legacy Shaders/Particles/Additive",
                "Mobile/Particles/Additive", "Particles/Standard Unlit",
                "Hidden/Internal-GUITextureBlit"
            };

            var found = new List<string>();
            foreach (string name in candidates)
                if (Shader.Find(name) != null) found.Add(name);

            Logger.LogInfo("  blit/bloom shaders available: " +
                           (found.Count > 0 ? string.Join(", ", found.ToArray()) : "<none>"));
        }

        // The terrain does not read the ambient probe -- the ProceduralPlanets
        // shaders carry their own lighting inputs -- so the next lever after
        // the star light is whatever they call theirs. Rather than guess the
        // names, ask the shader: Unity exposes the property table at runtime.
        private void DumpPlanetShaderProperties()
        {
            Material found = null;
            foreach (Material mat in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (mat == null || mat.shader == null) continue;
                if (!mat.shader.name.StartsWith("ProceduralPlanets/")) continue;
                found = mat;
                break;
            }

            if (found == null)
            {
                Logger.LogInfo("--- Planet shader ---  no ProceduralPlanets material loaded.");
                return;
            }

            Shader sh = found.shader;
            Logger.LogInfo($"--- Planet shader '{sh.name}' (via '{found.name}') ---");

            // Every scalar, unfiltered. The matcher's keyword list is a
            // guess, and a night side that stays lit is exactly the case
            // where the property it wants is named something the guess never
            // considered.
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                string name = sh.GetPropertyName(i);
                ShaderPropertyType type = sh.GetPropertyType(i);
                if (type != ShaderPropertyType.Float && type != ShaderPropertyType.Range
                    && type != ShaderPropertyType.Color && type != ShaderPropertyType.Vector)
                    continue;
                string value = type == ShaderPropertyType.Float || type == ShaderPropertyType.Range
                    ? found.GetFloat(name).ToString("F4")
                    : type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector
                        ? found.GetVector(name).ToString("F3")
                        : "<" + type + ">";

                Logger.LogInfo($"    {name} = {value}");
            }
        }

        private static string Name(Type t) => t != null ? t.Name : "<none>";
    }
}
