# Design

## Context

EasyLottery is a self-hosted, single-streamer deployment: one admin (Passkey), SQLite storage through `SqliteSchemaMigrator`, Donate payments through `PaymentCallbackProcessor` (ECPay / NewebPay), SMTP through the existing result-notification sender, and Vue 3 admin + OBS pages. The card shop adds a second kind of user (viewers) and a mobile client.

## Decisions

### D1. Tenancy: central Card Hub (owner decision 2026-11-12)

The owner chose a **central Card Hub service** operated by the project owner so one viewer account can collect and trade cards across streamers. Responsibilities are split:

| Streamer site (existing self-hosted EasyLottery) | Card Hub (new central service) |
| --- | --- |
| Card authoring: sets, cards, rarity, image upload / AI generation | Viewer accounts, sessions, account deletion/export |
| Pack configuration (cover, odds, supply) and publish | Canonical published catalog (cards, packs, images) per streamer tenant |
| Donate card-pack activity, email + consent capture, OBS animation | Draw engine, card instances and ownership |
| Calls the Hub with a site credential | Redemption codes and email delivery |
| | Cross-streamer trading, viewer groups, audit log, the only API the mobile app uses |

The Hub is a new deployable, `src/EasyLotteryCardHub` (ASP.NET Core, PostgreSQL, object storage for images), with its own CI, deployment, backups, monitoring, privacy policy and terms, tracked in a separate operations issue. The Hub is the data controller for viewer email and ownership data; streamer sites send a donor email to the Hub only after consent.

### D2. Authentication

- **Streamer site -> Hub:** the streamer creates a Hub streamer account (email + Passkey), registers their site, and receives a site client ID/secret stored encrypted in the site's settings. Site calls use OAuth2 client-credentials tokens scoped to that tenant. Secrets can be rotated and revoked from the Hub.
- **Viewer -> Hub:** email + 6-digit one-time code (10-minute expiry, 5 attempts, rate-limited per email and IP), issuing a viewer JWT (audience `card-hub-viewer`) and a refresh token kept in the app's secure storage. Viewer tokens are never accepted by streamer-site or streamer-admin APIs.
- Account deletion anonymizes the viewer's card instances to retired, and deletes email, groups and sessions.
- Native streamer and viewer accounts are separate principals. The platform-admin credential is configuration-only, distinct from viewer and site credentials, fails closed when missing, and is never issued to a user through this service. Streamer invite enrollment uses Passkeys; an expiring session must be renewable only after a verified Passkey assertion.

### D3. Data model

Streamer site (SQLite, via `SqliteSchemaMigrator`, one migration in wave 1): `shop_products(id, type, status, title)` where `type` is an open string and only `card_pack` is implemented; `card_rarities`; `card_sets`; `cards(id, set_id, serial_no, name, description, rarity_id, image_asset_id, source, ai_provider, ai_prompt)` where `source` is `upload | ai | import`; `card_rarities` gains `finish` (D6); `card_media_assets(id, format, width, height, frame_count, loop_count, loop_duration_ms, byte_size, decoded_pixels, content_sha256, source_sha256, poster_asset_id, thumbnail_asset_id)`; `card_import_batches` and `card_import_items` (D6); `card_packs(product_id, set_id, cover_asset_id, odds_json, rarity_supply_json, supply_limit)` where `rarity_supply_json` maps each rarity key to an optional finite quantity and `supply_limit` is an optional overall pack limit; `hub_link(site_client_id, encrypted_secret, tenant_id, last_publish_at)`; `hub_publish_log`.

