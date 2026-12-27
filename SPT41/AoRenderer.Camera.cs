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
    // SPT 4.1: a component on the main camera and on the scope's. OnPreRender fires per eye in VR multipass, right before
    // that eye's render executes the buffer.
    internal partial class AoRenderer : MonoBehaviour
    {
        // The scope's camera (OpticComponentUpdater's): its AO follows "AO In Scopes" as well
        public bool Scope;
        private bool _saidScope;
        private CameraEvent _evt;
        private float _nextOrderCheck;

        private void Awake()
        {
            _cam = GetComponent<Camera>();
        }

        private void OnDisable() => Detach();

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
