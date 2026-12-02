# Daro Unity SDK

[English](README.md) | [한국어](README.ko.md)

Daro ad mediation adapter for Unity. This package is the MAX (AppLovin) mediation variant and supports Android and iOS.

## Installation

The recommended installation path is the bootstrap installer.

1. Download `DaroPackageInstaller.unitypackage` from the Daro website or from this repository's GitHub Releases.
2. Import it into your Unity project.
3. The installer patches `Packages/manifest.json` with the OpenUPM scoped registry, EDM4U, and `so.daro.unity`.
4. After installation, open **Daro > Integration Manager** from the Unity Editor menu bar to validate project setup. `Daro` is a top-level menu, not an entry under `Assets`.

## Requirements

- Android: Unity 2021.3 LTS or newer; iOS: Unity 2022.3 LTS or newer
- Android Build Support and/or iOS Build Support for your target platforms
- iOS export: macOS with Xcode installed and selected via `xcode-select`
- EDM4U, installed by the bootstrap installer

## Dependencies

- Android uses a prebuilt Unity wrapper AAR plus native mediation dependencies resolved by EDM4U.
- iOS dependencies are resolved through EDM4U/SwiftPM during Xcode project generation. Enable Swift Package Manager in the iOS Resolver settings (EDM4U 1.2.187+). Export to a fresh folder when migrating from CocoaPods.

For iOS projects without other CocoaPods dependencies, set **CocoaPods Integration → None** in **Assets → External Dependency Manager → iOS Resolver → Settings**. Disable automatic CocoaPods tool installation and empty Podfile generation, keep Podfile Generation enabled for EDM4U's dependency XML loading, then restart the Editor. Daro itself does not require CocoaPods. If another plugin needs Pods, keep its CocoaPods integration enabled. See [resolve troubleshooting](Documentation~/troubleshooting.md#edm4u--swiftpm--android-gradle-resolve-failures).

## Supported ad formats

- Interstitial
- Rewarded
- App Open
- Banner
- Native
- Light Popup

## Documentation

- [Documentation index](https://github.com/delightroom/DaroUnitySDK/tree/main/SDK/Documentation~)
- [Integration guide](https://github.com/delightroom/DaroUnitySDK/blob/main/SDK/Documentation~/integration.md)
- [API reference](https://github.com/delightroom/DaroUnitySDK/blob/main/SDK/Documentation~/api-reference.md)