Card Hub (PostgreSQL): `streamers(tenant)`, `streamer_sites`, `catalog_sets`, `catalog_cards` (with the published media `content_sha256`, format and poster/thumbnail references), `catalog_packs` (published snapshots with version numbers; a published card's serial and rarity are immutable), `pack_odds_versions(pack_id, odds_version, odds_json, reason, published_at)`, `pack_rarity_supply(pack_id, rarity_key, supply_limit, drawn_count)` (lifecycle inventory independent of odds versions), `card_instances(id, card_id, owner_viewer_id NULL, status{reserved|owned|retired}, origin{pack|trade})`, `pack_draws(id, pack_id, odds_version, instance_id, site_payment_ref, rng_version, drawn_at)` unique on `(tenant, site_payment_ref)`, `redemption_codes`, `viewers`, `viewer_login_codes`, `viewer_groups`, `viewer_group_items`, `card_trades`, `audit_events` (append-only).

Serial numbers are `{tenant-slug}-{set.code}-{NNN}` so they are globally unique across streamers.

### D4. Draw engine (Hub)

The Hub's `RandomNumberGenerator` (crypto RNG) selects a rarity by published weights, then a card uniformly within that rarity [XDEP #340/#362: now 10 cards per pack; supply, odds and duplicate policy are decided there], inside one PostgreSQL transaction that also checks and advances lifecycle supply and inserts `card_instances(status=reserved)` and `pack_draws`. When a rarity is exhausted, that transaction stops draws using the old odds version, writes the next immutable odds version with remaining weights renormalized using largest-remainder basis-point rounding, and exposes it before another draw can proceed. Exhausting all rarity pools or the optional total limit stops the pack. Provably-fair commit/reveal (#324) is a later extension; `rng_version` keeps that path open.

### D5. Donate card-pack activity and redemption codes

- The donation form requires an email and explicit, legally reviewed consent (purpose, retention, deletion contact) plus an 18+ declaration. A minor's donation still succeeds but does not trigger a paid card-pack draw. No email or consent means the activity is not triggered.
- On a confirmed paid callback over the threshold, the site calls `POST /hub/v1/draws` with the pack, the consented email and its payment reference (idempotency key). The Hub draws one card [XDEP #340/#342: now 10 cards per pack], issues a redemption code, and queues the email; the site receives the drawn card and publishes the OBS event. If the Hub is unreachable the site queues the request with retry and shows a pending state in OBS and admin.
- Code: 120 random bits, Crockford base32, grouped `XXXX-XXXX-XXXX-XXXX-XXXX-XXXX`; only a SHA-256 hash is stored; expiry is 90 days; redemption is `UPDATE ... SET status='redeemed' WHERE code_hash=? AND status='issued' AND expires_at>now` (single winner); per-viewer and per-IP rate limits. An admin may resend the same code only while it remains valid, to the original consented email, without changing its expiry. Expired codes are not reissued in Wave 1.
- Email is sent by the Hub with retry and recorded status. The recipient address and any recoverable code copy are retained only in encrypted delivery data for delivery and support, and deleted from databases, outboxes, logs and backups no later than 180 days after the later of redemption or code expiry. The redemption record stores only the code hash; streamer sites never store redemption codes.

### D6. Images, animated card media, ZIP import and AI generation (owner decision 2026-12-05)

The owner approved a new native card format on 2026-12-05 (#339). It replaces the earlier rule "PNG/JPEG/WebP, max 10 MB, stored with a 3:4 card crop". This section is the integrated draft of PR #370 and the parallel draft in PR #369, with the owner decisions of 2026-12-05 17:00 Taipei. Reference batch: the NAS handoff `卡包設計/月蝕引魂人/2026-12-05_v3` (20 GIFs). It replaces the earlier v2 handoff (512×768, 8 frames), which Derek rejected; v2 is no longer the reference. NAS is a private review and backup source. It is never a public origin, the server does not mount it, and its paths never appear in the product, logs or repository evidence.

**Native format.** A card face is 2:3 portrait.
- The real first batch (v3) is 900×1350: GIF89a, 12–16 frames, infinite loop, 90 ms frame delays (some cards hold one frame for 270 ms), 6.31–10.27 MB per file. The artwork already contains the card frame, card title, character name and number.
- Recommended size for new artwork: **900×1350 (native 2:3) with 8–16 frames**. This is final: Derek approved it on 2026-12-05 at 17:00 Taipei. 900×1200 is only a 3:4 letterbox display container, never a card-face size; the GIF aspect rule therefore stays 2:3.
- The platform never crops, re-encodes, resizes, flattens or regenerates a GIF card face. It keeps the original bytes and their frame order, timing, transparency, disposal and loop metadata.

**Owner decision: batch composition and size (final, Derek 2026-12-05 17:00 Taipei, synced to #339).**
- **First batch (delivered):** the 20 月蝕引魂人 GIFs of handoff v3, native 900×1350 (2:3), 普/閃/金/鑽 = 5/5/5/5, numbers 001–020. Derek had the batch regenerated as v3 (one `card_title` per card); v3 replaces v2. The platform stores the v3 files exactly as delivered and does not regenerate, re-number or re-label them.
- **Next 20-card batch:** 普/閃/金/鑽 = 8/6/4/2. This is the artwork composition for that batch. It is not a draw probability; odds and supply belong to #340. The importer reads each card's rarity from its manifest and does not enforce or rewrite the composition.
- **New card faces:** 900×1350 (2:3) recommended. 900×1200 is only a 3:4 letterbox display container.
- History: an earlier note from a separate conversation recorded 900×1200 as the recommended size and 8/6/4/2 as the first-batch composition. That conflicted with the delivered 2:3 artwork at 5/5/5/5, so rounds 3–4 of PR #370 marked it pending. Derek's 17:00 approval resolves it as described above.

**Accepted formats.** The type is detected from the file signature (magic bytes), not from the extension or the declared MIME type.

**Three separate budgets.** Every limit below belongs to exactly one of these:
- **(A) Compressed bytes:** the size of the file or archive as stored or transferred.
- **(B) Cumulative frame pixels:** width × height × frame count. This bounds total decode work.
- **(C) Live working memory:** the RAM one decode or one view holds at any moment.

| | Static PNG / JPEG / WebP (unchanged, compatible) | GIF (static or animated) |
| --- | --- | --- |
| Stored card face | Existing OBS asset storage path. Optional 2:3 crop; without a crop the image is shown letterboxed. | Original bytes, byte for byte, identified by the server-computed `content_sha256` |
| (A) File size | ≤ 10 MiB (10,485,760 bytes), as before | ≤ 30 MiB (31,457,280 bytes) |
| Dimensions | Each side 64–4096 px | Logical screen width 256–1200 px; aspect 2:3 within 0.5% (`abs(3·w − 2·h) ≤ 0.015·w`); maximum canvas 1200×1800. A low-resolution warning (not an error) appears below 512×768. |
| Frames and timing | Exactly 1 frame. Animated PNG (APNG) and animated WebP are rejected. | 1–300 frames. Delays of 0–1 cs count as 10 cs. One loop ≤ 10 s. |
| (B) Cumulative frame pixels | ≤ 16,777,216 | ≤ 67,108,864 per file. Recommended 900×1350 allows up to 55 frames, with 8–16 recommended; the 1200×1800 maximum allows 31 frames. |
| (C) Live working memory per decode | ≤ 64 MiB (w × h × 4) | ≤ 32 MiB. A streaming compositor holds the canvas, a restore buffer and the current frame (3 × w × h × 4 ≤ 25.9 MB at 1200×1800), never all frames at once. |
| Processing time | ≤ 15 s per file | ≤ 15 s per file |
| Structure | Must decode completely | Every frame rectangle lies inside the logical screen; parsing must reach the trailer with no trailing bytes |

Reference card (v3, 900×1350, 16 frames):
- (A) 6.31–10.27 MB
- (B) 19,440,000 frame pixels
- (C) about 14.6 MB of working memory

The server checks the header-declared dimensions × frames against budgets (B) and (C) before it allocates any buffer. A small file that declares a huge canvas or frame count is therefore rejected without being decoded. Every limit maps to a typed error (card-catalog spec, copy-deck §8). Static uploads, static AI images and their limits are unchanged.

**Derived static images.** Each asset gets:
- a poster: frame 1, fully composited, PNG at native size;
- a thumbnail: WebP, 300×450 (2:3).

Derived images never replace or change the original. A 3:4 legacy slot shows the 2:3 thumbnail letterboxed.

**Display contract and fallback (Card Hub web, App, streamer site, OBS).**
- Static poster or thumbnail is used for: lists, grids, the shop, the collection, card backs, publish diffs, emails, and the 10 face-down cards in the reveal ring.
- The original GIF plays (encoded timing and loop) in a card detail, a revealed card and the OBS reveal. It plays only while visible, and stops on navigation or when the app is backgrounded.
- Fallback order: when reduced motion is on, or the decoder or network fails, show the static poster or thumbnail. If that also fails, show a placeholder.
- Reduced motion sources: `prefers-reduced-motion`, the OS setting in the App, and in OBS the overlay URL `motion=static|full` (default `full`). OBS has no reduced-motion media query. Under reduced motion a play control is offered.
- Fallback never changes ownership or draw results.
- Client live budget (C): at most 2 animations play at the same time in one view, and their combined frame pixels must stay ≤ 67,108,864. If two cards would exceed that, only the focused card plays. Two v3 reference cards (900×1350, 16 frames) total 38,880,000.
- A legacy 3:4 container shows the 2:3 card with `contain` and empty left and right margins of 1/18 of the container width each (about 5.6%). It never crops.
- Android wallpaper export uses a static composited frame at device resolution with the existing viewer watermark. There is no animated wallpaper, and capture protection is unchanged.
- Acceptance targets: Android phase one and iOS Safari web. Native iOS stays deferred (D8).

**Rarity finish.** Every rarity tier has a `finish` from an open enum, and an `effect_mode` of `none | embedded | overlay`:

| finish | Default tier | Effect |
| --- | --- | --- |
| `none` | 普 | Matte, no reflection |
| `holo` | 閃 | Laser/holographic sweep |
| `gold_holo` | 金 | Gold foil plus laser |
| `diamond` | 鑽 | Shattered-diamond/diagonal/grid strong flash |

- Default seed: 普/閃/金/鑽 with these finishes. Streamers can still add, rename, recolor and reorder tiers (1–10 tiers).
- Static faces use `overlay`: the client renders the finish (a still sheen under reduced motion).
- Animated GIFs use `embedded`: their effect is baked in, and no second overlay is added. A 普 card may animate without any finish.
- Existing tier configurations and published assignments are not migrated or remapped.

**ZIP manifest import.** The streamer uploads one ZIP whose root contains `manifest.json`. The ZIP is staged with resumable chunks of ≤ 16 MiB, so no single request carries the whole archive. The server validates everything, shows a preview with a per-item report, and creates drafts atomically only after the streamer confirms. There is no NAS mount, and nothing is published automatically.

*Supported manifest: the actual NAS v2 and v3 fields.* The two handoffs use different shapes, and both must import.
- Top level: a `cards` list. v2 also has `version`, `card_size`, `frame_count`, `loop`, `rarity_counts` and `created_at`; v3 has only `character_name` and `character_reference_sha256` (which v3 also repeats on every card). Top-level totals are optional, but when present they must match the card list.
- Per card, required: `number`, `rarity`, `file`, `width`, `height`, `frames`, `loop`, `source_sha256`, and a name from `card_name` (v2) or `card_title` (v3). Optional: `original_file`, and `loop_count` (v3; 0 means infinite and must match the file's NETSCAPE loop count).
- Kept as read-only metadata: `character_name`, `outfit`, `pose`, `expression`, `scene`, `location`, `shot_type`, `rarity_effect`, `source_kind`, `character_reference_sha256`, `replaces_v1`. Unknown fields are ignored.

*Hashes.*
- `content_sha256` is computed by the server from the GIF bytes. Neither manifest has a GIF hash; `source_sha256` hashes the PNG source artwork.
- When `original_file` is in the ZIP, its SHA-256 must equal `source_sha256`. That original is only evidence: it is never stored as the card face or published. When it is missing, the preview shows 「來源 hash 未驗證」 as a warning.
- The server, not the manifest, determines media metadata, serials, ownership and publish status.

*Archive safety.*
- Rejected outright: absolute paths, `..` segments, symlinks, encrypted entries, duplicate names after Unicode NFC normalization (macOS ZIPs store NFD names), and any entry with a compression ratio over 100:1.
- Matching: `file` and `original_file` are matched against entries after NFC normalization.
- Entries the manifest does not reference are listed as ignored warnings and never decoded or executed. In v3 these are `README.md`, `build_cards.py` and `contact_sheets/`; in v2 they were `contact_sheets/` and `replaced_sources/`.

*Numbering and rarity.*
- `number` may be a JSON integer ≥ 1 (v3 uses 1…20) or a digit string (v2 uses "001"…"020"). It is normalized to a zero-padded string of at least 3 digits, and uniqueness is checked on the normalized value, so `1` and `"001"` collide. Anything else (0, negative, fractional, non-digit text) is `import.number_invalid`.
- The serial is `{SETCODE}-{normalized number}`, for example `SOUL-001`.
- The number of a deleted card is rejected, because serials are never reused. After the import, the set's auto-serial counter moves past the highest imported number.
- Each rarity label maps to a tier by display name or code. A label that is a tier name plus the suffix 卡 (v3 uses 普卡/閃卡/金卡/鑽卡) also matches that tier. Unmapped labels block their items until the streamer maps them explicitly.

*Idempotency and atomicity.*
- The batch id is the SHA-256 of the `manifest.json` bytes plus the target set. Each item's key is (tenant, set, number) plus its `content_sha256`.
- Same item, same content: a no-op reported as 未變更. Same number with different content: a conflict, never an overwrite. Same content under another number: rejected as duplicate content.
- Retrying a committed batch creates nothing. Published cards are never modified.
- The commit is one transaction for the valid items the streamer selected. A failed commit leaves no visible drafts, and its staged objects are cleaned up.
- Staging that is not committed expires after 24 hours.
- Import uses no AI quota. The rights confirmation is recorded once per batch.

*Batch budgets.*

| Budget | Limit | Current reference batch: handoff v3 (re-checked read-only 2026-12-06) |
| --- | --- | --- |
| Cards | ≤ 50 | 20 |
| Archive entries | ≤ 1000 | |
| (A) Expanded ZIP payload | ≤ 1.5 GiB (1,610,612,736 bytes, i.e. 50 × 30 MiB) | 20 GIFs total 165,090,654 bytes; the whole handoff, originals included, expands to 226,767,840 bytes in 52 files (about 0.21 GiB) |
| (A) Each referenced media or original entry | ≤ 30 MiB | largest GIF 10,267,462 bytes |
| (B) Cumulative frame pixels | ≤ 1,073,741,824 (50 recommended cards at 900×1350 × 16 frames = 972,000,000) | 364,500,000 (20 cards at 900×1350, 12–16 frames) |
| (C) Server live memory | At most 2 decodes at a time, with buffers released between items: ≤ 128 MiB peak | |
| Processing time | ≤ 10 minutes | |

History: the rejected v2 handoff (512×768, 8 frames) totalled 40,505,247 GIF bytes, 120,540,141 bytes in 49 files and 62,914,560 frame pixels. Those numbers are no longer the reference. A ZIP made with macOS Finder may also contain `.DS_Store` or `__MACOSX/` entries; they are unreferenced, so they are ignored warnings like any other.

**Publication to the Hub.**
- Original, poster and thumbnail objects use tenant-scoped, versioned identifiers, with metadata: media type, width, height, animated flag, frame count, loop duration, loop count, byte size, `content_sha256`, effect mode.
- The Hub stages and verifies every object (the hash must match) before it atomically switches the catalog version. On any failure the previous snapshot stays active and the staged objects are removed.
- The original bytes are served with their real content type, an ETag equal to `content_sha256`, immutable caching and no transcoding. Cache keys include the asset version.
- An image update keeps the serial, rarity and ownership.
- Existing static references remain readable.
- Tenant access, retention and deletion rules apply unchanged.

**Data and rollback.**
- Card media metadata is added additively, and the legacy `image_asset_id` stays readable. Binaries stay out of the database.
- Rollback disables new import and playback and keeps the previous catalog snapshot. Media and metadata are kept, with no destructive downgrade.
- Monitoring covers rejection reasons, import duration, staged-object cleanup, publish failures, decode latency and the client fallback rate. Private paths and secrets are never logged.

**AI generation.** AI generation goes through `ICardImageProvider` adapters configured by the streamer (provider, model, encrypted API key, daily/monthly caps): OpenAI Images, Google Gemini/Imagen, Stability AI, FLUX, and an optional OpenAI-compatible endpoint. Requests ask for a 2:3 portrait when the provider supports it. Results follow the static path. Claude (text-only) is used through `ICardTextAssistant` for prompt rewriting and card name/description suggestions. Model lists are fetched or configured, never hard-coded. Provider content-policy refusals map to a typed error. The streamer must confirm image rights on upload, import, and AI use.

**Cross-issue dependencies (not decided in #339).** A pack is now fixed at 10 cards (#340, #341, #342, #343, #362, 2026-12-05). The older one-card-per-pack wording in D4, D5, D7, card-packs, card-pack-donate-redemption, ux-spec-340 and copy-deck §7 is superseded by the ten-card decision and is marked `[XDEP]`. #340 and #342 update its transaction details. Draw probability, stock/supply, duplicate-card policy, the 10-card reveal layout and the acquisition audit belong to those issues. #339 adds only these constraints: a revealed card plays its original media under the decode budget above, reduced motion shows posters, and every card instance references the published `content_sha256`. #340 also decides whether pack covers (still static, 3:4 crop in ux-spec-340) adopt the 2:3 rules.

### D7. Pack-opening animation

One Vue component (web + OBS) and one React Native implementation share a stage timeline spec: select -> focus (3-5 s) -> ready flip (2-3 s) -> tear (swipe or auto) -> flash and reveal (1.5-2 s) -> result; rarity controls glow, particles, and sound; skippable; honors reduced motion. Card faces follow the D6 display contract (original GIF playback, posters under reduced motion, at most 2 animated cards at a time). [XDEP #341: 10-card ring reveal] OBS plays the automatic variant (8-10 s). Exact visuals follow #341.

### D8. Mobile app (React Native, Expo)

`apps/mobile` with Expo development builds and config plugins for native modules: Android `FLAG_SECURE` on card screens and Android wallpaper export. Native iOS capture handling, wallpaper export, and store submission are deferred until the payment model is reviewed. Shared React Native code remains portable to iOS and iOS Safari web flows stay supported. **Owner decision:** exported Android wallpapers are rendered at device resolution with a subtle viewer watermark, because exporting necessarily leaves the protected area. Camera photos cannot be prevented by any app.

### D9. Trading (Hub)

Viewers may trade cards across streamers. A trade is accepted inside one transaction that re-checks ownership of every instance and moves `owner_viewer_id`; concurrent trades on the same instance leave exactly one winner. Limits: 20 proposals per viewer per day; each streamer can mark their sets non-tradable. No currency, prices, or cash-out.

### D11. Wave 1 product decisions (product lead + dev lead, 2026-11-14)

All user-facing zh-TW strings come from `copy-deck.md` (stable i18n keys). Strings marked [需法務確認] need legal review before production.

- Streamer onboarding is invite-only in beta: a Hub platform admin issues a single-use, time-limited invite bound to the recipient email (stored hashed, redeemed atomically); the streamer then registers with email + Passkey. `Streamer:SelfServeSignupEnabled` exists, separate from `Shop:Enabled`, and defaults to off.
- Tenant lifecycle: `active | disabled | pending_deletion | deleted`. A disabled tenant's cards stay visible read-only to holders; the Hub rejects new publishes, draws and trades for it. Deletion starts a 30-day notice to holders using Hub and redemption-page banners, in-Hub and email notices to account holders, and email to holders of unredeemed codes only where service-notice consent allows it; notice delivery is recorded and the streamer receives prepared text to post. After 30 days images are purged; card instances keep name, serial and rarity and render a "removed" placeholder. Card instances and serials are never cascade-deleted or reused. Tenant status is checked on every API call, and site access tokens are short-lived.
- Viewer sign-up stores `terms_version_accepted`, `terms_accepted_at` and a self-declared `age_bracket` (`13_17 | 18_plus`; under 13 cannot register). No birthdate is stored. Ages 13–17 may collect and redeem gifted cards but cannot access paid pack entry points in Wave 1. No Wave 1 copy or behavior claims guardian consent.
- Viewers have a reserved `handle` (nullable, unique, case-insensitive). The UI to set it ships with trading (#344). Email is never shown to other viewers.
- Sign-in email is zh-TW first, names the streamer tenant when sign-in starts from a streamer context, and states the expiry. The server enforces a 60-second resend cooldown.
- Site credential rotation keeps the current and the previous secret, and the previous one expires automatically after 24 hours. Either secret can be revoked immediately. The Hub stores only secret hashes; the site stores its secret encrypted. The Hub link page shows `not linked | linked | credentials invalid | Hub unreachable`, so a network failure is never reported as invalid credentials. It also has a "test connection" action and shows a new secret only once.
- `Shop:Enabled=false` hides every shop navigation item and blocks the shop pages and APIs.
- Wave 1 export is a synchronous, authenticated JSON download of the viewer's own account and consent records, groups, collection, draws and redeemed-code history with `Cache-Control: no-store`; each request is audited. It excludes other viewers' data and fraud signals and explains irreversibly anonymized omissions. Trade history joins the export as that table lands.
- Hub tables land with the wave that uses them: wave 1 creates the tenant, site, credential, invite, viewer, login-code, group and audit tables. Catalog, draw, redemption and trade tables arrive with #339, #340, #342 and #344.

### D12. Research-driven product decisions (product lead, 2026-11-14; evidence in research-ux.md)

- Odds integrity: every published pack has an immutable `odds_version`; each draw records that version. Draw records are kept at least 180 days after the activity ends. If a rarity's finite pool is depleted, stop using the current version and publish the next version with that rarity removed and the remaining weights renormalized using largest-remainder basis-point rounding before the next draw. Resume sales only after the new odds are visible. If all rarity pools or the optional total pack limit are exhausted, stop selling the pack. Odds are always shown as percentages. If a paid callback races with the final available instance, the draw remains unresolved and issues neither another card nor a redemption code until an approved payment recovery procedure resolves it. The refund/chargeback policy is an operational decision and must be approved before production payments.
- Donate page (#342): only viewers who declare `18_plus` may enter paid pack flows in Wave 1; viewers aged 13–17 may collect and redeem gifted cards. Do not claim guardian consent. Age declaration and any withdrawal-right consent wording remain [需法務確認]. No guardian-requested refund or chargeback automation is specified until the owner approves a recovery policy.
- Onboarding (#342/#343): the redemption email carries one universal/app link that opens the redeem screen with the code prefilled, plus a web preview of the pack. The app never reads the clipboard by itself; it offers a paste button instead. The 24-character code remains the fallback.
- Pack opening (#341): a "quick reveal" preference that is remembered per viewer; no casino or slot-machine imagery; after the reveal, the next actions are share (watermarked) and set as wallpaper on Android phase one.
- Capture protection (#343): explained once on first use; a watermarked share action is offered right where the block applies; marketing never claims "screenshot-proof" (iOS can only detect screenshots).
- Trading (#344): a side-by-side review screen showing rarity and serial, hold-to-confirm, offers that expire after 72 hours, a trade hold only for new accounts or new devices, no free-text trade chat, and monitoring of one-way transfer patterns plus an account-recovery support process.
- **Owner decision (2026-11-14): Android first.** The first app release targets Google Play with in-app code redemption. iOS is deferred until counsel and an App Store pre-review settle the payment model, because Apple guidelines 3.1.1 / 3.1.3(b) / 3.2.1(vii) put in-app redemption of web-donated packs at risk. The RN code stays cross-platform, but iOS store submission is out of scope for #343 phase 1.

### D13. Wave 2 product decisions (product lead, 2026-11-14; screens in ux-spec-339.md / ux-spec-340.md)

- Supply: each pack may set a quantity per rarity and an optional total. When a rarity's quantity runs out, its weight is removed, the remaining odds are renormalized, and a new `odds_version` is published automatically before the next draw. A pack whose total runs out stops selling.
- `odds_version` increments only when odds or supply change what a viewer can draw. A title, description or cover change republishes the pack without a new odds version.
- Rarity tiers have an immutable key once any card using them is published; display name and color may be edited later and are republished.
- A published card is never deleted. "停止發行" (stop issuing) is the only removal, and it excludes the card from future draws. Serials are never reused.
- AI providers: an OpenAI-compatible endpoint may point at a private or LAN host, since generation runs on the self-hosted streamer site. Only the site admin can configure an exact HTTPS origin and explicitly allowlist its private host/port. Before every request the server resolves and validates the destination; only explicitly allowlisted RFC1918/ULA addresses may be used. Loopback, link-local, unspecified, multicast, reserved, and cloud-metadata destinations are always denied. The server pins the connection to a validated address, preserves the configured Host/SNI, and does not follow redirects, preventing DNS rebinding and redirect-based SSRF. Usage caps reset by the site's time zone (default Asia/Taipei).
- Packs link to a Donate activity in #342. Until #342 ships, the public shop page shows packs and odds but no Donate button.
- When the Hub is unreachable, the shop shows the last published odds with an "最後更新" time and disables donating; no sale happens without current odds.
- Draw history shows a masked donor email (for example `a***@gmail.com`) [需法務確認]. CSV export is audited, and there is no delete action.

### D10. Compliance

Odds are shown on the shop page and in the app before any donation. Terms state cards have no cash value and must not be sold for money. The privacy policy is updated for email collection, retention, and deletion. App store review notes declare the odds disclosure.

## Delivery waves (each item is a separate branch/worktree/PR)

0. Card Hub operations issue: hosting, domain, PostgreSQL, object storage, email provider, backups, monitoring, terms and privacy policy (owner decisions; blocks production use, not development).
1. #338 Card Hub foundation: new `src/EasyLotteryCardHub` project, streamer tenants and site linking (client credentials), viewer accounts, all Hub tables; site-side `Shop:Enabled` flag and site schema migration.
2. #339 site catalog/images/AI + publish to Hub || #340 site pack configuration + Hub draw engine.
3. #341 animation (Vue + OBS) || #342 Donate card-pack activity on the site calling the Hub draw API, Hub codes and email.
4. #343 React Native app against the Hub || #344 Hub trading API; then trading UI in the app.

## Open decisions

- Card Hub hosting, domain, email provider, and the legal entity named in the Hub terms and privacy policy (operations work; no provider or paid service is selected here).
- The payment recovery procedure for a paid callback that cannot receive a card because finite supply is exhausted, including any refund behavior. This blocks production payment handling and needs the human owner because it may cause a monetary transaction.
- Legal review of age declaration, digital-content withdrawal-right language, privacy notices and service-notice consent before production.
- Native iOS release and payment acceptance after counsel and App Store pre-review; Android is the phase-one target.
