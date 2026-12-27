// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using Il2CppInterop.Runtime;
using RenderStackStructure.Core;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace AOSix.Source
{
    // SPT 5.0: one plain object per camera renderer of the game (the main camera's and the scope's), called right before
    // that camera draws.
    internal partial class AoRenderer
    {
        // Read every frame by GameAoPatch, like Mode
        public static bool GameAoOn;
        // AOSix's passes are on the main camera. False: the game's AO stays on.
        public static bool MainDraws;

        private const string MainCameraType = "MainCamera", ScopeCameraType = "OpticCamera";
        // The game's slots (RenderStack injection points). StaticDecals is the last one before the deferred reflections:
        // after water, wetting and decals, so the AO sees the finished GBuffer.
        private const string PointApply = "StaticDecals", PointCapture = "Details Motion", PointEnd = "AfterEverything";

        private static readonly Dictionary<IntPtr, AoRenderer> Live = new Dictionary<IntPtr, AoRenderer>();

        private readonly CameraRenderer _cameraRenderer;
        private FeatureContext _context;
        private bool _main, _scope;
        private InjectionPoint _pointApply, _pointCapture, _pointEnd;
        private bool _idle, _saidRunning;   // idle: not a camera that gets AO, or it failed

        private AoRenderer(CameraRenderer cameraRenderer)
        {
            _cameraRenderer = cameraRenderer;
        }

        private void Setup()
        {
            _context = _cameraRenderer._context;
            _cam = _context.Camera;
            string cameraType = _context.CameraType.name;
            // The menu's camera has the same type and still draws while a raid loads, but has a render stack of its own.
            _main = cameraType == MainCameraType && _cam.GetComponent(Il2CppType.Of<RenderStackBehavior>()) == null;
            _scope = cameraType == ScopeCameraType;
            if (!_main && !_scope)
            {
                _idle = true;
                return;
            }
            foreach (var entry in _context._renderOrderManager._map)
            {
                InjectionPoint point = entry.Key;
                if (point.name == PointApply) _pointApply = point;
                else if (point.name == PointCapture) _pointCapture = point;
                else if (point.name == PointEnd) _pointEnd = point;
            }
            if (_pointApply == null || _pointCapture == null || _pointEnd == null)
                throw new InvalidOperationException("the game's render slots were not found");
        }

        // Every frame, right before the camera of this renderer draws
        public static void PreRender(CameraRenderer cameraRenderer)
        {
            if (!Live.TryGetValue(cameraRenderer.Pointer, out AoRenderer renderer))
                Live[cameraRenderer.Pointer] = renderer = new AoRenderer(cameraRenderer);
            if (renderer._idle) return;
            try
            {
                if (renderer._context == null) renderer.Setup();
                if (!renderer._idle) renderer.Update();
            }
            catch (Exception exception)
            {
                renderer.Fail(exception);
            }
        }

        public static void Release(CameraRenderer cameraRenderer)
        {
            if (!Live.Remove(cameraRenderer.Pointer, out AoRenderer renderer)) return;
            try
            {
                renderer.OnDestroy();
            }
            catch (Exception exception)
            {
                // Never keep the game from cleaning up its own renderer
                Plugin.MyLog.LogWarning("[AOSix] Clean-up: " + exception.Message);
            }
        }

        private void Fail(Exception exception)
        {
            _idle = true;   // logged once, not every frame
            Plugin.MyLog.LogError("[AOSix] AO stopped on the " + (_scope ? "scope's" : "main") + " picture: " + exception);
            try
            {
                Detach();
            }
            catch (Exception detachException)
            {
                Plugin.MyLog.LogWarning("[AOSix] Clean-up: " + detachException.Message);
            }
        }

        private void Update()
        {
            if (!AoConfig.Enabled.Value || !GameAoOn || (_scope && !AoConfig.Scopes.Value)
                || _cam.actualRenderingPath != RenderingPath.DeferredShading || !EnsureMaterial())
            {
                Detach();
                return;
            }

            if ((_cam.depthTextureMode & DepthTextureMode.Depth) == 0)
                _cam.depthTextureMode |= DepthTextureMode.Depth;

            bool hdr = _cam.allowHDR;
            bool debug = AoConfig.ShowAO.Value && hdr;
            // Bounce light needs last frame's image of the SAME eye; VR multipass would need one per eye.
            bool gi = AoConfig.Bounce.Value && GiAvailable && !debug && !EngineCalls.IsStereo(_cam);
            EnsureAoTexture();
            if (gi) EnsureGiTextures(); else ReleaseGiTextures();
            int key = (hdr ? 1 : 0) | (debug ? 2 : 0) | (gi ? 4 : 0);
            if (key != _builtKey || !_attached)
            {
                Detach();
                Build(hdr, debug, gi);
                Attach(_pointApply, _cb, "AOSix");
                Attach(_pointEnd, _cbEnd, "AOSix End");
                if (gi)
                {
                    // After the opaque scene and ambient; before sky, fog and reflections are composited.
                    Attach(_pointCapture, _cbCapture, "AOSix Bounce Capture");
                    _captureAttached = true;
                    _haveHistory = false;
                }
                _attached = true;
                _builtKey = key;
            }
            if (_main) MainDraws = true;

            SetGlobals(gi);
            if (!_saidRunning)
            {
                _saidRunning = true;
                Plugin.MyLog.LogInfo("[AOSix] AO runs on the " + (_scope ? "scope's" : "main") + " picture ('" + _cam.name + "', "
                    + _cam.pixelWidth + "x" + _cam.pixelHeight + (hdr ? ", HDR" : ", LDR") + (EngineCalls.IsStereo(_cam) ? ", VR" : "") + ", " + Mode + "). Order: " + BufferOrder());
            }
        }

        // The game puts "[rs] " before the name each time a buffer is added.
        private void Attach(InjectionPoint point, CommandBuffer buffer, string bufferName)
        {
            buffer.name = bufferName;
            _context.AddCommandBuffer(point, buffer);
        }

        private void Detach()
        {
            if (_main) MainDraws = false;
            if (_attached)
            {
                _context.RemoveCommandBuffer(_pointApply, _cb);
                _context.RemoveCommandBuffer(_pointEnd, _cbEnd);
            }
            if (_captureAttached) _context.RemoveCommandBuffer(_pointCapture, _cbCapture);
            _captureAttached = false;
            _attached = false;
        }

        private string BufferOrder()
        {
            var names = new System.Text.StringBuilder();
            foreach (CommandBuffer buffer in _cam.GetCommandBuffers(CameraEvent.BeforeReflections))
            {
                if (names.Length > 0) names.Append(" | ");
                names.Append(buffer.name);
            }
            return names.ToString();
        }
    }
}
