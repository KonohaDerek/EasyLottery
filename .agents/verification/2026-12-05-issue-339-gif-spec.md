# Issue #339 GIF card format spec revision — 2026-12-05

- Base revision: `620c5d8` (origin/main at task start; full SHA recorded in the PR).
- Worktree: `.worktree/issue-339-gif-spec`; branch `claude/issue-339-gif-spec`. The dirty main checkout and other worktrees were not touched.
- Scope: OpenSpec `streamer-card-shop` design, card-catalog / card-hub-federation / card-mobile-app specs, ux-spec-339, ux-spec-340 (markers only), copy-deck §7 note + new §8, tasks, proposal. No application code.
- Route and decisions: `.agents/decisions/2026-12-05-issue-339-gif-spec.json`.

## Reference assets (NAS, read-only, not committed)

- Path: `/Volumes/影音剪輯/EasyLotter/卡包設計/蝕引魂人/2026-12-05_v2/`
- `manifest.json` SHA-256 `80c56d6f7d7a2cc9faa259353038821704fdd2c79a55a265d45c0ff058e2e6b1` (version `v2`, created_at 2026-12-05T11:46:10+08:00, file mtime 13:26).
- Manifest v2 has no hash of the GIF itself; `source_sha256` hashes `originals/*_原圖.png`. All 20 source hashes matched the original PNG files.
- No orphan or missing files in `cards/`; 20 unique numbers 001–020; rarity counts 普5 閃5 金5 鑽5 (018 普, 019 金, 020 鑽 are out of rarity order).
- Every GIF: GIF89a, 512×768 logical screen, 8 frames, NETSCAPE loop 0 (infinite), delays 12–13 cs (1010 ms per loop), disposal 1, partial frame rectangles all inside the screen, no trailing bytes.

Check against the new D6 limits (command: `python3 -I limitcheck.py <NAS dir>`, a read-only structure parser kept outside the repo):

```
001 普 1889360 512 768 8 loop_ms 1010 sha256 a1760485a8edd3661dc793f9cb072f0d047c57f300db758bda3ff554737ba843 OK
002 普 1766165 512 768 8 loop_ms 1010 sha256 45d1987d80bf98739f9eac2e251b46b2b49bfc6d61ef27de39b09d23ffba120c OK
003 普 2008460 512 768 8 loop_ms 1010 sha256 bbf3b0dfa41a3bdfd5294f151a25905e5da62e289b396ccef3db091baf123933 OK
004 普 2199535 512 768 8 loop_ms 1010 sha256 b4aa3a830769486c819571f8411107c3b01f3eb06e5653c462407d3d3eb2e1a9 OK
005 閃 2090871 512 768 8 loop_ms 1010 sha256 1374aef611118a478bb8b70db7972c4c6acb4d0838c7fa2b0b501798eae262ba OK
006 閃 1931794 512 768 8 loop_ms 1010 sha256 3d363a39bd00118d1d337f7c130a82d41fd328e50bae27a50477ae8b5412f7f9 OK
007 閃 2101858 512 768 8 loop_ms 1010 sha256 01e99751e912c55ec77c90f41d6bc8478bfe95dd19b92137bc2913ec9d118681 OK
008 閃 1973357 512 768 8 loop_ms 1010 sha256 0c425a2bf9b5d33ad2a0004fee2fb18880c4ed4a02e9969e24fc25c7b5a1b4ae OK
009 閃 1972031 512 768 8 loop_ms 1010 sha256 623de439a181bc82848519a9663940b8659db8b1c9795a6bb6e41b3580dbc0ee OK
010 金 1972240 512 768 8 loop_ms 1010 sha256 5d20565dd1526d51fb666af1e9d879c456ba77c468a7a948491b89255e318923 OK
011 金 2217383 512 768 8 loop_ms 1010 sha256 51220ed083bb85602649e2f32fac00a5ba721568e25c2f01d2a29570b455f0ac OK
012 金 1966653 512 768 8 loop_ms 1010 sha256 915f93d7e19fb1af0d67656819c1053ae36c0c568c8ea655e726645b00857587 OK
013 金 2128590 512 768 8 loop_ms 1010 sha256 63316b2d8878e10d82ffd0399225e8224d12be95daba6a9ba7bec5748e67c0d0 OK
014 鑽 2126099 512 768 8 loop_ms 1010 sha256 672a05062fd16dfb86509554fd1f15e157a157ed76fea7f9b44dd1de3fae8a76 OK
015 鑽 2146283 512 768 8 loop_ms 1010 sha256 ac68cbc5558cf35cd090dc4927fc194c6ab5a5365837190d6d8d889cd974be36 OK
016 鑽 2149547 512 768 8 loop_ms 1010 sha256 fac867dbedca4a2ad3c6b0de551e148feb8da8bee72299fc8a071c9e53909754 OK
017 鑽 2141792 512 768 8 loop_ms 1010 sha256 8f8ee140590d46202c9d64f5575ae82ee498f04f2d147f0287e35f96d07f160f OK
018 普 1945704 512 768 8 loop_ms 1010 sha256 ebec5af0f0266dab847d3bccb6d80250be05cadc94a102e9dcb919c932a45600 OK
019 金 1716375 512 768 8 loop_ms 1010 sha256 ed1fa67cc1202bff0368a72df1fcb795f4246bfcfa9e2563fab320217aa01971 OK
020 鑽 2061150 512 768 8 loop_ms 1010 sha256 edbed6a40364e139274198dd268f7a175dafc2834d6fb2da106dd29fbfc47248 OK
batch items 20 <= 50 | bytes 40505247 <= 209715200 | decoded px 62914560 <= 268435456
RESULT PASS []
```

## Commands and results

| Check | Command | Result |
| --- | --- | --- |
| Strict OpenSpec | `npx -y @fission-ai/openspec@1.7.0 validate --all --strict` (CI-pinned version) | Passed: 52 passed, 0 failed. |
| Whitespace | `git diff --check origin/main` | See PR body for the exact run. |
| Decision JSON | `python3 -m json.tool .agents/decisions/2026-12-05-issue-339-gif-spec.json` | See PR body. |

## Not verified

- No production decoder, browser, React Native or OBS playback test: nothing is implemented. Playback, reduced motion and decode budgets are acceptance criteria for the implementation PR.
- Real-asset import into the app could not be run; the implementation PR must import this exact batch and compare stored hashes with the SHA-256 values above.
- Independent Codex review and Claude review of the final SHA are pending.
