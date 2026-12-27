// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using UnityEngine;
using UnityEngine.Rendering;

namespace AOSix.Source
{
    // Engine calls the shared code makes that differ between the SPT versions. SPT50 has the same methods.
    internal static class EngineCalls
    {
        public static bool IsStereo(Camera camera) => camera.stereoEnabled;

        public static float GlobalFloat(int id) => Shader.GetGlobalFloat(id);

        public static Shader[] LoadShaders(AssetBundle bundle) => bundle.LoadAllAssets<Shader>();

        // After our last pass. As Amplify's deferred path (proven in VR + flat).
        public static void ResetTarget(CommandBuffer buffer) => buffer.SetRenderTarget(default(RenderTexture));
    }
}
