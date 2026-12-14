using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Daro.Internal;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;
using UnityEditor.iOS.Xcode.Extensions;
// `UnityEditor.iOS.Xcode` ships with the iOS Build Support module — usable from
// any build target as long as the module is installed. The previous `#if UNITY_IOS`
// guards made ApplyPlistChanges a no-op when EditMode tests ran with the active
// target on Standalone/Android — they're dropped intentionally.

namespace Daro.Editor
{
    // EDM4U owns SwiftPM product references. This hook resolves them before
    // injecting credentials into the source plist, before Xcode signs the app.
    public static class DaroIosPostProcessor
    {
        [PostProcessBuild(45)]
        public static void PrepareIntegrationKey(BuildTarget target, string pathToBuiltProject)
        {
            if (target != BuildTarget.iOS) return;
            var settings = DaroSettingsLocator.FindOrNull();
            if (settings == null || string.IsNullOrWhiteSpace(settings.iosIntegrationKey)) return;
            WriteIntegrationKeyEnvelope(settings.iosIntegrationKey,
                Path.Combine(pathToBuiltProject, "Info.plist"));
        }

        internal static void WriteIntegrationKeyEnvelope(string envelope, string plistFullPath)
        {
            var plist = new PlistDocument();
            plist.ReadFromFile(plistFullPath);
            plist.root.SetString("DaroIntegrationKey", envelope);
            plist.WriteToFile(plistFullPath);
        }

        // Run after EDM4U adds the Swift package product to the exported project.
        // The tool is delivered inside the checksum-verified bridge artifact.
        // Never decrypt keys in C# or modify the signed app's output plist.
        [PostProcessBuild(100)]
        public static void ResolvePackagesAndInjectIntegrationKey(BuildTarget target, string pathToBuiltProject)
        {
            if (target != BuildTarget.iOS) return;
            var settings = DaroSettingsLocator.FindOrNull();
            if (settings == null || string.IsNullOrWhiteSpace(settings.iosIntegrationKey)) return;

            pathToBuiltProject = Path.GetFullPath(pathToBuiltProject);
            var projectPath = Path.Combine(pathToBuiltProject, "Unity-iPhone.xcodeproj");
            var packagesPath = Path.Combine(pathToBuiltProject, "DaroSourcePackages");
            RunBuildTool("/usr/bin/xcodebuild",
                "-resolvePackageDependencies -project " + QuoteArgument(projectPath) +
                " -scheme Unity-iPhone -clonedSourcePackagesDirPath " + QuoteArgument(packagesPath),
                pathToBuiltProject, "SwiftPM dependency resolution", 600000);

            var tool = Path.Combine(packagesPath,
                "artifacts/daro-ios-sdk/DaroObjCBridge/Scripts/daro");
            if (!File.Exists(tool))
                throw new BuildFailedException("[Daro] SwiftPM did not provide the DaroObjCBridge key tool. " +
                    "Enable Swift Package Manager in External Dependency Manager > iOS Resolver settings " +
                    "and export to a fresh folder.");

            var plistPath = Path.Combine(pathToBuiltProject, "Info.plist");
            RunBuildTool(tool, "platform-key --plist " + QuoteArgument(plistPath) + " --inject",
                pathToBuiltProject, "INTEGRATION KEY injection", 30000);
            VerifyInjectedKeys(plistPath);

            // EDM4U links the product to UnityFramework. Its dynamic dependencies
            // must also be embedded in the app that loads UnityFramework.
            // Binary targets can live in artifacts/ or directly in checkouts/.
            // Keep the checksum-verified vendor artifacts unchanged.
            // SwiftPM already processes each XCFramework into BUILT_PRODUCTS_DIR.
            // Embed that product to avoid a second ProcessXCFramework producer.
            EmbedFrameworkPaths(pathToBuiltProject,
                FindSwiftPackageDynamicFrameworkNames(packagesPath), PBXSourceTree.Build);
            CopySwiftPackageResources(pathToBuiltProject);
        }

        private static void CopySwiftPackageResources(string pathToBuiltProject)
        {
            var pbxPath = PBXProject.GetPBXProjectPath(pathToBuiltProject);
            var pbx = new PBXProject();
            pbx.ReadFromFile(pbxPath);
            var mainTargetGuid = pbx.GetUnityMainTargetGuid();
            // Resource-bearing targets in the DaroObjCBridgeAds graph.
            // Recheck these when updating the native dependency pin.
            // Copy SwiftPM's processed bundles, including generated resources,
            // rather than raw checkout directories or a second package link.
            foreach (var bundle in new[] { "PrebidMobile_PrebidMobile.bundle", "AdsGlobalPackage_AdsGlobalPackage.bundle" })
            {
                var fileGuid = pbx.AddFile(bundle, bundle, PBXSourceTree.Build);
                pbx.AddFileToBuild(mainTargetGuid, fileGuid);
            }
            pbx.WriteToFile(pbxPath);
        }

