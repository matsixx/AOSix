// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using AOSix.Source;
using EFT.CameraControl;
using EFT.Settings.Graphics;
using HarmonyLib;
using SPT.Reflection.Patching;
using System.Reflection;
using UnityEngine;

namespace AOSix.Patches
{
    // The game's SSAO setting lands here. Enabled: turn off EFT's HBAO / PostProcessing AO and drive AOSix
    // from the chosen quality. Disabled: vanilla runs.
    internal class SetSSAOPatch : ModulePatch
    {
        private static readonly FieldInfo HbaoField = AccessTools.Field(typeof(CameraManager), "_hbao");
        private static readonly FieldInfo AoField = AccessTools.Field(typeof(CameraManager), "_ambientOcclusion");

        private static CameraManager _last;
        private static ESSAOMode _lastMode = ESSAOMode.HighQuality;

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(CameraManager), nameof(CameraManager.SetSSAO));
        }

        [PatchPrefix]
        private static bool Prefix(CameraManager __instance, ESSAOMode ssaoMode)
        {
            _last = __instance;
            _lastMode = ssaoMode;
            AoRenderer.Mode = ssaoMode;
            if (!AoConfig.Enabled.Value || !AoAssets.Load()) return true;   // no bundle -> keep vanilla AO

            if (HbaoField?.GetValue(__instance) is Behaviour hbao) hbao.enabled = false;
            if (AoField?.GetValue(__instance) is Behaviour ao) ao.enabled = false;

            Camera cam = __instance.Camera;
            if (cam != null && cam.GetComponent<AoRenderer>() == null)
                cam.gameObject.AddComponent<AoRenderer>();
            return false;
        }

        // Enabled toggled live: re-run the setting so vanilla AO comes back / goes away.
        public static void Reapply()
        {
            if (_last != null) _last.SetSSAO(_lastMode);
        }
    }

    // The scope's camera (made by the game for the optic, mono in VR too): AOSix on it as well ("AO In Scopes" is
    // checked each frame by the renderer). The game copies the main camera's scattering, fog and post effects onto it,
    // but no AO.
    internal class OpticCameraAwakePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(OpticComponentUpdater), nameof(OpticComponentUpdater.Awake));
        }

        [PatchPostfix]
        private static void Postfix(OpticComponentUpdater __instance)
        {
            if (__instance == null || __instance.GetComponent<Camera>() == null || __instance.GetComponent<AoRenderer>() != null) return;
            __instance.gameObject.AddComponent<AoRenderer>().Scope = true;
        }
    }

    internal class AmbientLightInitPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(AmbientLight), nameof(AmbientLight.Initialize));
        }

        [PatchPostfix]
        private static void Postfix(AmbientLight __instance)
        {
            AoAmbient.Register(__instance);
        }
    }
}
