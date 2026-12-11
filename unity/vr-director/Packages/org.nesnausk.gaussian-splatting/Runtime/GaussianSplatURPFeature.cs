// SPDX-License-Identifier: MIT
#if GS_ENABLE_URP

#if !UNITY_6000_0_OR_NEWER
#error Unity Gaussian Splatting URP support only works in Unity 6 or later
#endif

using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.XR;

namespace GaussianSplatting.Runtime
{
    // Note: I have no idea what is the purpose of ScriptableRendererFeature vs ScriptableRenderPass, which one of those
    // is supposed to do resource management vs logic, etc. etc. Code below "seems to work" but I'm just fumbling along,
    // without understanding any of it.
    //
    // ReSharper disable once InconsistentNaming
    class GaussianSplatURPFeature : ScriptableRendererFeature
    {
        class GSRenderPass : ScriptableRenderPass
        {
            const string GaussianSplatRTName = "_GaussianSplatRT";

            const string ProfilerTag = "GaussianSplatRenderGraph";
            static readonly ProfilingSampler s_profilingSampler = new(ProfilerTag);
            static readonly int s_gaussianSplatRT = Shader.PropertyToID(GaussianSplatRTName);

            class PassData
            {
                internal UniversalCameraData CameraData;
                internal TextureHandle SourceTexture;
                internal TextureHandle SourceDepth;
                internal TextureHandle GaussianSplatRT;
                internal bool IsStereo;
                internal bool IsScaled;
                internal bool IsOverlayPass;
            }

            readonly bool m_IsOverlayPass;

            public GSRenderPass(bool isOverlayPass)
            {
                m_IsOverlayPass = isOverlayPass;
            }