        internal static List<string> FindSwiftPackageDynamicFrameworkNames(string packagesPath)
        {
            var xcframeworks = Directory.GetDirectories(packagesPath, "*.xcframework", SearchOption.AllDirectories);
            return FindVendoredDynamicFrameworks(xcframeworks, packagesPath)
                .SelectMany(relative => Directory.GetDirectories(
                    Path.Combine(packagesPath, relative, "ios-arm64"), "*.framework"))
                .Where(framework => IsDynamicMachO(Path.Combine(framework,
                    Path.GetFileNameWithoutExtension(framework))))
                .Select(Path.GetFileName).Distinct().ToList();
        }

        internal static string QuoteArgument(string value)
            => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static void RunBuildTool(string executable, string arguments, string workingDirectory,
            string operation, int timeoutMs)
        {
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            try
            {
                using var process = System.Diagnostics.Process.Start(start);
                // Drain both streams concurrently; tool output may contain credentials.
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(timeoutMs))
                {
                    process.Kill();
                    throw new BuildFailedException("[Daro] " + operation + " timed out. Retry the iOS export.");
                }
                System.Threading.Tasks.Task.WaitAll(stdout, stderr);
                if (process.ExitCode != 0)
                    throw new BuildFailedException("[Daro] " + operation + " failed (exit " +
                        process.ExitCode + "). Check package access and the iOS INTEGRATION KEY, then retry.");
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new BuildFailedException("[Daro] Cannot run " + operation +
                    ". Verify Xcode is installed and the resolved Daro key tool is executable.");
            }
        }

        internal static void VerifyInjectedKeys(string plistPath)
        {
            var missing = MissingInjectedKeys(plistPath);
            if (missing.Count > 0)
                throw new BuildFailedException("[Daro] INTEGRATION KEY was not injected — Info.plist is missing " +
                    string.Join(", ", missing) + ". Correct the iOS INTEGRATION KEY and re-export.");
        }

        internal static List<string> MissingInjectedKeys(string plistFullPath)
        {
            var plist = new PlistDocument();
            plist.ReadFromFile(plistFullPath);
            var root = plist.root;

            var missing = new List<string>();
            foreach (var key in InjectedPlistKeys)
            {
                if (!root.values.TryGetValue(key, out var element)) { missing.Add(key); continue; }

                string value;
                try { value = element.AsString(); }
                catch { value = null; }          // 문자열이 아니면 우리가 아는 모양이 아니다
                if (string.IsNullOrEmpty(value)) missing.Add(key);
            }
            return missing;
        }

        internal static readonly string[] InjectedPlistKeys =
        {
            "GADApplicationIdentifier",
            "DaroAppKey",
            "DaroAppLovinSdkKey",
            "DaroAppLovinAdReviewKey",
        };

        [PostProcessBuild(50)]
        public static void OnPostProcessBuild(BuildTarget target, string pathToBuiltProject)
        {
            if (target != BuildTarget.iOS) return;

            var settings = DaroSettingsLocator.FindOrNull();
            if (settings == null) return; // validator already blocked

            var plistPath = Path.Combine(pathToBuiltProject, "Info.plist");
            ApplyPlistChanges(settings, plistPath, LoadSkAdNetworkIds());
            EnableObjCExceptionsOnUnityFramework(pathToBuiltProject);
        }

