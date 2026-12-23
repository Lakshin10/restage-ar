// ReStage: applies AR light estimation to the scene (main light intensity + color temperature, ambient light / SH),
// sets up a shadow-casting main light for furniture contact shadows, environment probes and occlusion.
// Note: ARKit world tracking estimates ambient intensity and color temperature only; main light direction is only
// available with face tracking, so the main light keeps a fixed, mostly overhead direction.
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ReStage
{
    public class ARLightingController : MonoBehaviour
    {
        public Light mainLight;
        public bool useLightEstimation = true;
        public bool enableOcclusion = true;
        public bool enableEnvironmentProbes = true;
        public float intensityScale = 1.0f;
        public Vector3 lightEuler = new Vector3(65f, 30f, 0f);

        ARCameraManager m_CamMgr;
        public float? Brightness { get; private set; }
        public float? ColorTemperature { get; private set; }

        public void Init(ARCameraManager camMgr, Transform originRoot)
        {
            m_CamMgr = camMgr;
            if (mainLight == null)
            {
                foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional) { mainLight = l; break; }
            }
            if (mainLight == null)
            {
                var go = new GameObject("ReStage Main Light");
                mainLight = go.AddComponent<Light>();
                mainLight.type = LightType.Directional;
            }
            mainLight.transform.rotation = Quaternion.Euler(lightEuler);
            mainLight.shadows = LightShadows.Soft;
            mainLight.shadowStrength = 0.65f;
            mainLight.intensity = 1f;
            GraphicsSettings.lightsUseLinearIntensity = true;
            GraphicsSettings.lightsUseColorTemperature = true;

            if (m_CamMgr != null)
            {
                // ARKit (world tracking): only ambient intensity + color. Requesting more (e.g. MainLightDirection) can make
                // ARKit pick a face-tracking configuration, i.e. the front camera.
                bool ios = Application.platform == RuntimePlatform.IPhonePlayer;
                m_CamMgr.requestedLightEstimation = !useLightEstimation ? LightEstimation.None :
                    ios ? (LightEstimation.AmbientIntensity | LightEstimation.AmbientColor)
                        : (LightEstimation.AmbientIntensity | LightEstimation.AmbientColor | LightEstimation.AmbientSphericalHarmonics | LightEstimation.MainLightDirection | LightEstimation.MainLightIntensity);
                m_CamMgr.frameReceived += OnFrame;
                RequestBackgroundBeforeOpaques(m_CamMgr);

                if (enableOcclusion)
                {
                    var occ = m_CamMgr.GetComponent<AROcclusionManager>();
                    if (occ == null) occ = m_CamMgr.gameObject.AddComponent<AROcclusionManager>();
                    occ.requestedHumanStencilMode = HumanSegmentationStencilMode.Fastest;
                    occ.requestedHumanDepthMode = HumanSegmentationDepthMode.Fastest;
                    occ.requestedEnvironmentDepthMode = EnvironmentDepthMode.Fastest;   // LiDAR devices
                    occ.requestedOcclusionPreferenceMode = OcclusionPreferenceMode.PreferEnvironmentOcclusion;
                }
            }
            if (enableEnvironmentProbes && originRoot != null && originRoot.GetComponent<AREnvironmentProbeManager>() == null)
            {
                var probes = originRoot.gameObject.AddComponent<AREnvironmentProbeManager>();
                probes.automaticPlacementRequested = true;
                probes.environmentTextureHDRRequested = true;
            }
        }

        /// <summary>The recolor shader reads the camera image from URP's opaque texture, so the AR background must be drawn
        /// before opaques. Set by reflection so this compiles across AR Foundation 5.x/6.x; also set it in the Inspector
        /// (AR Camera Manager > Render Mode: Before Opaques).</summary>
        static void RequestBackgroundBeforeOpaques(ARCameraManager camMgr)
        {
            var bg = camMgr.GetComponent<ARCameraBackground>();
            foreach (var (target, prop) in new (object, string)[] { (camMgr, "requestedBackgroundRenderingMode"), (bg, "requestedBackgroundRenderingMode"), (bg, "requestedBackgroundRenderMode") })
            {
                if (target == null) continue;
                var p = target.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.Instance);
                if (p == null || !p.CanWrite || !p.PropertyType.IsEnum) continue;
                try
                {
                    p.SetValue(target, System.Enum.Parse(p.PropertyType, "BeforeOpaques"));
                    Debug.Log($"[ReStage] {target.GetType().Name}.{prop} = BeforeOpaques");
                    return;
                }
                catch (System.Exception e) { Debug.LogWarning($"[ReStage] could not set {prop}: {e.Message}"); }
            }
            Debug.LogWarning("[ReStage] Could not set the AR background render mode by script. Set 'Before Opaques' on the AR camera in the Inspector.");
        }

        void OnDestroy()
        {
            if (m_CamMgr != null) m_CamMgr.frameReceived -= OnFrame;
        }

        void OnFrame(ARCameraFrameEventArgs args)
        {
            if (!useLightEstimation || mainLight == null) return;
            var le = args.lightEstimation;

            float? intensity = null;
            if (le.averageIntensityInLumens.HasValue) intensity = le.averageIntensityInLumens.Value / 1000f;  // ARKit, ~1000 lm = neutral
            else if (le.averageBrightness.HasValue) intensity = le.averageBrightness.Value * 2f;            // ARCore, ~0.5 = neutral
            if (le.mainLightIntensityLumens.HasValue) intensity = le.mainLightIntensityLumens.Value / 1000f;
            Brightness = intensity;
            if (intensity.HasValue) mainLight.intensity = Mathf.Clamp(intensity.Value, 0.2f, 2.5f) * intensityScale;

            if (le.averageColorTemperature.HasValue)
            {
                ColorTemperature = le.averageColorTemperature.Value;
                mainLight.useColorTemperature = true;
                mainLight.colorTemperature = le.averageColorTemperature.Value;
                mainLight.color = Color.white;
            }
            else if (le.colorCorrection.HasValue) mainLight.color = le.colorCorrection.Value;
            if (le.mainLightColor.HasValue) mainLight.color = le.mainLightColor.Value;
            if (le.mainLightDirection.HasValue) mainLight.transform.rotation = Quaternion.LookRotation(le.mainLightDirection.Value);

            if (le.ambientSphericalHarmonics.HasValue)
            {
                RenderSettings.ambientMode = AmbientMode.Skybox;
                RenderSettings.ambientProbe = le.ambientSphericalHarmonics.Value;
            }
            else
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                Color tint = ColorTemperature.HasValue ? Mathf.CorrelatedColorTemperatureToRGB(ColorTemperature.Value) : Color.white;
                float a = Mathf.Clamp(intensity ?? 1f, 0.2f, 2f) * 0.55f;
                RenderSettings.ambientLight = tint * a;
            }
        }
    }
}
