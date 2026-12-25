using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.iOS;
using UnityEngine.Rendering;

namespace OpenFifa.Editor
{
    /// <summary>
    /// iOS export for CI (.github/workflows/ipad.yml), iPad only unless -iosDevices universal is given.
    /// Applies every iOS player setting in code at build time and restores the previous values afterwards,
    /// so ProjectSettings/ is never rewritten.
    ///
    /// Entry points for -executeMethod:
    ///   OpenFifa.Editor.IosBuild.ExportFromCommandLine   (exports listed in -ipadExports, default "device,simulator")
    ///   OpenFifa.Editor.IosBuild.ExportDevice            (device SDK, signed for App Store / TestFlight)
    ///   OpenFifa.Editor.IosBuild.ExportSimulator         (simulator SDK, arm64, unsigned)
    ///
    /// Command-line options (each also readable from the env var in brackets):
    ///   -ipadOutDir build/ipad        [IPAD_OUT_DIR]       relative paths resolve against the repo root
    ///   -ipadExports device,simulator [IPAD_EXPORTS]
    ///   -ipadBuildNumber 176...       [IPAD_BUILD_NUMBER]  CFBundleVersion; default: 10-second ticks since epoch
    ///   -ipadMarketingVersion 0.1.0   [IPAD_MARKETING_VERSION] CFBundleShortVersionString; default: PlayerSettings
    ///   -ipadBundleId com.x.y         [IPAD_BUNDLE_ID]     default com.tshrjn.openfootball (ios-factory convention)
    ///   -appleTeamId ABCDE12345       [APPLE_TEAM_ID]      written as DEVELOPMENT_TEAM; may also be passed to xcodebuild
    ///   -ipadRosterPacks include      [IPAD_ROSTER_PACKS]  "exclude" removes StreamingAssets/Rosters/Packs and the
    ///                                                      commentary clips naming its players and clubs from the export,
    ///                                                      so the app ships only the fictional league (opd) and defaults to it
    ///   -iosDevices ipad              [IOS_DEVICES]        "universal" targets iPhone and iPad (UIDeviceFamily 1,2); default iPad only.
    ///                                                      Not wired into ipad.yml yet. Once an App Store version ships with iPhone
    ///                                                      support, later builds cannot drop it, so treat a universal upload as one-way.
    /// An option given with an empty value (e.g. an unquoted empty CI variable) falls back to its env var / default
    /// and never consumes the option after it.
    /// Device exports go to &lt;outDir&gt;/device, simulator exports to &lt;outDir&gt;/simulator.
    /// Any failure restores the captured player settings before the editor exits.
    /// </summary>
    public static class IosBuild
    {
        public const string DefaultBundleId = "com.tshrjn.openfootball";
        public const string ProductName = "OpenFootball";
        public const string MinimumIosVersion = "16.0";
        public const string ProvisioningProfilePrefix = "ios-factory ";

        /// <summary>Set while one of our exports runs, read by <see cref="IosBuildPostprocess"/>.</summary>
        internal static IosExportContext Current { get; private set; }

        /// <summary>Settings captured by <see cref="Run"/>; restored exactly once, by the finally or by <see cref="Fail"/>.</summary>
        private static IosSettingsSnapshot s_pendingRestore;

        /// <summary>True when this run strips the league packs from each export (-ipadRosterPacks exclude).</summary>
        private static bool s_excludeRosterPacks;