        // DaroUnityBridge.mm 의 DestroyAll 안 per-helper @try/@catch (shutdown
        // best-effort teardown isolation) 를 위해 ObjC exceptions 활성화. Unity
        // 가 export 한 Xcode project 의 default 가 NO 라서 안 켜면 컴파일 실패.
        // Daro plugins (Plugins/iOS/*) 는 UnityFramework target 에 attach 되므로
        // main Unity-iPhone target 은 default(NO) 유지.
        private static void EnableObjCExceptionsOnUnityFramework(string pathToBuiltProject)
        {
            var pbxPath = PBXProject.GetPBXProjectPath(pathToBuiltProject);
            var pbx = new PBXProject();
            pbx.ReadFromFile(pbxPath);

            var unityFrameworkGuid = pbx.GetUnityFrameworkTargetGuid();
            pbx.SetBuildProperty(unityFrameworkGuid, "GCC_ENABLE_OBJC_EXCEPTIONS", "YES");

            // shim 에 Swift 소스가 없어도 SWIFT_VERSION 은 유지한다.
            //
            // 그래도 지우지 않는 이유: 통합 pod(DaroObjCBridge)이 Swift 를 품은
            // static framework 라, 호스트 타깃의 Swift 설정이 링크에 관여할 수
            // 있다. 안 쓰이면 무해하고 필요했는데 지우면 앱 기동 시점에 터진다 —
            // 비용이 비대칭이라 남기는 쪽을 골랐다.
            //
            // 이 설정을 제거하려면 iOS 실빌드에서 Swift 링크가 유지되는지 확인한다.
            pbx.SetBuildProperty(unityFrameworkGuid, "SWIFT_VERSION", "5.0");

            // -ObjC 가 없으면 미디에이션 어댑터가 링크에서 빠져 AdMob·MAX 외 네트워크 광고가 나오지 않는다.
            pbx.AddBuildProperty(unityFrameworkGuid, "OTHER_LDFLAGS", "-ObjC");

            pbx.WriteToFile(pbxPath);
        }

        // -- Plist seam (testable) -------------------------------------------

        internal static void ApplyPlistChanges(
            DaroSettings settings,
            string plistFullPath,
            IEnumerable<string> skAdNetworkIds)
        {
            if (settings == null) return;

            var plist = new PlistDocument();
            plist.ReadFromFile(plistFullPath);
            var root = plist.root;

            // The envelope is written at order 45; the resolved SwiftPM tool
            // injects credentials at order 100.

            // ATT description — inject when set. validator gates empty.
            if (!string.IsNullOrEmpty(settings.attPromptDescription))
                root.SetString("NSUserTrackingUsageDescription", settings.attPromptDescription);

            // SKAdNetworkItems — merge-additive (dedupe by SKAdNetworkIdentifier).
            MergeSkAdNetworkItems(root, skAdNetworkIds);

            plist.WriteToFile(plistFullPath);
        }

        private static void MergeSkAdNetworkItems(PlistElementDict root, IEnumerable<string> idsToAdd)
        {
            if (idsToAdd == null) return;
            var idsList = idsToAdd.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
            if (idsList.Count == 0 && !root.values.ContainsKey("SKAdNetworkItems")) return;

            var array = root.values.ContainsKey("SKAdNetworkItems")
                ? root.values["SKAdNetworkItems"].AsArray()
                : root.CreateArray("SKAdNetworkItems");

            // Existing identifiers — collect to dedupe.
            var existing = new HashSet<string>();
            foreach (var item in array.values)
            {
                var dict = item.AsDict();
                if (dict.values.TryGetValue("SKAdNetworkIdentifier", out var idVal))
                    existing.Add(idVal.AsString());
            }

            foreach (var id in idsList)
            {
                if (existing.Contains(id)) continue;
                array.AddDict().SetString("SKAdNetworkIdentifier", id);
                existing.Add(id);
            }
        }

