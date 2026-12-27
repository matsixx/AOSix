// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using RenderStackStructure.AmbientLightStructure;
using UnityEngine;

namespace AOSix.Source
{
    // Swaps EFT's Custom Ambient shader (AmbientLightRenderer._screenAmbientMaterial) for the AO-aware port.
    internal static class AoAmbient
    {
        public static void Apply(AmbientLightRenderer ambientRenderer)
        {
            Material material = ambientRenderer._screenAmbientMaterial;
            if (material == null) return;
            bool ours = AoConfig.Enabled.Value && AoConfig.OccludeCustomAmbient.Value
                        && AoAssets.Load() && AoAssets.ScreenAmbient != null;
            Shader target = ours ? AoAssets.ScreenAmbient : ambientRenderer._ambientLight.Profile.Shader;
            if (target != null && material.shader != target)
            {
                material.shader = target;
                ambientRenderer._recorded = false;   // recorded again: that sets the pass's blend mode, lost with the old shader
                if (AoConfig.Debug.Value) Plugin.MyLog.LogInfo("[AOSix] Custom Ambient shader -> " + target.name);
            }
        }
    }
}
