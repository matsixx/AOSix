// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using Il2CppInterop.Runtime;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace AOSix.Source
{
    // Engine calls the shared code makes that differ between the SPT versions. SPT41 has the same methods.
    internal static class EngineCalls
    {
        // Not Camera.stereoEnabled: the game never calls it, and its interop wrapper reads the engine's 1-byte answer as 4 bytes
        // (true in flatscreen).
        public static bool IsStereo(Camera camera)
        {
            return camera.stereoActiveEye != Camera.MonoOrStereoscopicEye.Mono;
        }

        // The game never calls GetGlobalFloat, so it may be missing from its build: only TraceSix needs it, the AO does not.
        private static bool _noGlobalRead;

        public static float GlobalFloat(int id)
        {
            if (_noGlobalRead) return 0f;
            try
            {
                return Shader.GetGlobalFloat(id);
            }
            catch (Exception exception)
            {
                _noGlobalRead = true;
                Plugin.MyLog.LogWarning("[AOSix] TraceSix cannot be detected: " + exception.Message);
                return 0f;
            }
        }

        public static List<Shader> LoadShaders(AssetBundle bundle)
        {
            var shaders = new List<Shader>();
            foreach (UnityEngine.Object asset in bundle.LoadAllAssets(Il2CppType.Of<Shader>()))
            {
                Shader shader = asset.TryCast<Shader>();
                if (shader == null) continue;
                // Unity does not see references held by a plugin: without this a map change unloads the shader.
                shader.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                shaders.Add(shader);
            }
            return shaders;
        }

        // After our last pass
        public static void ResetTarget(CommandBuffer buffer) => buffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }
}
