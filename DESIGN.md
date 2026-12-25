# DESIGN.md — Blofinder Studio Apps (Microsoft Fluent 2 + Atlassian Design)

## 1. Design System Basis
- **Microsoft Fluent 2 (4px Scale):** 4px 단위 간격으로 밀집된 설정·팝업 UI의 위계와 컴포넌트 그룹핑 제어.
- **Atlassian Design System (Global Spacing):** 확장 팝업, 옵션 페이지, 데스크톱 설정 창 간 여백·모서리·피드백 배너 일관성 유지.

## 2. Tokens
- **Spacing (4px scale):** `4, 8, 12, 16, 20, 24, 32px`
- **Radius (차기 UI 개편 목표값):** `6px` (pill/input), `8px` (button), `12px` (card/callout)
- **Popup / Narrow Window (`400px`):** 상단바 `[상태 칩 1개 + 요약 1줄(nowrap, ellipsis, title 툴팁)]`, 탭 라벨·상태 줄 우측 잘림 금지.
- **App PIN Guard (Avalonia XAML):** `ResourceDictionary` 공용 간격·컬러·반경 키 매핑.

## 3. Pre-Merge Visual Verification
- Mirrovia(웹/확장): Playwright `400px` 팝업 + `1280px` 옵션 실화면 캡처 검사.
- App PIN Guard: `Windows 실기기` 실화면 스모크 캡처 검사.
