# Issue #339 GIF card format spec revision — 2026-12-05

- Base revision: `620c5d8` (origin/main at task start). Round 1 candidate `57c842764a9ca20e58a4bd4cc6858c8d7e36f3f1`; round 2 is the integrated draft (exact SHA in the PR).
- Worktree: `.worktree/issue-339-gif-spec`; branch `claude/issue-339-gif-spec`. The dirty main checkout, other worktrees and PR #369 were not touched.
- Scope: OpenSpec `streamer-card-shop` documents only. No application code, no assets generated or changed.
- Route and decisions: `.agents/decisions/2026-12-05-issue-339-gif-spec.json`.
- Evidence policy (round 2+): this file keeps aggregate results only. Private NAS absolute paths and per-asset hashes are kept outside the repository. Git history is not rewritten, so the round-1 commit `57c842764a9ca20e58a4bd4cc6858c8d7e36f3f1` still contains a private NAS absolute path and non-secret per-asset content hashes. They are not fully removed from the repository history. The current tree contains neither.
- Round 3: Derek confirmed 900×1200 and first-batch 8/6/4/2 in a separate conversation (and asked that the artwork be kept). This conflicts with the delivered 512×768 2:3 artwork at 5/5/5/5 and is pending Derek's decision. All original assets are kept unchanged (design D6).
- Round 5: Derek approved (2026-12-05 17:00 Taipei): the first 20 delivered GIFs stay 5/5/5/5; the next 20-card batch is 8/6/4/2 (composition, not odds); new faces are 900×1350 native 2:3; 900×1200 is only a 3:4 letterbox container. The conflict is resolved and the design records it as final.

## Reference handoff (NAS, read-only, not committed)

- Handoff: `卡包設計/蝕引魂人/2026-12-05_v2`, manifest `version: v2`, created_at 2026-12-05T11:46:10+08:00.
- 49 files in the handoff, 120,540,141 bytes. The manifest references 20 GIFs; `contact_sheets/` and `replaced_sources/` are not referenced.
- Manifest v2 has no hash of the GIF itself; `source_sha256` hashes the PNG source artwork. 20/20 source hashes matched their original PNG files.
- 20 unique numbers 001–020, no missing or unlisted GIFs. Actual rarity composition 普/閃/金/鑽 = 5/5/5/5 (018 普, 019 金, 020 鑽 are out of rarity order).
- Every GIF: GIF89a, 512×768, 8 frames, NETSCAPE loop 0 (infinite), delays 12–13 cs (1010 ms per loop), disposal 1, frame rectangles inside the screen, no trailing bytes.

## Check against the round-2 D6 limits

Command: a read-only, pure-Python GIF structure parser run with `python3 -I` outside the repository (Pillow not installed).

| Budget | Limit | Reference result |
| --- | --- | --- |
| (A) GIF file bytes | ≤ 31,457,280 | 1,716,375–2,217,383 per file: 20/20 pass |
| Canvas | width 256–1200, 2:3 ±0.5% | 512×768 exact: 20/20 pass, no low-resolution warning |
| Frames / loop | 1–300 frames, ≤ 10 s | 8 frames, 1010 ms: 20/20 pass |
| (B) Frame pixels per file | ≤ 67,108,864 | 3,145,728: 20/20 pass |
| (C) Streaming working memory per decode | ≤ 33,554,432 bytes | 4,718,592 (3 × 512 × 768 × 4): 20/20 pass |
| Batch cards | ≤ 50 | 20 (delivered 5/5/5/5, kept as is; 8/6/4/2 applies to the next batch) |
| (A) Batch bytes | ≤ 1,610,612,736 expanded | GIFs 40,505,247; whole handoff 120,540,141 |
| (B) Batch frame pixels | ≤ 1,073,741,824 | 62,914,560 |

Result: PASS, 20/20 cards and the batch fit every limit. The recommended 900×1350 at 16 frames (19,440,000 frame pixels; 50-card batch 972,000,000) also fits.

## Commands and results

| Check | Command | Result |
| --- | --- | --- |
| Strict OpenSpec | `npx -y @fission-ai/openspec@1.7.0 validate --all --strict` (CI-pinned version) | See PR body for the round-2 run |
| Change | `npx -y @fission-ai/openspec@1.7.0 validate streamer-card-shop --strict` | See PR body |
| Whitespace | `git diff --check` | See PR body |
| Decision JSON | `python3 -m json.tool .agents/decisions/2026-12-05-issue-339-gif-spec.json` | See PR body |

## Not verified

- No production decoder, browser, React Native or OBS playback test, because nothing is implemented. No real ZIP import either; the ZIP-related figures are computed from the folder. These are acceptance criteria for the implementation PR.
- The limit values are a product proposal and still need the round-2 Codex review and owner acceptance.
