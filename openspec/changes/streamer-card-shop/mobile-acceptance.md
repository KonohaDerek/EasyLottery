# Mobile and browser acceptance (#339, #341, #343)

Owner direction 2026-12-05: use Mac mini for native simulator/emulator acceptance and Playwright for browser acceptance. Android is the phase-one release gate; iOS Safari web is required; native iOS simulator is supplementary and does not imply native store release.

## Host readiness (run on Mac mini, not CI Linux)

Use a dedicated non-admin test account and isolated test workspace. Do not expose production credentials, NAS or personal directories to test jobs. Never run unreviewed PR code on the personal self-hosted computer. Prefer manually invoked, reviewed-commit test runs; any future runner registration requires a dedicated runner and explicitly approved repository/host isolation. Do not enable automatic PR-triggered jobs on this host.

Read-only preflight:

```sh
uname -m
sw_vers
for cmd in git node npm java adb emulator maestro xcodebuild xcrun; do
  command -v "$cmd" || printf 'MISSING: %s\n' "$cmd"
done
adb devices -l
emulator -list-avds
xcodebuild -version
xcrun simctl list devices available
maestro --version
```

Record architecture, versions, AVD/simulator names and boot status. Use an architecture-compatible Android system image, an isolated test AVD, Xcode simulator runtime, Maestro, and Expo development build. Install missing prerequisites on the Mac only after confirming the environment; no production data or credentials. App must be built from the exact accepted commit; use a dedicated local/test Hub, seeded test viewer/account, deterministic 20-card test catalog and ten-card redemption fixture. Never use paid donations or live redemption codes.

## Test matrix

| ID | Surface / execution | Expected evidence |
|---|---|---|
| WEB-01 | Playwright desktop + mobile viewport, admin A3 | PNG/JPEG/WebP regression, valid GIF preview, original checksum, animation metadata, 3:4 crop, static thumbnail, invalid/over-limit rejection |
| WEB-02 | Playwright admin ZIP | 20 drafts, 8/6/4/2 tier counts, manifest/hash validation, repeat import no duplicates, invalid archive atomic failure, no AI calls |
| HUB-01 | .NET integration | All media versions visible only after successful catalog switch; failed publication preserves prior snapshot; tenant isolation, legacy static assets work |
| WEB-03 | Playwright mobile web and OBS | Ten backs in ring, scissors stage, arbitrary reveal order, actual results match fixture, OBS auto mode, skip and reduced motion |
| APP-01 | Android emulator via Maestro | Sign-in, redeem fixed test code, ten backs, reveal, all ten instances in collection; repeat/restart never duplicates |
| APP-02 | Android emulator via Maestro | Four rarity labels/effects, static grid thumbnails, visible GIF detail, no second embedded effect, failed media and reduced-motion still show thumbnail |
| APP-03 | Android emulator + real Android confirmation | Background/resume, restricted capture, static watermarked wallpaper; capture and wallpaper confirmed on real device |
| WEB-04 | Playwright WebKit mobile emulation + real Safari spot check | iOS Safari web fallback and reveal; native iOS release not implied |
| IOS-01 | Xcode Simulator + Maestro, supplementary | Shared RN navigation and GIF playback if native build available; does not block Android release |
| PERF-01 | Android actual device + OBS | Record playback smoothness, memory, decode latency and fallback; capture short traces and compare against baseline |

GIF playback proof requires sampling multiple rendered frames at known timestamps or a short video; a single screenshot is insufficient. Use deterministic fixture animations with distinct frames. Keep assertions on stable accessibility identifiers, not image recognition alone. Export screenshots, logs, test reports, videos and fixture checksums without credentials; attach exact tested commit SHA, device/OS and pass/fail/blocked status. Functional tests cannot pass before #339/#340/#341/#342/#343 features are implemented. Production release additionally requires approved owner asset review.

## Existing evidence and current blockers

CI #510 on PR #369 head 198702b96dc986bd870e71752121db83faed5d44: OpenSpec strict 52/52, Vue 208, Domain 112, API 176, Hub 44, Playwright 152 passed. Existing regression tests only; no native app or GIF feature acceptance proven. Main has no apps/mobile/package.json or app.json (checked 2026-12-05); Mac mini connectivity and simulator readiness are not available from this session. No host installation, runner registration, paid activity or device acceptance performed.