        // -- Embed vendored dynamic xcframeworks (callbackOrder 90) ---------
        //
        // Why a separate callback at 90: EDM4U's pod-install runs at order 50
        // (BUILD_ORDER_INSTALL_PODS), so Pods/ exists only after that. The
        // existing OnPostProcessBuild(50) above does plist work that doesn't
        // depend on Pods/, so it's fine to share order 50 with EDM4U.
        // This embed pass must read Pods/ → split it out at 90.
        //
        // What it fixes: Unity 2019.3+ writes the Podfile with `use_frameworks!
        // :linkage => :static` (EDM4U default `PodfileStaticLinkFrameworks`).
        // Pods are attached to the `UnityFramework` target only — the .app
        // target `Unity-iPhone` has no pods declared. In that combination
        // CocoaPods does *not* generate any frameworks.sh embed script, so
        // vendored *dynamic* xcframeworks (전이로 딸려오는 미디에이션 네트워크
        // 프레임워크 — AppLovinSDK, InMobiSDK, MolocoSDK 등)
        // never reach `Unity-iPhone.app/Frameworks/` and dyld fails at app
        // launch (`Library not loaded: @rpath/<X>.framework/<X>`).
        //
        // Industry reference: AppLovin MAX Unity Plugin's `AppLovinPostProcessiOS.
        // EmbedDynamicLibrariesIfNeeded` does the same pattern at order 90 —
        // walk Pods/, find vendored dynamic frameworks, register each via
        // `PBXProject.AddFileToEmbedFrameworks(unityMainTargetGuid, ...)`. The
        // resulting Xcode "Embed Frameworks" build phase handles slice
        // selection (ios-arm64 vs simulator) and codesigning natively.
        [PostProcessBuild(90)]
        public static void EmbedDynamicFrameworks(BuildTarget target, string pathToBuiltProject)
        {
            if (target != BuildTarget.iOS) return;

            var podsDir = Path.Combine(pathToBuiltProject, "Pods");
            if (!Directory.Exists(podsDir)) return; // EDM4U disabled or "Generate Podfile" off

            var xcframeworks = Directory.GetDirectories(podsDir, "*.xcframework", SearchOption.AllDirectories);

            // Xcode 16's `builtin-process-xcframework` step (under `[CP] Copy
            // XCFrameworks`) bails with "The signature of X.xcframework cannot
            // be verified" when the vendor's signing cert is revoked. Observed
            // on MolocoSDK 3.12.1 (CSSMERR_TP_CERT_REVOKED). Stripping
            // `_CodeSignature/` makes Xcode treat the framework as unsigned at
            // copy time; the Embed Frameworks phase then re-signs each slice
            // with the consumer's dev identity via CodeSignOnCopy. App Store
            // submission validates the consumer's final signature on the
            // embedded framework — original vendor sig is not what Apple
            // checks at distribution time.
            StripInvalidVendorSignatures(xcframeworks);

            if (!ShouldEmbedDynamicLibraries(pathToBuiltProject)) return;

            var frameworkRelPaths = FindVendoredDynamicFrameworks(xcframeworks, pathToBuiltProject);
            EmbedFrameworkPaths(pathToBuiltProject, frameworkRelPaths);
        }

        private static void EmbedFrameworkPaths(string pathToBuiltProject, List<string> frameworkRelPaths,
            PBXSourceTree sourceTree = PBXSourceTree.Source)
        {
            if (frameworkRelPaths.Count == 0) return;

            var pbxPath = PBXProject.GetPBXProjectPath(pathToBuiltProject);
            var pbx = new PBXProject();
            pbx.ReadFromFile(pbxPath);
            var mainTargetGuid = pbx.GetUnityMainTargetGuid();

            foreach (var rel in frameworkRelPaths)
            {
                var fileGuid = pbx.AddFile(rel, rel, sourceTree);
                pbx.AddFileToEmbedFrameworks(mainTargetGuid, fileGuid);
            }

            pbx.WriteToFile(pbxPath);
            DaroLog.Info("Build",
                $"Embedded {frameworkRelPaths.Count} vendored dynamic frameworks into Unity-iPhone");
        }

        private const string UnityIPhoneTargetMarker = "target 'Unity-iPhone' do";
        private const string StaticLinkageMarker = "use_frameworks! :linkage => :static";
        private const string DynamicLinkageMarker = "use_frameworks! :linkage => :dynamic";
        private const string BareUseFrameworksMarker = "use_frameworks!";

        // Truth table (matches AppLovin MAX Unity Plugin convention):
        //
        //   |                       | :linkage=>:dynamic | :linkage=>:static | bare use_frameworks! | none  |
        //   | Unity-iPhone present  | false              | true              | false                | false |
        //   | Unity-iPhone absent   | true               | true              | true                 | true  |
        //
        // When Unity-iPhone target + non-static linkage, CocoaPods auto-generates
        // frameworks.sh and embeds; we'd duplicate. Only :static (or no
        // Unity-iPhone target) needs us to step in.
        internal static bool ShouldEmbedDynamicLibraries(string buildPath)
        {
            var podfilePath = Path.Combine(buildPath, "Podfile");
            if (!File.Exists(podfilePath)) return false;

            var lines = File.ReadAllLines(podfilePath);
            var hasUnityIPhoneTarget = lines.Any(l => l.Contains(UnityIPhoneTargetMarker));
            if (!hasUnityIPhoneTarget) return true;

            var staticIdx = Array.FindIndex(lines, l => l.Contains(StaticLinkageMarker));
            if (staticIdx == -1) return false;

            // CocoaPods uses the last `use_frameworks!` directive when multiple appear.
            var dynamicIdx = Array.FindIndex(lines, l => l.Contains(DynamicLinkageMarker));
            var bareIdx = Array.FindIndex(lines, l => l.Trim() == BareUseFrameworksMarker);
            return staticIdx > dynamicIdx && staticIdx > bareIdx;
        }

