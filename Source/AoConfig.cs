// AOSix - ambient occlusion for Single Player Tarkov
// Copyright (C) 2026 matsix
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
// License version 3 as published by the Free Software Foundation. It is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See LICENSE.txt for the full license, or <https://www.gnu.org/licenses/>.

using BepInEx.Configuration;

namespace AOSix.Source
{
    internal sealed class ConfigurationManagerAttributes { public bool? IsAdvanced; }

    internal static class AoConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Intensity;
        public static ConfigEntry<float> Radius;
        public static ConfigEntry<float> RtRadius;
        public static ConfigEntry<float> Thickness;
        public static ConfigEntry<float> MaxScreenRadius;
        public static ConfigEntry<float> MinStep;
        public static ConfigEntry<float> MaxDistance;
        public static ConfigEntry<bool> OccludeCustomAmbient;
        public static ConfigEntry<bool> Scopes;
        public static ConfigEntry<bool> Bounce;
        public static ConfigEntry<float> BounceStrength;
        public static ConfigEntry<float> BounceRadius;
        public static ConfigEntry<float> BounceMaxBrightness;
        public static ConfigEntry<bool> ShowAO;
        public static ConfigEntry<bool> Debug;

        public static void Bind(ConfigFile cfg)
        {
            // Wipe the config on a version change (mirrors CloudSix) so renamed/retuned keys don't linger.
            string currentVersion = BepInEx.MetadataHelper.GetMetadata(typeof(Plugin)).Version.ToString();
            var version = cfg.Bind("Internal", "ConfigVersion", "", "Do not modify");
            if (version == null || version.Value != currentVersion)
            {
                cfg.Clear();
                System.IO.File.WriteAllText(cfg.ConfigFilePath, "");
                cfg.Reload();
                version = cfg.Bind("Internal", "ConfigVersion", currentVersion, "Do not modify");
                version.Value = currentVersion;
                cfg.Save();
                Plugin.MyLog.LogInfo($"Config reset for version {currentVersion}");
            }

            const string g = "1. General";
            Enabled = cfg.Bind(g, "Enabled", true,
                "Replace the game's SSAO with AOSix. Quality follows the in-game SSAO setting (Off = no AO; " +
                "Colored Highest Quality also tints the bounce light by surface color). Disabled = the game's own AO.");
            Intensity = cfg.Bind(g, "Intensity", 0.7f, new ConfigDescription(
                "AO strength. 1 = physically based; higher darkens contact shadows more.",
                new AcceptableValueRange<float>(0.25f, 4f)));
            Radius = cfg.Bind(g, "Radius", 1f, new ConfigDescription(
                "World-space reach of the occlusion, in meters.",
                new AcceptableValueRange<float>(0.2f, 4f)));
            RtRadius = cfg.Bind(g, "Radius Under Ray-Traced GI", 0.25f, new ConfigDescription(
                "The reach used instead of Radius while TraceSix's ray-traced light lights the picture (TraceSix's Ambient " +
                "Occlusion = ScreenSpace lays this AO on it). Its rays already shade corners and walls; past a short " +
                "reach the AO would darken them twice. This is for the contact detail the rays are too coarse for. " +
                "Also used round you where TraceSix's Fine Voxel AO shades (fading to Radius further out), for the same reason.",
                new AcceptableValueRange<float>(0.05f, 2f)));
            Thickness = cfg.Bind(g, "Thickness", 0.5f, new ConfigDescription(
                "How thick an occluder is assumed to be, in meters. Lower lets light pass behind thin things " +
                "(grass, poles, railings); higher treats everything as solid.",
                new AcceptableValueRange<float>(0.05f, 3f)));
            MaxScreenRadius = cfg.Bind(g, "Max Screen Radius", 50f, new ConfigDescription(
                "Cap on the radius in screen space, as % of screen height. Keeps AO on close objects (gun, hands) " +
                "sampling their own features instead of the whole screen. Vanilla HBAO uses ~256 px (24% at 1080p).",
                new AcceptableValueRange<float>(5f, 100f)));
            MinStep = cfg.Bind(g, "Min Step Pixels", 0f, new ConfigDescription(
                "Depth steps smaller than this many pixels (at their distance) are not occluders. Hides the false " +
                "AO line where road/terrain layers meet (meshes floating a few cm apart, a few px tall at road " +
                "distance) while the same few cm on the gun, dozens of px, keep their shading. 0 = off.",
                new AcceptableValueRange<float>(0f, 32f)));
            MaxDistance = cfg.Bind(g, "Max Distance", 500f, new ConfigDescription(
                "AO fades out toward this distance (starting at 35% of it).",
                new AcceptableValueRange<float>(20f, 500f)));
            OccludeCustomAmbient = cfg.Bind(g, "Occlude Custom Ambient", true,
                "EFT adds its sky ambient in a late pass that ignores AO, which washes the AO out. On = that " +
                "ambient is occluded too. Off = the game's original pass (for comparison).");
            Scopes = cfg.Bind(g, "AO In Scopes", true,
                "The picture seen through a scope gets the AO too, so it is shaded like what is around it. Costs one " +
                "more AO pass while aiming through a scope (its picture is smaller than the screen). Off = the scope's " +
                "picture without it.");

            const string b = "2. Bounce Light";
            Bounce = cfg.Bind(b, "Bounce Light", false,
                "EXPERIMENTAL. Adds the light that nearby lit surfaces throw back: colour bleeding from walls and " +
                "ground, a soft glow past the edge of sunlit patches, lamps lighting what is next to them. Gathered " +
                "on screen from the previous frame, so only what is in view contributes. Flatscreen only for now. " +
                "Quality follows the in-game SSAO setting.");
            BounceStrength = cfg.Bind(b, "Bounce Strength", 1f, new ConfigDescription(
                "How strong the bounced light is. 1 = as gathered.",
                new AcceptableValueRange<float>(0f, 4f)));
            BounceRadius = cfg.Bind(b, "Bounce Radius", 3f, new ConfigDescription(
                "How far away a surface can be and still light this one, in meters (also limited on screen by " +
                "Max Screen Radius). With TraceSix installed and lighting the picture this is capped at Radius (the " +
                "AO's): TraceSix already holds the light of everything farther than that, and adding it again would " +
                "count it twice.",
                new AcceptableValueRange<float>(0.5f, 10f)));
            BounceMaxBrightness = cfg.Bind(b, "Bounce Max Source Brightness", 8f, new ConfigDescription(
                "Brightest pixel the bounce may gather from. Keeps one glaring bulb or glint from flickering " +
                "across everything near it.", new AcceptableValueRange<float>(1f, 64f),
                new ConfigurationManagerAttributes { IsAdvanced = true }));

            const string d = "3. Debug";
            ShowAO = cfg.Bind(d, "Show AO Only", false, new ConfigDescription(
                "Replace the scene with the AO term.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));
            Debug = cfg.Bind(d, "Debug Log", false, new ConfigDescription(
                "Log the AO setup every few seconds.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));
        }
    }
}
