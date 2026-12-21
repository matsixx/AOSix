// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using EFT.Settings.Graphics;
using UnityEngine;
using UnityEngine.Rendering;

namespace AOSix.Source
{
    // Drives the AO command buffer on the main camera. The buffer itself is static (temporaries sized off the
    // camera, loop counts from uniforms) and only rebuilt when HDR / debug / the camera event changes; the
    // per-eye matrices and knobs go in as globals from OnPreRender, which fires per eye in VR multipass
    // right before that eye's render executes the buffer.
    internal class AoRenderer : MonoBehaviour
    {
        public static ESSAOMode Mode = ESSAOMode.HighQuality;
        // The scope's camera (OpticComponentUpdater's): its AO follows "AO In Scopes" as well
        public bool Scope;
        private bool _saidScope;

        private const int PassDepth0 = 0, PassDown = 1, PassTrace = 2, PassBlurH = 3, PassBlurV = 4,
                          PassApply = 5, PassApplyLdr = 6, PassDebug = 7;

        private static readonly int IdGb0 = Shader.PropertyToID("_AOSix_GBuffer0");
        private static readonly int IdGb2 = Shader.PropertyToID("_AOSix_GBuffer2");
        private static readonly int IdD0 = Shader.PropertyToID("_AOSix_Depth0");
        private static readonly int IdD1 = Shader.PropertyToID("_AOSix_Depth1");
        private static readonly int IdD2 = Shader.PropertyToID("_AOSix_Depth2");
        private static readonly int IdD3 = Shader.PropertyToID("_AOSix_Depth3");
        private static readonly int IdDSrc = Shader.PropertyToID("_AOSix_DepthSrc");
        private static readonly int IdRaw = Shader.PropertyToID("_AOSix_AORaw");
        private static readonly int IdTmp = Shader.PropertyToID("_AOSix_AOTmp");
        private static readonly int IdBlurSrc = Shader.PropertyToID("_AOSix_BlurSrc");
        private static readonly int IdFinal = Shader.PropertyToID("_AOSix_AOFinal");
        private static readonly int IdUVToView = Shader.PropertyToID("_AOSix_UVToView");
        private static readonly int IdWorldToView = Shader.PropertyToID("_AOSix_WorldToView");
        private static readonly int IdParams = Shader.PropertyToID("_AOSix_Params");
        private static readonly int IdParams2 = Shader.PropertyToID("_AOSix_Params2");
        private static readonly int IdParams3 = Shader.PropertyToID("_AOSix_Params3");
        private static readonly int IdActive = Shader.PropertyToID("_AOSix_AOActive");
        // Bounce light (see the shader's passes 8-12).
        private static readonly int IdCamColor = Shader.PropertyToID("_AOSix_CamColor");
        private static readonly int IdGiSrc = Shader.PropertyToID("_AOSix_GISrc");
        private static readonly int IdGiRaw = Shader.PropertyToID("_AOSix_GiRaw");
        private static readonly int IdGiTmp = Shader.PropertyToID("_AOSix_GiTmp");
        private static readonly int IdGiBlurSrc = Shader.PropertyToID("_AOSix_GiBlurSrc");
        private static readonly int IdGi = Shader.PropertyToID("_AOSix_GI");
        private static readonly int IdViewToPrevClip = Shader.PropertyToID("_AOSix_ViewToPrevClip");
        private static readonly int IdGiParams = Shader.PropertyToID("_AOSix_GiParams");
        private static readonly int IdGiParams2 = Shader.PropertyToID("_AOSix_GiParams2");
        private static readonly int IdGiOn = Shader.PropertyToID("_AOSix_GiOn");
        // TraceSix (the voxel light, another mod) stamps every frame in which it lights the picture.
        private static readonly int IdVoxelLitFrame = Shader.PropertyToID("_GiLitFrame");
        // TraceSix 0.24.86+: the frame in which its ray-traced light lit the picture (its RT camera sets it)
        private static readonly int IdRtLitFrame = Shader.PropertyToID("_GiRtLitFrame");
        private static int _rtLit = -1, _rtLitLines;   // as _voxelLit: the reach switch, logged a few times a session
        // TraceSix's Fine Voxel AO: the frame it last shaded the picture; its copy's box (_GiAoBox / _GiAoFade) is read by the shader
        private static readonly int IdFineAoFrame = Shader.PropertyToID("_GiFineAoFrame");
        private static readonly int IdFine = Shader.PropertyToID("_AOSix_Fine");
        private static readonly int IdViewToWorld = Shader.PropertyToID("_AOSix_ViewToWorld");
        private static int _fineLit = -1, _fineLitLines;
        private static int _voxelLit = -1;       // -1 not known yet, 0 / 1 = as last logged
        private static int _voxelLitLines;       // that line, at most a few times a session