            static void RenderAndCompositeBatch(CommandBuffer commandBuffer, PassData data, bool clearColorBeforeComposite)
            {
                Color bg = data.CameraData.camera.backgroundColor;
                if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                    bg = bg.linear;

                if (data.IsStereo)
                {
                    // Sort once, render twice — sorting uses center eye matrix so per-eye sort
                    // produces identical results at 2x the GPU cost.
                    CoreUtils.SetRenderTarget(commandBuffer, data.GaussianSplatRT, ClearFlag.Color, Color.clear);

                    var renderData = GaussianSplatRenderSystem.instance.PrepareSplats(data.CameraData.camera, commandBuffer);

                    // [Quest3] Workaround: Unity doesn't correctly set unity_stereoEyeIndex when drawing to
                    // a render texture array, so we draw each eye manually.
                    CoreUtils.SetRenderTarget(commandBuffer, data.GaussianSplatRT, ClearFlag.None, Color.clear, 0, CubemapFace.Unknown, 0);
                    GaussianSplatRenderSystem.instance.RenderPreparedSplats(commandBuffer, 0);

                    CoreUtils.SetRenderTarget(commandBuffer, data.GaussianSplatRT, ClearFlag.None, Color.clear, 0, CubemapFace.Unknown, 1);
                    GaussianSplatRenderSystem.instance.RenderPreparedSplats(commandBuffer, 1);
                    Material matComposite = renderData.matComposite;
                    if (matComposite == null)
                        return;

                    // Composite to the final target
                    commandBuffer.BeginSample(GaussianSplatRenderSystem.s_ProfCompose);
                    matComposite.SetTexture(s_gaussianSplatRT, data.GaussianSplatRT);

                    commandBuffer.SetRenderTarget(data.SourceTexture, 0, CubemapFace.Unknown, 0);
                    if (clearColorBeforeComposite)
                        commandBuffer.ClearRenderTarget(false, true, bg);
                    commandBuffer.SetGlobalInt("_CustomStereoEyeIndex", 0); // emulate left
                    commandBuffer.DrawProcedural(Matrix4x4.identity, matComposite, 0, MeshTopology.Triangles, 3, 1);

                    commandBuffer.SetRenderTarget(data.SourceTexture, 0, CubemapFace.Unknown, 1);
                    if (clearColorBeforeComposite)
                        commandBuffer.ClearRenderTarget(false, true, bg);
                    commandBuffer.SetGlobalInt("_CustomStereoEyeIndex", 1); // emulate right
                    commandBuffer.DrawProcedural(Matrix4x4.identity, matComposite, 0, MeshTopology.Triangles, 3, 1);
                    commandBuffer.EndSample(GaussianSplatRenderSystem.s_ProfCompose);
                }
                else
                {
                    // Single-eye rendering
                    commandBuffer.SetGlobalTexture(s_gaussianSplatRT, data.GaussianSplatRT);
                    if (data.IsScaled || !data.IsOverlayPass)
                        CoreUtils.SetRenderTarget(commandBuffer, data.GaussianSplatRT, ClearFlag.Color, Color.clear);
                    else
                        CoreUtils.SetRenderTarget(commandBuffer, data.GaussianSplatRT, data.SourceDepth, ClearFlag.Color, Color.clear);
                    Material matComposite = GaussianSplatRenderSystem.instance.SortAndRenderSplats(data.CameraData.camera, commandBuffer);
                    if (matComposite == null)
                        return;

                    commandBuffer.BeginSample(GaussianSplatRenderSystem.s_ProfCompose);
                    if (clearColorBeforeComposite)
                    {
                        commandBuffer.SetRenderTarget(data.SourceTexture);
                        commandBuffer.ClearRenderTarget(false, true, bg);
                    }
                    Blitter.BlitCameraTexture(commandBuffer, data.GaussianSplatRT, data.SourceTexture, matComposite, 0);
                    commandBuffer.EndSample(GaussianSplatRenderSystem.s_ProfCompose);
                }
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                using var builder = renderGraph.AddUnsafePass(ProfilerTag, out PassData passData);

                var cameraData = frameData.Get<UniversalCameraData>();
                var resourceData = frameData.Get<UniversalResourceData>();

                // isStereo requires the actual render target to be a Tex2DArray (main XR swapchain).
                // OVROverlayCanvas and other stereo-enabled-but-2D cameras must take the non-stereo path.
                bool isStereo = XRSettings.enabled && cameraData.camera.stereoEnabled && 
                                (XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced || 
                                 XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassMultiview) &&
                                !Application.isEditor &&
                                cameraData.cameraTargetDescriptor.dimension == TextureDimension.Tex2DArray;
                // Always use cameraTargetDescriptor — it matches the actual depth buffer size (including render scale).
                // XRSettings.eyeTextureDesc returns the unscaled XR eye texture and causes dimension mismatches.
                RenderTextureDescriptor rtDesc = cameraData.cameraTargetDescriptor;
                rtDesc.depthBufferBits = 0;
                rtDesc.msaaSamples = 1;
                var gsRenderer = Object.FindAnyObjectByType<GaussianSplatRenderer>();
                rtDesc.graphicsFormat = gsRenderer != null ? gsRenderer.renderTargetFormat : GraphicsFormat.R16G16B16A16_SFloat;

                // Only downsample the large stereo XR eye buffers; keep small preview RTs and
                // offline 720p shot renders at full 1.0 resolution for crisp viewfinders/videos.
                float renderScale = isStereo && gsRenderer != null ? gsRenderer.m_RenderScale : 1.0f;
                if (renderScale < 1.0f)
                {
                    rtDesc.width = Mathf.Max(1, Mathf.RoundToInt(rtDesc.width * renderScale));
                    rtDesc.height = Mathf.Max(1, Mathf.RoundToInt(rtDesc.height * renderScale));
                }

                // Create render texture
                var gaussianSplatRT = UniversalRenderer.CreateRenderGraphTexture(renderGraph, rtDesc, GaussianSplatRTName, true);

                passData.CameraData = cameraData;
                passData.SourceTexture = resourceData.activeColorTexture;
                passData.SourceDepth = resourceData.activeDepthTexture;
                passData.GaussianSplatRT = gaussianSplatRT;
                passData.IsStereo = isStereo;
                passData.IsScaled = renderScale < 1.0f;
                passData.IsOverlayPass = m_IsOverlayPass;

                builder.UseTexture(resourceData.activeColorTexture, AccessFlags.ReadWrite);
                if (m_IsOverlayPass)
                    builder.UseTexture(resourceData.activeDepthTexture, AccessFlags.ReadWrite);
                builder.UseTexture(gaussianSplatRT, AccessFlags.ReadWrite);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
                {
                    var commandBuffer = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    using var _ = new ProfilingScope(commandBuffer, s_profilingSampler);

                    var system = GaussianSplatRenderSystem.instance;
                    var cam = data.CameraData.camera;

                    if (!data.IsOverlayPass)
                    {
                        // VR Director patch: render 1:1 scene splats BEFORE opaques so cameras,
                        // outlines, hands, path lines, and opaque MRTK menu backplates always
                        // render cleanly on top of the splats in stereo VR (no depth-less overwrite).
                        if (system.GatherSplatsForCamera(cam, int.MinValue, 0))
                            RenderAndCompositeBatch(commandBuffer, data, clearColorBeforeComposite: true);
                        return;
                    }

                    // VR Director patch: miniature overlay pass (BeforeRenderingTransparents).
                    // Stage 2: black diorama backdrop occluding the 1:1 splat inside the diorama box.
                    var backdropMesh = GaussianSplatRenderer.s_OverlayBackdropMesh;
                    var backdropTr = GaussianSplatRenderer.s_OverlayBackdropTransform;
                    var backdropMat = GaussianSplatRenderer.s_OverlayBackdropMaterial;
                    if (backdropMesh != null && backdropTr != null && backdropTr.gameObject.activeInHierarchy && backdropMat != null)
                    {
                        commandBuffer.SetRenderTarget(data.SourceTexture, data.SourceDepth, 0, CubemapFace.Unknown, -1);
                        commandBuffer.DrawMesh(backdropMesh, backdropTr.localToWorldMatrix, backdropMat, 0, 0);
                    }

                    // Stage 3: miniature overlay splats (m_RenderOrder > 0) composited inside the black box.
                    if (system.GatherSplatsForCamera(cam, 1, int.MaxValue))
                        RenderAndCompositeBatch(commandBuffer, data, clearColorBeforeComposite: false);
                });
            }
        }

        GSRenderPass m_BasePass;
        GSRenderPass m_OverlayPass;
        bool m_HasBaseSplats;
        bool m_HasOverlaySplats;

        public override void Create()
        {
            // 1:1 scene splats render before opaques so cameras & menus are never painted over in stereo VR.
            m_BasePass = new GSRenderPass(isOverlayPass: false)
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingOpaques
            };
            // Miniature diorama backdrop + overlay splats render after opaques and before transparents.
            m_OverlayPass = new GSRenderPass(isOverlayPass: true)
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents
            };
        }

        public override void OnCameraPreCull(ScriptableRenderer renderer, in CameraData cameraData)
        {
            var system = GaussianSplatRenderSystem.instance;
            m_HasBaseSplats = system.GatherSplatsForCamera(cameraData.camera, int.MinValue, 0);
            m_HasOverlaySplats = system.HasOverlaySplatsForCamera(cameraData.camera);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (m_HasBaseSplats)
                renderer.EnqueuePass(m_BasePass);
            if (m_HasOverlaySplats)
                renderer.EnqueuePass(m_OverlayPass);
        }

        protected override void Dispose(bool disposing)
        {
            m_BasePass = null;
            m_OverlayPass = null;
        }
    }
}

#endif // #if GS_ENABLE_URP
