# Daro Unity SDK

[English](README.md) | [한국어](README.ko.md)

Daro Unity SDK는 Unity용 Daro 광고 미디에이션 어댑터입니다. 이 패키지는 MAX(AppLovin) 미디에이션 variant이며 Android와 iOS를 지원합니다.

## 설치

권장 설치 경로는 bootstrap installer입니다.

1. Daro 홈페이지 또는 이 저장소의 GitHub Releases에서 `DaroPackageInstaller.unitypackage`를 다운로드합니다.
2. Unity 프로젝트에 import합니다.
3. installer가 `Packages/manifest.json`에 OpenUPM scoped registry, EDM4U, `so.daro.unity` 의존성을 추가합니다.
4. 설치 후 Unity Editor 메뉴 막대에서 **Daro > Integration Manager**를 열어 프로젝트 설정을 검증합니다. `Daro`는 `Assets` 아래가 아니라 최상위 메뉴입니다.

## 요구사항

- Android: Unity 2021.3 LTS 이상 / iOS: Unity 2022.3 LTS 이상
- 타깃 플랫폼에 맞는 Android Build Support 및/또는 iOS Build Support
- iOS 내보내기: macOS 및 `xcode-select`로 선택한 Xcode 설치
- EDM4U. Bootstrap installer가 자동으로 설치합니다.

## 의존성

- Android는 prebuilt Unity wrapper AAR와 EDM4U가 해소하는 native mediation dependency를 사용합니다.
- iOS dependency는 Xcode project 생성 시 EDM4U/SwiftPM을 통해 해소됩니다. EDM4U 1.2.187 이상에서 iOS Resolver의 Swift Package Manager 설정을 켜세요. 기존 CocoaPods 프로젝트에서는 새 폴더로 내보내세요.

다른 CocoaPods 의존성이 없는 iOS 프로젝트는 **Assets → External Dependency Manager → iOS Resolver → Settings**에서 **CocoaPods Integration → None**으로 설정하세요. CocoaPods 도구 자동 설치와 빈 Podfile 생성을 끄고, EDM4U의 의존성 XML 로딩에 필요한 Podfile Generation은 켜둔 뒤 Editor를 재시작하세요. Daro 자체에는 CocoaPods가 필요하지 않습니다. 다른 플러그인이 Pods를 사용하면 해당 CocoaPods 통합은 유지하세요. 자세한 내용은 [해소 오류 진단](Documentation~/troubleshooting.md#edm4u--swiftpm--android-gradle-resolve-failures)을 참고하세요.

## 지원 광고 포맷

- Interstitial
- Rewarded
- App Open
- Banner
- Native
- Light Popup

## 문서

- [문서 인덱스](https://github.com/delightroom/DaroUnitySDK/tree/main/SDK/Documentation~)
- [Integration guide](https://github.com/delightroom/DaroUnitySDK/blob/main/SDK/Documentation~/integration.md)
- [API reference](https://github.com/delightroom/DaroUnitySDK/blob/main/SDK/Documentation~/api-reference.md)