        /// <summary>Parses the <c>-iosDevices</c> value: "ipad" (or empty) for iPad only, "universal" for iPhone and iPad.</summary>
        public static bool TryParseUniversal(string value, out bool universal)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "ipad": universal = false; return true;
                case "universal": universal = true; return true;
                default: universal = false; return false;
            }
        }

        /// <summary>Xcode TARGETED_DEVICE_FAMILY for the export: "1,2" (iPhone and iPad) when universal, else "2" (iPad).</summary>
        public static string TargetedDeviceFamily(bool universal) => universal ? "1,2" : "2";

        [MenuItem("OpenFootball/Build/iPad (Device Xcode project)")]
        public static void ExportDevice() => Run(new[] { IosExportKind.Device });

        [MenuItem("OpenFootball/Build/iPad (Simulator Xcode project)")]
        public static void ExportSimulator() => Run(new[] { IosExportKind.Simulator });

        public static void ExportFromCommandLine()
        {
            var list = Option("ipadExports", "IPAD_EXPORTS", "device,simulator");
            var kinds = list.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(ParseKind)
                .Distinct()
                .ToArray();
            if (kinds.Length == 0)
            {
                Fail($"-ipadExports '{list}' names no export (use device, simulator or both)");
            }
            Run(kinds);
        }

        private static IosExportKind ParseKind(string s)
        {
            switch (s.Trim().ToLowerInvariant())
            {
                case "device": return IosExportKind.Device;
                case "simulator":
                case "sim": return IosExportKind.Simulator;
                default:
                    Fail($"unknown iPad export '{s}' (use device or simulator)");
                    return IosExportKind.Device;
            }
        }

        private static void Run(IosExportKind[] kinds)
        {
            var outDir = ResolveOutDir(Option("ipadOutDir", "IPAD_OUT_DIR", "build/ipad"));
            var bundleId = Option("ipadBundleId", "IPAD_BUNDLE_ID", DefaultBundleId);
            var buildNumber = Option("ipadBuildNumber", "IPAD_BUILD_NUMBER", "");
            if (string.IsNullOrEmpty(buildNumber))
            {
                buildNumber = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 10).ToString();
            }
            if (!buildNumber.All(c => char.IsDigit(c) || c == '.'))
            {
                Fail($"build number '{buildNumber}' must be digits and dots");
            }
            var marketingVersion = Option("ipadMarketingVersion", "IPAD_MARKETING_VERSION", "");
            var teamId = Option("appleTeamId", "APPLE_TEAM_ID", "");
            var rosterPacks = Option("ipadRosterPacks", "IPAD_ROSTER_PACKS", "include");
            if (!RosterPackExport.TryParseExclude(rosterPacks, out s_excludeRosterPacks))
            {
                Fail($"-ipadRosterPacks '{rosterPacks}' must be include or exclude");
            }
            var devices = Option("iosDevices", "IOS_DEVICES", "ipad");
            if (!TryParseUniversal(devices, out var universal))
            {
                Fail($"-iosDevices '{devices}' must be ipad or universal");
            }

            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.iOS &&
                !EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.iOS, BuildTarget.iOS))
            {
                Fail("could not switch the active build target to iOS (is the iOS module installed?)");
            }

            s_pendingRestore = IosSettingsSnapshot.Capture();
            var failed = false;
            try
            {
                foreach (var kind in kinds)
                {
                    var path = Path.Combine(outDir, kind == IosExportKind.Device ? "device" : "simulator");
                    var ctx = new IosExportContext(kind, bundleId, teamId, buildNumber, path, RepoRoot(), universal);
                    Apply(ctx, marketingVersion);
                    if (!Export(ctx))
                    {
                        failed = true;
                        break;
                    }
                }
            }
            finally
            {
                RestoreSettings();
            }
            if (failed)
            {
                Fail("iPad export failed (see the build report above)");
            }
        }

        private static void Apply(IosExportContext ctx, string marketingVersion)
        {
            var ios = NamedBuildTarget.iOS;
            PlayerSettings.SetApplicationIdentifier(ios, ctx.BundleId);
            PlayerSettings.productName = ProductName;
            PlayerSettings.enableFrameTimingStats = true;
            if (!string.IsNullOrEmpty(marketingVersion))
            {
                PlayerSettings.bundleVersion = marketingVersion;
            }
            PlayerSettings.iOS.buildNumber = ctx.BuildNumber;

            // iPad only by default (-iosDevices universal adds iPhone), landscape only, no multitasking
            // (a landscape-only iPad app must opt out of it).
            PlayerSettings.iOS.targetDevice = ctx.Universal ? iOSTargetDevice.iPhoneAndiPad : iOSTargetDevice.iPadOnly;
            if (ctx.Universal)
            {
                // The stick is often dragged up from the bottom edge, which is also the swipe-home gesture: make iOS
                // ask for a second swipe. iPad-only exports keep the project setting.
                PlayerSettings.iOS.deferSystemGesturesMode = SystemGestureDeferMode.BottomEdge;
            }
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;
            PlayerSettings.allowedAutorotateToPortrait = false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.iOS.requiresFullScreen = true;
            PlayerSettings.iOS.targetOSVersionString = MinimumIosVersion;

            // IL2CPP, ARM64 (1 = ARM64 for iOS), Metal only. "Optimize size" IL2CPP codegen keeps the
            // Xcode compile (the expensive macOS minutes) shorter.
            PlayerSettings.SetScriptingBackend(ios, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetArchitecture(ios, 1);
            PlayerSettings.SetIl2CppCompilerConfiguration(ios, Il2CppCompilerConfiguration.Release);
            PlayerSettings.SetIl2CppCodeGeneration(ios, Il2CppCodeGeneration.OptimizeSize);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { GraphicsDeviceType.Metal });

            if (ctx.Kind == IosExportKind.Device)
            {
                PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
                // Manual App Store signing, same identity and profile names ios-factory uses.
                // The postprocess step writes the per-target signing build settings.
                PlayerSettings.iOS.appleEnableAutomaticSigning = false;
                PlayerSettings.iOS.iOSManualProvisioningProfileType = ProvisioningProfileType.Distribution;
                PlayerSettings.iOS.appleDeveloperTeamID = ctx.TeamId;
            }
            else
            {
                PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;
                PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.ARM64;
            }
            EditorUserBuildSettings.iOSXcodeBuildConfig = XcodeBuildConfig.Release;
        }

        private static bool Export(IosExportContext ctx)
        {
            if (Directory.Exists(ctx.OutputPath))
            {
                Directory.Delete(ctx.OutputPath, true);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(ctx.OutputPath) ?? ".");

            // SinglePlayerMatch, LocalMultiplayerMatch, then the other enabled EditorBuildSettings scenes.
            var scenes = BuildScript.PlayerScenes();
            if (scenes.Length == 0)
            {
                Fail("no scenes to build (no SinglePlayerMatch/LocalMultiplayerMatch and none enabled in EditorBuildSettings)");
            }

            Debug.Log($"[IosBuild] exporting {ctx.Kind} Xcode project: bundle {ctx.BundleId}, build {ctx.BuildNumber}, " +
                      $"devices {(ctx.Universal ? "iPhone + iPad" : "iPad only")}, " +
                      $"scenes [{string.Join(", ", scenes)}] -> {ctx.OutputPath}");
            Current = ctx;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = ctx.OutputPath,
                target = BuildTarget.iOS,
                targetGroup = BuildTargetGroup.iOS,
                options = BuildOptions.None,
            });
            Current = null;

            var summary = report.summary;
            Debug.Log($"[IosBuild] {ctx.Kind}: {summary.result}, {summary.totalErrors} errors, " +
                      $"{summary.totalWarnings} warnings, {summary.totalTime}");
            if (summary.result != BuildResult.Succeeded) return false;
            if (s_excludeRosterPacks)
            {
                var streamingAssets = Path.Combine(ctx.OutputPath, RosterPackExport.IosRawDataDir);
                var removed = RosterPackExport.StripPacks(streamingAssets, out var error);
                if (removed < 0)
                {
                    Debug.LogError("[IosBuild] " + error);
                    return false;
                }
                var clips = RosterPackExport.StripPackNameClips(streamingAssets, out error);
                if (clips < 0)
                {
                    Debug.LogError("[IosBuild] " + error);
                    return false;
                }
                Debug.Log($"[IosBuild] {ctx.Kind}: removed {removed} league pack(s) and {clips} name clip(s) (index entry, file or both) " +
                          "outside the fictional league; the app ships only the fictional league");
            }
            else
            {
                Debug.Log($"[IosBuild] {ctx.Kind}: real-league packs INCLUDED, not for public builds " +
                          "(-ipadRosterPacks exclude removes them)");
            }
            return true;
        }

        private static string Option(string arg, string env, string fallback)
        {
            return IosBuildArgs.Resolve(Environment.GetCommandLineArgs(), arg, Environment.GetEnvironmentVariable(env), fallback);
        }

        /// <summary>Repository root: the parent of the Unity project folder (OpenFifa/).</summary>
        internal static string RepoRoot()
        {
            var projectRoot = Directory.GetParent(Application.dataPath);
            return (projectRoot?.Parent ?? projectRoot)?.FullName ?? Directory.GetCurrentDirectory();
        }

        private static string ResolveOutDir(string dir) =>
            Path.GetFullPath(Path.IsPathRooted(dir) ? dir : Path.Combine(RepoRoot(), dir));

        /// <summary>Puts back the settings captured by <see cref="Run"/>, if any are still pending. Safe to call twice.</summary>
        private static void RestoreSettings()
        {
            Current = null;
            var snapshot = s_pendingRestore;
            s_pendingRestore = null;
            snapshot?.Restore();
        }

        private static void Fail(string message)
        {
            Debug.LogError("[IosBuild] " + message);
            // EditorApplication.Exit does not unwind to Run's finally, so restore here first; otherwise the
            // overridden iOS settings would be saved into ProjectSettings/ when the editor quits.
            try
            {
                RestoreSettings();
            }
            catch (Exception e)
            {
                Debug.LogError("[IosBuild] could not restore player settings: " + e);
            }
            if (Application.isBatchMode)
            {
                EditorApplication.Exit(1);
            }
            throw new BuildFailedException(message);
        }
    }
}