        private static Material _mat;
        // Bounce passes are found by name: a bundle built before them simply has no bounce.
        private static int _pGiCapture = -1, _pGiTrace = -1, _pGiBlurH = -1, _pGiBlurV = -1, _pGiUp = -1;
        private static bool GiAvailable => _pGiCapture >= 0 && _pGiTrace >= 0 && _pGiBlurH >= 0 && _pGiBlurV >= 0 && _pGiUp >= 0;

        private Camera _cam;
        private CommandBuffer _cb;
        private CommandBuffer _cbEnd;   // end of the camera render: clears the "AO valid" flag
        // The finished AO. A PERSISTENT texture, not a command-buffer temporary: it is read again by EFT's
        // Custom Ambient pass (AfterLighting), and a temporary shared across events resolved to a scene
        // buffer there (the whole image took on the scene's green). Same pattern as AmbientLight's own
        // _StencilShadow mask, written at BeforeLighting and read by that same pass.
        private RenderTexture _aoFinal;
        // Bounce light: last frame's lit opaque image (half res + mips, written late in the frame by
        // _cbCapture, read by next frame's trace) and the finished bounce (full res, read by the Custom
        // Ambient pass like _aoFinal).
        private RenderTexture _giSrc, _giFinal;
        private CommandBuffer _cbCapture;
        private bool _captureAttached, _haveHistory;
        private Matrix4x4 _prevView, _prevProj;
        private int _lastGiFrame;
        private bool _attached;
        private CameraEvent _evt;
        private int _builtKey = -1;
        private float _nextOrderCheck, _nextLog;

        private void Awake()
        {
            _cam = GetComponent<Camera>();
        }

        private void OnDisable() => Detach();

        private void OnDestroy()
        {
            Detach();
            _cb?.Release();
            _cb = null;
            _cbEnd?.Release();
            _cbEnd = null;
            _cbCapture?.Release();
            _cbCapture = null;
            ReleaseGiTextures();
            if (_aoFinal != null)
            {
                _aoFinal.Release();
                Destroy(_aoFinal);
                _aoFinal = null;
            }
        }

        private void EnsureAoTexture()
        {
            int w = Mathf.Max(1, _cam.pixelWidth), h = Mathf.Max(1, _cam.pixelHeight);
            if (_aoFinal != null && (_aoFinal.width != w || _aoFinal.height != h))
            {
                _aoFinal.Release();
                Destroy(_aoFinal);
                _aoFinal = null;
            }
            if (_aoFinal == null)
            {
                _aoFinal = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    name = "AOSix AO", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
                };
                _aoFinal.Create();
                _builtKey = -1;   // the command buffer targets it
            }
            // A real global, set from C#: every pass this frame (ours and the Custom Ambient) reads this one.
            Shader.SetGlobalTexture(IdFinal, _aoFinal);
        }

