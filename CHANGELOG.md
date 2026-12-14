# Changelog

## [0.3.3](https://github.com/lsj5031/AskDroid-win/compare/v0.3.2...v0.3.3) (2026-12-14)


### Bug Fixes

* keep Droid read-only autonomy from breaking every turn ([598c360](https://github.com/lsj5031/AskDroid-win/commit/598c3609a2f948e78d87d8881cf136dcf3671845))
* keep the screenshot tool out of the real answers folder ([03d6b1b](https://github.com/lsj5031/AskDroid-win/commit/03d6b1b7633423c2c33690dbcc032e38d373db56))

## [0.3.2](https://github.com/lsj5031/AskDroid-win/compare/v0.3.1...v0.3.2) (2026-12-11)


### Bug Fixes

* keep the floating-window shadow inside the transparent margin ([64838a9](https://github.com/lsj5031/AskDroid-win/commit/64838a972c38a1591a8f89eacd0e03f01920d8b0))

## [0.3.1](https://github.com/lsj5031/AskDroid-win/compare/v0.3.0...v0.3.1) (2026-11-30)


### Bug Fixes

* align HUD, history and capture-audit behavior with their intent ([2c16c08](https://github.com/lsj5031/AskDroid-win/commit/2c16c08346c8192d70bab449a531fb6753c026be))
* isolate UI capture and correct clipboard and audit behavior ([ac1e59b](https://github.com/lsj5031/AskDroid-win/commit/ac1e59b232ac0e2f9e27da38275c6343f3ab7028))
* keep UI event failures from terminating the tray app ([aff3a65](https://github.com/lsj5031/AskDroid-win/commit/aff3a658b37f5cedd43b35572e0a2517ee4ede6d))
* make HUD, settings and history readable and fit on screen ([0564a52](https://github.com/lsj5031/AskDroid-win/commit/0564a52dbfa43a902b4fbb8dffd049ad667d1b0a))
* remove fixed engine turn deadline ([547c4b8](https://github.com/lsj5031/AskDroid-win/commit/547c4b894f331bc79f04d775a318e1038a9fd613))
* render blockquotes and strip &gt; markers when copying answers ([e821ce0](https://github.com/lsj5031/AskDroid-win/commit/e821ce0808032fd391f3ca05a0b33279fd2a7119))
* restore resumed session transcript and activity ([360a602](https://github.com/lsj5031/AskDroid-win/commit/360a60226376fae335fb05a055f4e6b939b95c9d))

## [0.3.0](https://github.com/lsj5031/AskDroid-win/compare/v0.2.0...v0.3.0) (2026-09-23)

AskDroid for Windows 0.3.0 adds session recovery and a broad UI/Markdown refinement pass.

### Highlights

* browse and resume saved Pi and Droid sessions, including sessions from other workspaces
* adaptive light/dark themes, refined HUD/pill/settings workflows, and improved mixed-DPI placement
* Markdown tables, theme-aware code blocks, and CJK font fallbacks
* safer global hotkey validation, single-instance activation, and capture shielding while answers run
* better streaming, queue/steer controls, error states, accessibility announcements, and session status

## [0.2.0](https://github.com/lsj5031/AskDroid-win/compare/v0.1.0...v0.2.0) (2026-09-21)

AskDroid for Windows 0.2.0 brings the portable conversation features from the macOS release to Windows.

### Highlights

* Pi is now the default engine, with persistent Pi and Droid sessions
* multi-turn transcript with steering, client-side queueing, interruption, retry, reset, titles, and context usage
* living Markdown archive files with image preservation across queued and retried turns
* engine-aware settings, binary discovery, reasoning options, and 60-minute idle session expiry
