// BetterLight - screen-space lighting for Gorilla Tag.
//
// Based on Dio's original GorillaLighting mod: https://tianjo.cc/openai/GorillaLighting
// Full credit to Dio for the original idea, effects, Stump Portrait preset and player shadows.
// This remake keeps Dio's look and controls while trimming CPU and GPU cost.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BetterLight
{
    public sealed class LightingPass : FullScreenPassRendererFeature
    {
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData data)
        {
            var camera = data.cameraData.camera;
            if (camera.cameraType == CameraType.Game && data.cameraData.renderType == CameraRenderType.Base &&
                (camera.targetTexture == null || camera.stereoEnabled || camera == Camera.main))
            {
                passIndex = data.cameraData.xr?.singlePassEnabled == true ? 1 : 0;
                base.AddRenderPasses(renderer, ref data);
            }
        }
    }

    [BepInPlugin("local.betterlight", "BetterLight", "1.0.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private const string Credit = "Based on Dio's GorillaLighting";
        private const int MaxShadowCasters = 16;
        // Players farther than this cast shadows too small to see, so they are not sent to the GPU.
        private const float ShadowCullDistance = 35f;
        // Worst-case horizontal reach of a footprint beyond its caster: height offset plus spread at 1.8 m.
        private const float FootprintReach = 0.67f;

        private static readonly int BounceId = Shader.PropertyToID("_Bounce");
        private static readonly int ReflectionId = Shader.PropertyToID("_Reflection");
        private static readonly int StepsId = Shader.PropertyToID("_Steps");
        private static readonly int BlurId = Shader.PropertyToID("_Blur");
        private static readonly int FocusId = Shader.PropertyToID("_Focus");
        private static readonly int ExposureScaleId = Shader.PropertyToID("_ExposureScale");
        private static readonly int SaturationId = Shader.PropertyToID("_Saturation");
        private static readonly int FinishId = Shader.PropertyToID("_ReferenceFinish");
        private static readonly int ShadowStrengthId = Shader.PropertyToID("_ShadowStrength");
        private static readonly int ShadowWidthId = Shader.PropertyToID("_ShadowWidth");
        private static readonly int BodyPositionsId = Shader.PropertyToID("_BodyPositions");
        private static readonly int LeftHandsId = Shader.PropertyToID("_LeftHands");
        private static readonly int RightHandsId = Shader.PropertyToID("_RightHands");
        private static readonly int ShadowColorsId = Shader.PropertyToID("_ShadowColors");
        private static readonly int CasterCountId = Shader.PropertyToID("_CasterCount");

        private readonly FieldInfo featuresField = typeof(ScriptableRenderer).GetField(
            "m_RendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly HashSet<ScriptableRenderer> renderers = new HashSet<ScriptableRenderer>();
        private ConfigEntry<bool> effects;
        private ConfigEntry<int> steps;
        private ConfigEntry<float> bounce, reflection, blur, focus, exposure, saturation, finish, shadowStrength, shadowWidth;
        private readonly Vector4[] bodyPositions = new Vector4[MaxShadowCasters];
        private readonly Vector4[] shadowColors = new Vector4[MaxShadowCasters];
        private readonly Vector4[] leftHands = new Vector4[MaxShadowCasters];
        private readonly Vector4[] rightHands = new Vector4[MaxShadowCasters];
        private VRRig[] rigs = Array.Empty<VRRig>();
        private float nextRigScan;
        private int lastCasterCount = -1;
        private bool linearColor;
        private Material material;
        private LightingPass pass;
        private bool panelOpen;
        private Rect window = new Rect(28, 28, 340, 440);
        private string status = "Waiting for a game camera";

        private void Awake()
        {
            Config.SaveOnConfigSet = false;
            effects = Config.Bind("General", "Enabled", true);
            bool freshInstall = !File.Exists(Config.ConfigFilePath) || !File.ReadAllText(Config.ConfigFilePath).Contains("[Lighting]");
            steps = Config.Bind("Lighting", "TraceSteps", 10,
                new ConfigDescription("Depth samples per ray.", new AcceptableValueRange<int>(4, 32)));
            bounce = Setting("Bounce", 0.35f, 0, 2);
            reflection = Setting("Reflections", 0.25f, 0, 1);
            blur = Setting("ApertureRadius", 0, 0, 12);
            focus = Setting("FocusMetres", 4, 0.25f, 25);
            exposure = Setting("ExposureEV", 0, -2, 2);
            saturation = Setting("Saturation", 1, 0, 2);
            finish = Setting("ReferenceFinish", 0, 0, 1);
            shadowStrength = Setting("PlayerShadowStrength", 0.78f, 0, 1);
            shadowWidth = Setting("PlayerShadowWidthMetres", 0.42f, 0.15f, 1.2f);
            if (freshInstall) ApplyReferencePreset();
            Config.Save();

            string path = Path.Combine(Path.GetDirectoryName(Info.Location), "betterlight.fx");
            var bundle = File.Exists(path) ? AssetBundle.LoadFromFile(path) : null;
            var shader = bundle ? bundle.LoadAsset<Shader>("Assets/BetterLight.shader") : null;
            if (bundle) bundle.Unload(false);
            if (!shader || !shader.isSupported || featuresField == null)
            {
                status = "Effect unavailable. Check the BepInEx log.";
                Logger.LogError($"Could not initialize lighting. Bundle: {path}, shader: {shader}, renderer field: {featuresField}");
                return;
            }
            linearColor = QualitySettings.activeColorSpace == ColorSpace.Linear;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            pass = ScriptableObject.CreateInstance<LightingPass>();
            pass.name = "BetterLight";
            pass.hideFlags = HideFlags.HideAndDontSave;
            pass.injectionPoint = FullScreenPassRendererFeature.InjectionPoint.BeforeRenderingPostProcessing;
            pass.fetchColorBuffer = true;
            pass.passMaterial = material;
            pass.Create();
            Apply();
            Config.SettingChanged += OnChanged;
            RenderPipelineManager.beginCameraRendering += OnCamera;
            Logger.LogInfo($"BetterLight loaded. {Credit}.");
        }

        // Dio's Stump Portrait preset, kept as the default look.
        private void ApplyReferencePreset()
        {
            effects.Value = true;
            finish.Value = 1;
            exposure.Value = -0.22f;
            saturation.Value = 1.20f;
            blur.Value = 7;
            focus.Value = 2.4f;
            bounce.Value = 0.10f;
            reflection.Value = 0;
            shadowStrength.Value = 0.78f;
            shadowWidth.Value = 0.42f;
            steps.Value = 8;
        }

        private ConfigEntry<float> Setting(string key, float value, float min, float max)
        {
            return Config.Bind("Lighting", key, value, new ConfigDescription(key, new AcceptableValueRange<float>(min, max)));
        }

        private void OnCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType != CameraType.Game || !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline))
                return;
            var renderer = camera.TryGetComponent<UniversalAdditionalCameraData>(out var data)
                ? data.scriptableRenderer : pipeline.scriptableRenderer;
            if (renderer == null || renderers.Contains(renderer)) return;
            var features = (List<ScriptableRendererFeature>)featuresField.GetValue(renderer);
            features.Add(pass);
            renderers.Add(renderer);
            status = "Game camera connected";
        }

        private void OnChanged(object sender, SettingChangedEventArgs args) => Apply();

        private void Apply()
        {
            material.SetFloat(BounceId, bounce.Value);
            material.SetFloat(ReflectionId, reflection.Value);
            material.SetInt(StepsId, steps.Value);
            material.SetFloat(BlurId, blur.Value);
            material.SetFloat(FocusId, focus.Value);
            material.SetFloat(ExposureScaleId, Mathf.Pow(2, exposure.Value));
            material.SetFloat(SaturationId, saturation.Value);
            material.SetFloat(FinishId, finish.Value);
            material.SetFloat(ShadowStrengthId, shadowStrength.Value);
            material.SetFloat(ShadowWidthId, shadowWidth.Value);
            pass.requirements = shadowStrength.Value > 0 || finish.Value > 0 || bounce.Value > 0 || reflection.Value > 0 || blur.Value > 0
                ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None;
            pass.SetActive(effects.Value && (pass.requirements != ScriptableRenderPassInput.None ||
                exposure.Value != 0 || saturation.Value != 1));
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            if (keyboard.f6Key.wasPressedThisFrame)
            {
                panelOpen = !panelOpen;
                if (!panelOpen) Config.Save();
            }
            if (keyboard.f7Key.wasPressedThisFrame)
            {
                effects.Value = !effects.Value;
                Config.Save();
            }
        }

        private void LateUpdate()
        {
            if (!material || !effects.Value || shadowStrength.Value <= 0) return;
            if (Time.unscaledTime >= nextRigScan)
            {
                rigs = FindObjectsByType<VRRig>(FindObjectsSortMode.None);
                nextRigScan = Time.unscaledTime + 1;
            }

            var camera = Camera.main;
            Vector3 eye = camera ? camera.transform.position : Vector3.zero;
            float cullSqr = camera ? ShadowCullDistance * ShadowCullDistance : float.PositiveInfinity;
            float width = shadowWidth.Value;
            int count = 0;
            foreach (var rig in rigs)
            {
                if (!rig || !rig.isActiveAndEnabled || !rig.mainSkin || !rig.mainSkin.enabled) continue;
                var center = rig.bodyTransform ? rig.bodyTransform.position : rig.mainSkin.bounds.center;
                if ((center - eye).sqrMagnitude > cullSqr) continue;

                Vector3 left = rig.leftHandTransform ? rig.leftHandTransform.position : center;
                Vector3 right = rig.rightHandTransform ? rig.rightHandTransform.position : center;
                // The shader skips this caster for receivers outside this horizontal radius.
                float reach = Mathf.Max(HorizontalDistance(left, center), HorizontalDistance(right, center)) + width + FootprintReach;
                var color = rig.playerColor;
                bodyPositions[count] = new Vector4(center.x, center.y, center.z, reach);
                leftHands[count] = left;
                rightHands[count] = right;
                shadowColors[count] = linearColor ? color.linear : color;
                if (++count == MaxShadowCasters) break;
            }

            if (count > 0)
            {
                material.SetVectorArray(BodyPositionsId, bodyPositions);
                material.SetVectorArray(LeftHandsId, leftHands);
                material.SetVectorArray(RightHandsId, rightHands);
                material.SetVectorArray(ShadowColorsId, shadowColors);
            }
            if (count != lastCasterCount)
            {
                material.SetInt(CasterCountId, count);
                lastCasterCount = count;
            }
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float x = a.x - b.x, z = a.z - b.z;
            return Mathf.Sqrt(x * x + z * z);
        }

        private void OnGUI()
        {
            if (panelOpen) window = GUILayout.Window(GetInstanceID(), window, DrawPanel, "BetterLight");
        }

        private void DrawPanel(int id)
        {
            GUILayout.Label(Credit);
            GUILayout.Label(status);
            effects.Value = GUILayout.Toggle(effects.Value, " Enable effects  [F7]");
            if (GUILayout.Button("Apply Stump Portrait preset (by Dio)"))
            {
                ApplyReferencePreset();
                Config.Save();
            }
            Slider("Player shadow opacity", shadowStrength);
            Slider("Player shadow radius (m)", shadowWidth);
            Slider("Reference finish", finish);
            Slider("Bounced light", bounce);
            Slider("Screen-space reflections", reflection);
            GUILayout.Label($"Ray steps     {steps.Value}");
            steps.Value = Mathf.RoundToInt(GUILayout.HorizontalSlider(steps.Value, 4, 32));
            Slider("ADOF aperture (px)", blur);
            Slider("Focus distance (m)", focus);
            Slider("Exposure (EV)", exposure);
            Slider("Saturation", saturation);
            if (GUILayout.Button("Save and close   [F6]"))
            {
                Config.Save();
                panelOpen = false;
            }
            GUI.DragWindow(new Rect(0, 0, window.width, 24));
        }

        private static void Slider(string label, ConfigEntry<float> setting)
        {
            var range = (AcceptableValueRange<float>)setting.Description.AcceptableValues;
            GUILayout.Label($"{label}     {setting.Value:0.00}");
            setting.Value = GUILayout.HorizontalSlider(setting.Value, range.MinValue, range.MaxValue);
        }

        private void OnDestroy()
        {
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            Config.SettingChanged -= OnChanged;
            Config.Save();
            if (pass)
            {
                foreach (var renderer in renderers)
                    ((List<ScriptableRendererFeature>)featuresField.GetValue(renderer)).Remove(pass);
                pass.Dispose();
                Destroy(pass);
            }
            if (material) Destroy(material);
        }
    }
}
