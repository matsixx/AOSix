// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using AOSix.Source;
using HarmonyLib;
using RenderStackStructure.AmbientLightStructure;
using RenderStackStructure.Core;
using RenderStackStructure.HbaoStructure;
using SPTushonka.Reflection.Patching;
using System.Reflection;
using UnityEngine;

namespace AOSix.Patches
{
    // The game's own AO, rebuilt every frame on the main camera. While AOSix draws there it is switched off the way the
    // game does it, and AOSix follows its on / off and quality. Otherwise the game's runs.
    internal class GameAoPatch : ModulePatch
    {
        private static readonly int IdGameAo = Shader.PropertyToID("_HBAOTex");

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HbaoRenderer), nameof(HbaoRenderer.Render));
        }

        [PatchPrefix]
        private static bool Prefix(HbaoRenderer __instance)
        {
            HbaoFeature feature = __instance._feature;
            AoRenderer.GameAoOn = feature._value._current.Enabled;
            AoRenderer.Mode = feature.QualityPreset;
            if (!AoConfig.Enabled.Value || !AoRenderer.MainDraws) return true;

            if (__instance._wasEnabled)
            {
                __instance._cmdBuf.Clear();
                Shader.SetGlobalTexture(IdGameAo, Texture2D.whiteTexture);
                __instance._wasEnabled = false;
            }
            return false;
        }
    }

    // Before the game records its Custom Ambient pass. Only outdoor maps have one (the hideout does not).
    internal class AmbientRenderPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(AmbientLightRenderer), nameof(AmbientLightRenderer.Render));
        }

        [PatchPrefix]
        private static void Prefix(AmbientLightRenderer __instance)
        {
            AoAmbient.Apply(__instance);
        }
    }

    // Runs for every camera of the game's renderer, in every scene. Afterwards the size and projection of this frame are
    // set and the camera is about to draw.
    internal class CameraRenderPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(CameraRenderer), nameof(CameraRenderer.Render));
        }

        [PatchPostfix]
        private static void Postfix(CameraRenderer __instance)
        {
            AoRenderer.PreRender(__instance);
        }
    }

    internal class CameraDisposePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(CameraRenderer), nameof(CameraRenderer.Dispose));
        }

        [PatchPrefix]
        private static void Prefix(CameraRenderer __instance)
        {
            AoRenderer.Release(__instance);
        }
    }
}
