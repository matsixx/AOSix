// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using AOSix.Patches;
using AOSix.Source;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace AOSix
{
    [BepInPlugin("com.matsix.aosix", "AOSix", ModVersion.Text)]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource MyLog;

        public override void Load()
        {
            MyLog = Log;
            AoConfig.Bind(Config);

            new GameAoPatch().Enable();
            new AmbientRenderPatch().Enable();
            new CameraRenderPatch().Enable();
            new CameraDisposePatch().Enable();

            MyLog.LogInfo("AOSix loaded!");
        }
    }
}