        private void EnsureGiTextures()
        {
            int w = Mathf.Max(1, _cam.pixelWidth), h = Mathf.Max(1, _cam.pixelHeight);
            if (_giFinal != null && (_giFinal.width != w || _giFinal.height != h)) ReleaseGiTextures();
            if (_giFinal == null)
            {
                RenderTextureFormat fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
                    ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.ARGBHalf;
                _giFinal = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear)
                {
                    name = "AOSix Bounce", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
                };
                _giFinal.Create();
                _giSrc = new RenderTexture(Mathf.Max(1, w / 2), Mathf.Max(1, h / 2), 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                {
                    name = "AOSix Bounce Source", useMipMap = true, autoGenerateMips = false,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
                };
                _giSrc.Create();
                _builtKey = -1;   // the command buffers target them
                _haveHistory = false;
            }
            Shader.SetGlobalTexture(IdGi, _giFinal);
            Shader.SetGlobalTexture(IdGiSrc, _giSrc);
        }

        private void ReleaseGiTextures()
        {
            if (_giFinal != null) { _giFinal.Release(); Destroy(_giFinal); _giFinal = null; }
            if (_giSrc != null) { _giSrc.Release(); Destroy(_giSrc); _giSrc = null; }
            _haveHistory = false;
        }

        private void OnPreRender()
        {
            if (!AoConfig.Enabled.Value || Mode == ESSAOMode.Off || (Scope && !AoConfig.Scopes.Value)
                || _cam.actualRenderingPath != RenderingPath.DeferredShading || !EnsureMaterial())
            {
                Detach();
                return;
            }

            if ((_cam.depthTextureMode & DepthTextureMode.Depth) == 0)
                _cam.depthTextureMode |= DepthTextureMode.Depth;

            bool deferredReflections = GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredReflections) != BuiltinShaderMode.Disabled;
            CameraEvent evt = deferredReflections ? CameraEvent.BeforeReflections : CameraEvent.BeforeLighting;
            bool hdr = _cam.allowHDR;
            bool debug = AoConfig.ShowAO.Value && hdr;
            // Bounce light needs last frame's image of the SAME eye; VR multipass would need one per eye.
            bool gi = AoConfig.Bounce.Value && GiAvailable && !debug && !_cam.stereoEnabled;
            EnsureAoTexture();
            if (gi) EnsureGiTextures(); else ReleaseGiTextures();
            int key = (hdr ? 1 : 0) | (debug ? 2 : 0) | (gi ? 4 : 0) | ((int)evt << 3);
            if (key != _builtKey || !_attached)
            {
                Detach();
                Build(hdr, debug, gi);
                _evt = evt;
                _cam.AddCommandBuffer(_evt, _cb);
                _cam.AddCommandBuffer(CameraEvent.AfterEverything, _cbEnd);
                if (gi)
                {
                    // After the opaque scene, sky and ambient; before fog and reflections are composited.
                    _cam.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, _cbCapture);
                    _captureAttached = true;
                    _haveHistory = false;
                }
                _attached = true;
                _builtKey = key;
            }

            SetGlobals(gi);
            KeepLast();
            if (Scope && !_saidScope)
            {
                _saidScope = true;
                Plugin.MyLog.LogInfo("[AOSix] AO in the scope's picture too ('" + _cam.name + "', " + _cam.pixelWidth + "x" + _cam.pixelHeight
                    + (hdr ? ", HDR" : ", LDR") + ").");
            }
        }

        private static bool EnsureMaterial()
        {
            if (_mat != null) return true;
            if (!AoAssets.Load()) return false;
            _mat = new Material(AoAssets.Gtao) { hideFlags = HideFlags.DontSave };
            _pGiCapture = _mat.FindPass("GICAPTURE");
            _pGiTrace = _mat.FindPass("GITRACE");
            _pGiBlurH = _mat.FindPass("GIBLURH");
            _pGiBlurV = _mat.FindPass("GIBLURV");
            _pGiUp = _mat.FindPass("GIUP");
            Plugin.MyLog.LogInfo("[AOSix] Bounce light passes " + (GiAvailable ? "found."
                : "not in this bundle (bounce light unavailable until the aosix bundle is rebuilt)."));
            return true;
        }

        private void Detach()
        {
            if (_attached && _cam != null && _cb != null)
            {
                _cam.RemoveCommandBuffer(_evt, _cb);
                _cam.RemoveCommandBuffer(CameraEvent.AfterEverything, _cbEnd);
            }
            if (_captureAttached && _cam != null && _cbCapture != null)
                _cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, _cbCapture);
            _captureAttached = false;
            _attached = false;
        }

        private void Build(bool hdr, bool debug, bool gi)
        {
            if (_cb == null) _cb = new CommandBuffer { name = "AOSix" };
            if (_cbEnd == null)
            {
                _cbEnd = new CommandBuffer { name = "AOSix End" };
                _cbEnd.SetGlobalFloat(IdActive, 0f);
                _cbEnd.SetGlobalFloat(IdGiOn, 0f);
            }
            CommandBuffer cb = _cb;
            cb.Clear();
            // Read by the AO's final pass (plain visibility instead of the multi-bounce approximation while the
            // bounce is gathered for real) and by the Custom Ambient pass; _cbEnd clears it.
            cb.SetGlobalFloat(IdGiOn, gi ? 1f : 0f);

            cb.SetGlobalTexture(IdGb0, BuiltinRenderTextureType.GBuffer0);
            cb.SetGlobalTexture(IdGb2, BuiltinRenderTextureType.GBuffer2);

            // Linear depth pyramid (-N = camera size / N). Far samples read coarse levels: cache-friendly at
            // large screen radii (hands/gun close to the camera).
            cb.GetTemporaryRT(IdD0, -1, -1, 0, FilterMode.Point, RenderTextureFormat.RFloat);
            cb.GetTemporaryRT(IdD1, -2, -2, 0, FilterMode.Point, RenderTextureFormat.RFloat);
            cb.GetTemporaryRT(IdD2, -4, -4, 0, FilterMode.Point, RenderTextureFormat.RFloat);
            cb.GetTemporaryRT(IdD3, -8, -8, 0, FilterMode.Point, RenderTextureFormat.RFloat);
            Draw(cb, IdD0, PassDepth0);
            cb.SetGlobalTexture(IdDSrc, IdD0);
            Draw(cb, IdD1, PassDown);
            cb.SetGlobalTexture(IdDSrc, IdD1);
            Draw(cb, IdD2, PassDown);
            cb.SetGlobalTexture(IdDSrc, IdD2);
            Draw(cb, IdD3, PassDown);

            cb.GetTemporaryRT(IdRaw, -1, -1, 0, FilterMode.Point, RenderTextureFormat.RGHalf);
            cb.GetTemporaryRT(IdTmp, -1, -1, 0, FilterMode.Point, RenderTextureFormat.RGHalf);
            Draw(cb, IdRaw, PassTrace);
            cb.SetGlobalTexture(IdBlurSrc, IdRaw);
            Draw(cb, IdTmp, PassBlurH);
            cb.SetGlobalTexture(IdBlurSrc, IdTmp);
            cb.SetRenderTarget(_aoFinal);
            cb.DrawProcedural(Matrix4x4.identity, _mat, PassBlurV, MeshTopology.Triangles, 3);
            cb.SetGlobalTexture(IdFinal, _aoFinal);

            if (gi)
            {
                // Half-res trace + blur, then up to full res into the persistent bounce texture.
                cb.GetTemporaryRT(IdGiRaw, -2, -2, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
                cb.GetTemporaryRT(IdGiTmp, -2, -2, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
                Draw(cb, IdGiRaw, _pGiTrace);
                cb.SetGlobalTexture(IdGiBlurSrc, IdGiRaw);
                Draw(cb, IdGiTmp, _pGiBlurH);
                cb.SetGlobalTexture(IdGiBlurSrc, IdGiTmp);
                Draw(cb, IdGiRaw, _pGiBlurV);
                cb.SetGlobalTexture(IdGiBlurSrc, IdGiRaw);
                cb.SetRenderTarget(_giFinal);
                cb.DrawProcedural(Matrix4x4.identity, _mat, _pGiUp, MeshTopology.Triangles, 3);
                cb.SetGlobalTexture(IdGi, _giFinal);
                cb.ReleaseTemporaryRT(IdGiRaw);
                cb.ReleaseTemporaryRT(IdGiTmp);

                // Late in the frame: keep the lit opaque image for next frame's trace.
                if (_cbCapture == null) _cbCapture = new CommandBuffer { name = "AOSix Bounce Capture" };
                _cbCapture.Clear();
                _cbCapture.SetGlobalTexture(IdCamColor, BuiltinRenderTextureType.CameraTarget);
                _cbCapture.SetRenderTarget(_giSrc, 0);
                _cbCapture.DrawProcedural(Matrix4x4.identity, _mat, _pGiCapture, MeshTopology.Triangles, 3);
                _cbCapture.GenerateMips(_giSrc);
                _cbCapture.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }

            if (debug)
            {
                var mrt = new RenderTargetIdentifier[] { BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.GBuffer1, BuiltinRenderTextureType.CameraTarget };
                cb.SetRenderTarget(mrt, mrt[0]);
                cb.DrawProcedural(Matrix4x4.identity, _mat, PassDebug, MeshTopology.Triangles, 3);
            }
            else if (hdr)
            {
                var mrt = new RenderTargetIdentifier[] { BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.CameraTarget };
                cb.SetRenderTarget(mrt, mrt[0]);
                cb.DrawProcedural(Matrix4x4.identity, _mat, PassApply, MeshTopology.Triangles, 3);
            }
            else
            {
                cb.SetRenderTarget(BuiltinRenderTextureType.GBuffer0);
                cb.DrawProcedural(Matrix4x4.identity, _mat, PassApplyLdr, MeshTopology.Triangles, 3);
            }

            cb.ReleaseTemporaryRT(IdD0);
            cb.ReleaseTemporaryRT(IdD1);
            cb.ReleaseTemporaryRT(IdD2);
            cb.ReleaseTemporaryRT(IdD3);
            cb.ReleaseTemporaryRT(IdRaw);
            cb.ReleaseTemporaryRT(IdTmp);
            // _AOSix_AOFinal is valid from here to the end of this camera's render (the Custom Ambient pass at
            // AfterLighting reads it, gated on this flag; _cbEnd clears it).
            cb.SetGlobalFloat(IdActive, 1f);
            cb.SetRenderTarget(default(RenderTexture));   // as Amplify's deferred path (proven in VR + flat)
        }

        private static void Draw(CommandBuffer cb, int target, int pass)
        {
            cb.SetRenderTarget(target);
            cb.DrawProcedural(Matrix4x4.identity, _mat, pass, MeshTopology.Triangles, 3);
        }

        private void SetGlobals(bool gi)
        {
            // VR eye frustums are off-axis (m02/m12 nonzero, opposite per eye); the stereo getters give this
            // eye's (the per-eye fix Amplify needed against AO swimming between eyes).
            Matrix4x4 proj, view;
            if (_cam.stereoEnabled)
            {
                var eye = _cam.stereoActiveEye == Camera.MonoOrStereoscopicEye.Right
                    ? Camera.StereoscopicEye.Right : Camera.StereoscopicEye.Left;
                proj = _cam.GetStereoProjectionMatrix(eye);
                view = _cam.GetStereoViewMatrix(eye);
            }
            else
            {
                proj = _cam.projectionMatrix;
                view = _cam.worldToCameraMatrix;
            }

            Quality(Mode, out int slices, out int steps, out bool colored);
            float maxDist = AoConfig.MaxDistance.Value;
            // While TraceSix's ray-traced light lights the picture, the AO is laid on that (its rays shade corners and walls
            // already): it reaches only Radius Under Ray-Traced GI, the contact detail they are too coarse for.
            float rtLitAt = Shader.GetGlobalFloat(IdRtLitFrame);
            bool rt = rtLitAt > 0f && Time.frameCount - rtLitAt <= 2f;
            float radius = rt ? AoConfig.RtRadius.Value : AoConfig.Radius.Value;
            if ((rt ? 1 : 0) != _rtLit && _rtLitLines++ < 6)
            {
                _rtLit = rt ? 1 : 0;
                Plugin.MyLog.LogInfo("[AOSix] AO reach " + radius.ToString("0.##") + " m: " + (rt
                    ? "TraceSix's ray-traced light lights the picture (Radius Under Ray-Traced GI)."
                    : "Radius."));
            }
            // Where TraceSix's Fine Voxel AO shades (round the camera, fading out with its copy of the world), it has the
            // larger reach: the AO reaches Radius Under Ray-Traced GI there, per pixel by the same weight (AOSix.shader FineAoShare).
            float fineAt = Shader.GetGlobalFloat(IdFineAoFrame);
            bool fine = !rt && fineAt > 0f && Time.frameCount - fineAt <= 2f;
            float fineRadius = Mathf.Min(radius, AoConfig.RtRadius.Value);
            Shader.SetGlobalVector(IdFine, new Vector4(fine ? 1f : 0f, fineRadius, Mathf.Min(AoConfig.BounceRadius.Value, fineRadius), 0f));
            Shader.SetGlobalMatrix(IdViewToWorld, view.inverse);
            if ((fine ? 1 : 0) != _fineLit && _fineLitLines++ < 6)
            {
                _fineLit = fine ? 1 : 0;
                Plugin.MyLog.LogInfo("[AOSix] " + (fine
                    ? "TraceSix's Fine Voxel AO shades round the camera: the AO reaches " + fineRadius.ToString("0.##") + " m there (Radius Under Ray-Traced GI), " + radius.ToString("0.##") + " m further out."
                    : "No Fine Voxel AO from TraceSix: the AO reaches " + radius.ToString("0.##") + " m everywhere."));
            }
            Shader.SetGlobalVector(IdUVToView, new Vector4(2f / proj.m00, 2f / proj.m11,
                (proj.m02 - 1f) / proj.m00, (proj.m12 - 1f) / proj.m11));
            Shader.SetGlobalMatrix(IdWorldToView, view);
            Shader.SetGlobalVector(IdParams, new Vector4(radius, AoConfig.Thickness.Value,
                0.5f * proj.m11, AoConfig.Intensity.Value));
            Shader.SetGlobalVector(IdParams2, new Vector4(0.35f * maxDist, 1f / (0.65f * maxDist), slices, steps));
            Shader.SetGlobalVector(IdParams3, new Vector4(colored ? 1f : 0f, AoConfig.MaxScreenRadius.Value * 0.01f,
                AoConfig.MinStep.Value, 0f));   // w: a world-space step floor - REMOVED (it erased grass AO; the road step is fixed in POMSix)

            if (gi)
            {
                // Where a point seen this frame was on screen last frame. A gap in rendering (menus, a
                // rebuilt buffer) leaves no usable capture: the trace then adds nothing for a frame.
                bool usable = _haveHistory && Time.frameCount - _lastGiFrame <= 2;
                Shader.SetGlobalMatrix(IdViewToPrevClip, usable ? _prevProj * _prevView * view.inverse : Matrix4x4.identity);
                GiQuality(Mode, out int gSlices, out int gSteps);
                // How far the bounce reaches. The picture's indirect light is (ambient x AO) + bounce: the bounce
                // is the light of what the AO found in the way, so it belongs where the AO darkened - within the
                // AO's Radius. Beyond that it is extra light from surfaces the AO left alone. Against the game's
                // flat sky ambient that extra is the point (Bounce Radius, 3 m: the only bounce there is). With
                // TraceSix lighting the picture those surfaces' light is already in its voxel light, and adding it
                // again counted it twice: in a room with every wall within 3 m, most of the indirect light.
                float lit = Shader.GetGlobalFloat(IdVoxelLitFrame);
                bool voxel = lit > 0f && Time.frameCount - lit <= 2f;
                float reach = voxel ? Mathf.Min(AoConfig.BounceRadius.Value, radius) : AoConfig.BounceRadius.Value;
                if ((voxel ? 1 : 0) != _voxelLit && _voxelLitLines++ < 6)
                {
                    _voxelLit = voxel ? 1 : 0;
                    Plugin.MyLog.LogInfo("[AOSix] Bounce light reaches " + reach.ToString("0.##") + " m: " + (voxel
                        ? "TraceSix lights the picture, so the bounce fills only what the AO takes away (Radius), not Bounce Radius (" + AoConfig.BounceRadius.Value.ToString("0.##") + " m)."
                        : "Bounce Radius (no TraceSix light in the picture)."));
                }
                Shader.SetGlobalVector(IdGiParams, new Vector4(reach,
                    AoConfig.MaxScreenRadius.Value * 0.01f, gSlices, gSteps));
                Shader.SetGlobalVector(IdGiParams2, new Vector4(AoConfig.BounceStrength.Value,
                    AoConfig.BounceMaxBrightness.Value, usable ? 1f : 0f, 0f));
                _prevProj = proj;
                _prevView = view;
                _haveHistory = true;
                _lastGiFrame = Time.frameCount;
            }

            if (AoConfig.Debug.Value && Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + 5f;
                var names = new System.Text.StringBuilder();
                foreach (var b in _cam.GetCommandBuffers(_evt)) names.Append(b.name).Append(" | ");
                Plugin.MyLog.LogInfo($"[AOSix] mode={Mode} slices={slices} steps={steps} colored={colored} " +
                    $"hdr={_cam.allowHDR} eye={_cam.stereoActiveEye} px={_cam.pixelWidth}x{_cam.pixelHeight} bounce={gi} " +
                    $"evt={_evt}: {names}");
            }
        }

        // Slices x steps-per-side. The 4x4 noise tile + blur turn these into 16x the directions.
        private static void Quality(ESSAOMode m, out int slices, out int steps, out bool colored)
        {
            colored = m == ESSAOMode.ColoredHighestQuality;
            switch (m)
            {
                case ESSAOMode.FastestPerformance: slices = 1; steps = 4; break;
                case ESSAOMode.FastPerformance: slices = 2; steps = 4; break;
                case ESSAOMode.HighQuality: slices = 2; steps = 6; break;
                default: slices = 3; steps = 8; break;   // Highest / Colored Highest
            }
        }

        // Bounce light at half res: slices x steps-per-side over its own (larger) radius.
        private static void GiQuality(ESSAOMode m, out int slices, out int steps)
        {
            switch (m)
            {
                case ESSAOMode.FastestPerformance: slices = 1; steps = 6; break;
                case ESSAOMode.FastPerformance: slices = 2; steps = 6; break;
                case ESSAOMode.HighQuality: slices = 2; steps = 8; break;
                default: slices = 3; steps = 10; break;
            }
        }

        // Run after every other buffer at our event, so the AO sees the finished GBuffer: EFT injects water
        // (and GPU Instancer its data) at BeforeReflections too, and buffers there run in the order they were
        // added. This replaces the old "re-enable AO 3s into the raid" winter-grass workaround.
        private void KeepLast()
        {
            if (Time.unscaledTime < _nextOrderCheck) return;
            _nextOrderCheck = Time.unscaledTime + 1f;
            CommandBuffer[] list = _cam.GetCommandBuffers(_evt);
            if (list.Length > 0 && list[list.Length - 1] != _cb)
            {
                _cam.RemoveCommandBuffer(_evt, _cb);
                _cam.AddCommandBuffer(_evt, _cb);
                if (AoConfig.Debug.Value)
                    Plugin.MyLog.LogInfo($"[AOSix] Re-ordered to run last at {_evt} (after {list[list.Length - 1].name})");
            }
        }
    }
}
