using GaussianSplatting.Runtime;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector
{
    /// <summary>
    /// Replaces harsh pitch-black void in uncaptured skies or floor gaps with a natural
    /// sky-to-horizon-to-ground gradient backdrop (for Mesh &amp; Point Cloud scenes) or a
    /// matching ambient clear color (for 3DGS scenes where splats composite over the camera
    /// clear color before opaque geometry).
    /// </summary>
    public class SceneBackdrop : MonoBehaviour
    {
        public Color skyColor = new(0.32f, 0.56f, 0.82f, 1f);
        public Color horizonColor = new(0.76f, 0.85f, 0.93f, 1f);
        public Color groundColor = new(0.31f, 0.38f, 0.25f, 1f);
        public Color splatClearColor = new(0.54f, 0.72f, 0.88f, 1f);
        public bool useDome = true;

        GameObject domeGo;
        Material runtimeMat;
        Transform head;

        void Start()
        {
            var origin = FindFirstObjectByType<XROrigin>();
            var mainCam = origin != null ? origin.Camera : Camera.main;
            if (mainCam != null) head = mainCam.transform;

            bool hasSplat = FindFirstObjectByType<GaussianSplatRenderer>() != null;
            if (hasSplat || !useDome)
            {
                // 3DGS composites over camera.backgroundColor before opaques: set both headset & shot camera.
                if (mainCam != null)
                {
                    mainCam.clearFlags = CameraClearFlags.SolidColor;
                    mainCam.backgroundColor = splatClearColor;
                }
                foreach (var cam in FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (cam.gameObject.name.Contains("Shot Camera") || cam.gameObject.name.Contains("Preview"))
                        cam.backgroundColor = splatClearColor;
                }
                return;
            }

            // Opaque Mesh / Point Cloud scene: spawn a lightweight inverted gradient sky/ground dome.
            var template = Resources.Load<Material>("VRBackdropDome");
            var shader = template != null ? template.shader
                : (Shader.Find("VRDirector/BackdropDome") ?? Shader.Find("Universal Render Pipeline/Unlit"));
            runtimeMat = new Material(shader) { name = "SceneBackdrop_Runtime" };
            runtimeMat.SetColor("_SkyColor", skyColor);
            runtimeMat.SetColor("_HorizonColor", horizonColor);
            runtimeMat.SetColor("_GroundColor", groundColor);
            runtimeMat.SetColor("_BaseColor", horizonColor);

            domeGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            domeGo.name = "Scene Backdrop Dome";
            Destroy(domeGo.GetComponent<Collider>());
            domeGo.transform.SetParent(transform, false);
            domeGo.transform.localScale = Vector3.one * 360f;
            var r = domeGo.GetComponent<Renderer>();
            r.sharedMaterial = runtimeMat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            if (SceneLayers.Scene >= 0) domeGo.layer = SceneLayers.Scene;

            if (mainCam != null) mainCam.backgroundColor = horizonColor;
        }

        void LateUpdate()
        {
            if (domeGo != null && head != null)
                domeGo.transform.position = head.position;
        }

        void OnDestroy()
        {
            if (runtimeMat != null) Destroy(runtimeMat);
        }
    }
}