        // Returns paths relative to `buildPath`. Only emits xcframeworks whose
        // ios-arm64 slice carries a Mach-O dylib — static archives and
        // missing-slice wrappers are skipped (embedding a static .framework
        // would crash dyld). Xcode's Embed Frameworks phase handles
        // per-config slice selection from the wrapper.
        internal static List<string> FindVendoredDynamicFrameworks(IEnumerable<string> xcframeworks, string buildPath)
        {
            var results = new List<string>();
            // Trailing separator prevents `/build` from spuriously matching `/build-other`.
            var normalizedBuildPath = Path.GetFullPath(buildPath).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;

            foreach (var xcfw in xcframeworks)
            {
                var sliceDir = Path.Combine(xcfw, "ios-arm64");
                if (!Directory.Exists(sliceDir)) continue;

                var probedDynamic = false;
                foreach (var fw in Directory.GetDirectories(sliceDir, "*.framework"))
                {
                    var fwName = Path.GetFileNameWithoutExtension(fw);
                    var binary = Path.Combine(fw, fwName);
                    if (!File.Exists(binary)) continue;
                    if (IsDynamicMachO(binary)) { probedDynamic = true; break; }
                }
                if (!probedDynamic) continue;

                var normalizedXcfw = Path.GetFullPath(xcfw);
                if (!normalizedXcfw.StartsWith(normalizedBuildPath, StringComparison.Ordinal)) continue;

                results.Add(normalizedXcfw.Substring(normalizedBuildPath.Length));
            }
            return results;
        }

        // Conservative: only drops signatures that would already make Xcode
        // fail. Untouched when verify succeeds or no signature is present.
        internal static void StripInvalidVendorSignatures(IEnumerable<string> xcframeworks)
        {
            foreach (var xcfw in xcframeworks)
            {
                var rootSig = Path.Combine(xcfw, "_CodeSignature");
                if (!Directory.Exists(rootSig)) continue;
                if (CodesignVerifyOk(xcfw)) continue;

                Directory.Delete(rootSig, true);
                foreach (var slice in Directory.GetDirectories(xcfw))
                {
                    foreach (var fw in Directory.GetDirectories(slice, "*.framework"))
                    {
                        var fwSig = Path.Combine(fw, "_CodeSignature");
                        if (Directory.Exists(fwSig)) Directory.Delete(fwSig, true);
                    }
                }
                DaroLog.Warn("Build",
                    $"Stripped invalid/revoked signature from {Path.GetFileName(xcfw)}; " +
                    "consumer's dev identity will re-sign on embed.");
            }
        }

        internal static bool CodesignVerifyOk(string path)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "/usr/bin/codesign",
                    Arguments = $"--verify --strict \"{path}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var p = System.Diagnostics.Process.Start(psi);
                p.WaitForExit();
                return p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // codesign binary not reachable (non-macOS host running the
                // hook by mistake). Treat as OK so we don't strip blindly.
                return true;
            }
        }

        // ios-arm64 slice is little-endian, so Mach-O 64 magic surfaces as
        // 0xfeedfacf via BitConverter; filetype field at offset 12 must be 6
        // (MH_DYLIB). Static archives use `!<arch>\n` and fail the magic check.
        internal static bool IsDynamicMachO(string binaryPath)
        {
            try
            {
                using var fs = new FileStream(binaryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var hdr = new byte[16];
                if (fs.Read(hdr, 0, 16) != 16) return false;

                var magic = BitConverter.ToUInt32(hdr, 0);
                bool is64 = magic == 0xfeedfacf;
                bool is32 = magic == 0xfeedface;
                if (!is64 && !is32) return false;

                var filetype = BitConverter.ToUInt32(hdr, 12);
                const uint MH_DYLIB = 6;
                return filetype == MH_DYLIB;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        // -- SKAdNetwork ID source -------------------------------------------

        // Reads SDK/Editor/DaroSkAdNetworkIds.txt — one ID per line, '#' comments allowed.
        // v1 ships as placeholder; populate with Daro/AppLovin SKAdNetwork list later.
        internal static IEnumerable<string> LoadSkAdNetworkIds()
        {
            var guids = AssetDatabase.FindAssets("DaroSkAdNetworkIds t:TextAsset");
            if (guids.Length == 0) return System.Array.Empty<string>();

            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.TextAsset>(
                AssetDatabase.GUIDToAssetPath(guids[0]));
            if (asset == null) return System.Array.Empty<string>();

            return asset.text
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => !string.IsNullOrEmpty(line) && !line.StartsWith("#"));
        }
    }
}
