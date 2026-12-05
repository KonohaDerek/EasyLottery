## ADDED Requirements

### Requirement: Typed shop products
The shop MUST store each product with a product type; `card_pack` MUST be supported and unknown types MUST be rejected for creation until implemented.

#### Scenario: Create a card pack product
- **WHEN** the admin creates a product of type `card_pack`
- **THEN** it is stored and listed in the admin shop

#### Scenario: Unsupported product type
- **WHEN** the admin creates a product of an unimplemented type
- **THEN** the request is rejected with a validation error

### Requirement: Serialized cards with rarity
Every card MUST have a unique, never-reused serial number within its set and exactly one configured rarity.

#### Scenario: Serial numbers are assigned
- **WHEN** three cards are added to set `S1`
- **THEN** they receive `S1-001`, `S1-002`, `S1-003`, and a deleted card's serial is not reused

### Requirement: Uploaded and AI-generated card images
The admin MUST be able to create a card image by upload or by an AI provider configured in settings; provider API keys MUST never be returned to the browser.

#### Scenario: No AI provider configured
- **WHEN** no AI image provider is configured
- **THEN** only upload is offered and the generate action explains why it is unavailable

#### Scenario: Provider refuses a prompt
- **WHEN** the configured provider rejects a prompt for content policy
- **THEN** the admin sees a clear refusal message and no card image is created

#### Scenario: Usage cap reached
- **WHEN** the configured daily or monthly generation cap is reached
- **THEN** further generation requests are rejected until the window resets


### Requirement: Animated card media and rarity effects
Static PNG/JPEG/WebP MUST retain the existing 10 MB limit and 3:4 crop. The service MUST support GIF up to 30 MiB (31,457,280 bytes), recommended 900×1200, low-resolution warning below 600×800, maximum decoded canvas 1800×2400, 300 frames and 10 seconds per cycle; enforce bounded cumulative decoded pixels/memory and processing time. Preserve the original bytes and the rendered animation's frame order, timing, transparency, disposal and loop metadata. A crop applies identically to every composited frame; never silently flatten GIF. Generate a static 300×400 WebP thumbnail from the first composited frame. Reject malformed, unsupported or over-limit media with typed errors. Existing static assets remain readable.

New empty catalogs seed N (普, none, #9E9E9E), R (閃, holo, #60A5FA), UR (金, gold, #FFB300), SCR (鑽, diamond, #A78BFA), in that order. Existing configurations and published assignments are not migrated or remapped. Custom tiers remain supported. Effects: matte/no foil, holographic reflection, gold lettering/frame plus holo, and diagonal/grid/diamond sparkle respectively. `effectMode` is `none`, `embedded` or `overlay`; embedded animation never receives a second foil overlay. Normal cards may animate without foil.

#### Scenario: GIF upload and crop
- **WHEN** an authorized admin confirms image rights and uploads a valid GIF
- **THEN** the original and all animation frames are preserved and a static 3:4 thumbnail is available

#### Scenario: Existing static catalog
- **WHEN** an existing static asset or published rarity is read after migration
- **THEN** its identity and display remain unchanged

### Requirement: ZIP manifest import
The admin MUST be able to import ZIP batches atomically and idempotently without modifying existing published cards.
The first delivery is 20 existing 蝕引魂人 GIFs, N/R/UR/SCR = 8/6/4/2; this is asset composition, not draw odds. Preserve existing files; report discrepancies without regenerating or relabeling them. NAS handoff root `EasyLotter/卡包設計/蝕引魂人/20261205/`: `manifest.json`, `cards/`, `thumbnails/`, `preview/contact-sheet.png`, `validation-report.json`. NAS is a private review/backup source, not a public origin. Import via ZIP (manifest optional for generic manual batches), no server NAS mount in this phase. Maximum 50 cards and 1.5 GiB expanded payload per batch; bounded streaming, archive validation and per-file limits. Require rights confirmation, preview and complete validation before atomically creating drafts. Retry by tenant + batchId + assetKey with SHA-256 verification; unchanged replay is a no-op, conflicting replay is rejected. Never overwrite published cards, consume AI quota, or publish automatically. Manifest v1 requires batchId, character, setCode, setName, cardCount, aspectRatio, and cards with unique assetKey, name, description, rarityCode, effectType, effectMode, source, relative file, mediaType, width, height, animated, sha256; optional thumbnail path and hash. Reject missing files, duplicate keys, count/hash/type mismatch and unsafe archive entries. Server computes authoritative media metadata and serials; manifests cannot set ownership or published status. A failed batch leaves no visible drafts or orphaned staged assets.

#### Scenario: Confirmed first batch
- **WHEN** the verified 20-card ZIP is imported
- **THEN** exactly 20 drafts with 8/6/4/2 tiers are created without regenerating images

#### Scenario: Retry or invalid batch
- **WHEN** the same batch is retried or validation fails
- **THEN** no duplicate or partial drafts are created and conflicting content is rejected
