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

### Requirement: Uploaded, imported and AI-generated card images
The admin MUST be able to create a card image by upload, by batch manifest import, or by an AI provider configured in settings. Provider API keys MUST never be returned to the browser.

#### Scenario: No AI provider configured
- **WHEN** no AI image provider is configured
- **THEN** only upload is offered and the generate action explains why it is unavailable

#### Scenario: Provider refuses a prompt
- **WHEN** the configured provider rejects a prompt for content policy
- **THEN** the admin sees a clear refusal message and no card image is created

#### Scenario: Usage cap reached
- **WHEN** the configured daily or monthly generation cap is reached
- **THEN** further generation requests are rejected until the window resets

#### Scenario: AI result follows the static path
- **WHEN** the admin accepts an AI-generated image
- **THEN** it is stored through the static image path with an optional 2:3 crop, and the rights confirmation is recorded

### Requirement: Card media formats and resource limits
A card image MUST be a static PNG, JPEG or WebP, or a static or animated GIF, and MUST be identified by its file signature. Limits MUST be enforced as three separate budgets (design D6): compressed bytes, cumulative frame pixels (width × height × frames), and live working memory.
- A static image MUST stay within 10 MiB, 64–4096 px per side, 16,777,216 pixels and 64 MiB of working memory, as before.
- A GIF MUST be 2:3 portrait with a logical-screen width of 256–1200 px (at most 1200×1800), at most 30 MiB (31,457,280 bytes), 1–300 frames, at most 10 s per loop, at most 67,108,864 cumulative frame pixels, and at most 32 MiB of streaming working memory.
- Every GIF MUST be stored and published as its original bytes, without cropping, resizing, flattening or re-encoding, and MUST be identified by the server-computed SHA-256 of those bytes.
- The recommended size 900×1350 at 8–16 frames (owner decision 2026-12-05) MUST be within every limit. 900×1200 is only a 3:4 letterbox display container.
- The server MUST check the declared dimensions and frame count before it allocates decode buffers.
- Every violation MUST return a typed error, and nothing may be stored.

#### Scenario: Reference animated card is accepted unchanged
- **WHEN** the admin uploads a card of the v3 reference batch: a 900×1350, 16-frame, infinitely looping GIF89a of about 10 MB
- **THEN** it is accepted without a resolution warning, the stored bytes have the same SHA-256 as the uploaded file, and the asset records format `gif`, 900×1350, 16 frames, loop count 0 and its content hash

#### Scenario: Low-resolution boundary
- **WHEN** the admin uploads a synthetic 512×768 GIF (the low-resolution warning threshold, not a reference card)
- **THEN** it is accepted without a resolution warning

#### Scenario: Recommended and maximum sizes are accepted
- **WHEN** the admin uploads a 900×1350 GIF with 16 frames, or a 1200×1800 GIF with 31 frames, each under 30 MiB
- **THEN** both are accepted

#### Scenario: Static formats remain compatible
- **WHEN** the admin uploads a single-frame PNG, JPEG or WebP of up to 10 MiB within the pixel limit
- **THEN** it is accepted as before, with an optional 2:3 crop or letterboxed display

#### Scenario: Animated static formats are rejected
- **WHEN** the admin uploads an animated PNG (APNG) or an animated WebP
- **THEN** the upload is rejected with error `media.animated_static_format`

#### Scenario: Extension or MIME type does not match the content
- **WHEN** a file named `card.png` contains GIF bytes
- **THEN** it is handled as a GIF by its signature, and a file whose signature is not a supported format is rejected with `media.unsupported_type`

#### Scenario: Over-limit animation is rejected
- **WHEN** a GIF has 301 frames, a width of 1201 px, a 3:4 aspect, a loop longer than 10 s, a frame rectangle outside the logical screen, or a size of 31,457,281 bytes
- **THEN** it is rejected with the matching typed error (`media.too_many_frames`, `media.dimensions`, `media.aspect`, `media.loop_duration`, `media.corrupt`, `media.too_large`), and nothing is stored

#### Scenario: Cumulative frame pixels exceeded
- **WHEN** a 900×1350 GIF has 56 frames (68,040,000 frame pixels)
- **THEN** it is rejected with `media.decoded_pixels` before any frame is decoded

#### Scenario: Decompression bomb is rejected before decoding
- **WHEN** a file under 1 MiB declares a 65535×65535 logical screen
- **THEN** it is rejected before any frame buffer is allocated, and peak working memory stays within 32 MiB

#### Scenario: Truncated GIF is rejected
- **WHEN** a GIF ends before its trailer, or has bytes after its trailer
- **THEN** it is rejected with `media.corrupt`

### Requirement: Derived static images and cross-surface playback
- Each card image MUST have a derived static poster (frame 1, fully composited) and a 300×450 thumbnail. These derived images MUST NOT replace the original.
- Lists, grids, the shop, the collection, card backs, emails and wallpaper export MUST use static images.
- Detail and revealed-card views on the Card Hub web, the App, the streamer site and OBS MUST play the original animation with its encoded timing and loop, only while visible.
- A view MUST NOT play more than 2 animations at the same time, and their combined frame pixels MUST stay at or below 67,108,864.
- Reduced motion, a decoder failure or a network failure MUST fall back to the static poster or thumbnail, and then to a placeholder.
- A 3:4 container MUST letterbox a 2:3 card and MUST NOT crop it.

#### Scenario: Reduced motion
- **WHEN** the viewer has reduced motion enabled (browser or OS setting, or an OBS overlay with `motion=static`)
- **THEN** animated cards show their static poster with a play control, and no animation starts automatically

#### Scenario: Playback failure
- **WHEN** a GIF fails to decode or load on any surface
- **THEN** the static poster or thumbnail is shown (a placeholder if that also fails), and ownership and draw results are unchanged

#### Scenario: Legacy 3:4 slot
- **WHEN** a 512×768 or 900×1350 card is shown in a 3:4 container such as 900×1200
- **THEN** the full card, including its frame, name and number, is visible with empty side margins, and nothing is cropped

#### Scenario: Grid of animated cards
- **WHEN** a set grid shows 20 animated cards
- **THEN** every tile shows its static thumbnail, and only the opened card plays its animation

### Requirement: Rarity finish
- Each rarity tier MUST have a finish from an extensible set that includes `none` (普), `holo` (閃), `gold_holo` (金) and `diamond` (鑽).
- The default seed MUST be 普/閃/金/鑽 with these finishes. Streamers MUST still be able to add, rename, recolor and reorder tiers, and existing tier assignments MUST NOT be remapped.
- A static card face MUST render its tier's finish as an overlay. An animated GIF face carries an embedded effect and MUST NOT receive an extra overlay.

#### Scenario: Default tiers
- **WHEN** the rarity page is opened with no tiers configured
- **THEN** 普, 閃, 金 and 鑽 are seeded in that order with finishes `none`, `holo`, `gold_holo` and `diamond`

#### Scenario: Finish on static and animated faces
- **WHEN** a static card and a GIF card both use tier 鑽
- **THEN** the static card shows the diamond finish overlay, and the GIF card plays its original frames with no added overlay

### Requirement: Idempotent ZIP manifest import
The admin MUST be able to import cards into one set from a ZIP whose root holds a NAS `manifest.json` in the v2 or v3 shape (design D6).
- Before anything is committed, every item MUST be validated: format, limits, the manifest's declared size, frames and loop, number, rarity mapping, the server-computed content hash, and the source hash when the original is included.
- Archive entries MUST be safe, and their names MUST be matched after NFC normalization.
- The preview MUST include a per-item report.
- Drafts MUST be created atomically, only after confirmation.
- Import MUST be idempotent per (tenant, set, number, content hash). It MUST NOT overwrite a card whose content differs, and MUST NOT modify published cards.
- A batch MUST stay within 50 cards, 1,000 entries, a 1.5 GiB expanded payload and 1,073,741,824 cumulative frame pixels, with at most 2 concurrent decodes.
- Each delivered card MUST keep the rarity its manifest states, without re-labelling or regenerating. The first batch MUST stay 5/5/5/5 as delivered. A batch composition target, such as 8/6/4/2 for the next 20-card batch, MUST NOT change imported labels, MUST NOT be enforced by the importer, and MUST NOT be used as draw odds.

#### Scenario: Reference batch imports
- **WHEN** the admin imports a ZIP of the 2026-12-05 v3 handoff (20 GIFs, 900×1350, rarity labels 普卡/閃卡/金卡/鑽卡) into set `SOUL`
- **THEN** the preview lists 20 valid items with the labels matched to 普/閃/金/鑽, and ignores the unreferenced `README.md`, `build_cards.py` and `contact_sheets/` entries with warnings, without executing any of them
- **AND** `SOUL-001`…`SOUL-020` are created as drafts with 5 each of 普, 閃, 金 and 鑽, and each stored GIF's SHA-256 equals its ZIP entry's hash

#### Scenario: Re-import is a no-op
- **WHEN** the same ZIP is imported into the same set again, or a committed batch is retried
- **THEN** all 20 items are reported as 未變更, and no card, serial or asset is created

#### Scenario: Different content for an existing number
- **WHEN** a manifest item uses an existing number but its file has a different content hash
- **THEN** that item is reported with `import.content_conflict`, and the existing card is unchanged

#### Scenario: Manifest and file disagree
- **WHEN** a manifest item declares 16 frames and 900×1350 but its file has 12 frames, the item's `original_file` hash differs from `source_sha256`, or its file is missing
- **THEN** the item is reported with `import.metadata_mismatch`, `import.source_hash_mismatch` or `import.file_missing`, and only valid items that the admin confirms are committed

#### Scenario: Unsafe archive or invalid number
- **WHEN** an entry has an absolute path, a `..` segment, a symlink, encryption, a compression ratio over 100:1, or a name that duplicates another after NFC normalization; or a `number` is duplicated after normalization (`1` and `"001"`), is neither an integer ≥ 1 nor a digit string, or belongs to a deleted card
- **THEN** the batch or item is rejected with `import.archive_unsafe`, `import.path_invalid`, `import.number_duplicate`, `import.number_invalid` or `import.serial_retired`

#### Scenario: Unmapped rarity
- **WHEN** a manifest rarity label matches no tier's name or code, even after removing a trailing 卡
- **THEN** the affected items stay blocked until the admin maps the label to a tier in the preview

#### Scenario: Batch over limit
- **WHEN** a manifest lists 51 cards, the archive has more than 1,000 entries, expands beyond 1,610,612,736 bytes, or exceeds 1,073,741,824 cumulative frame pixels
- **THEN** the batch is rejected with `import.batch_limit` before any item is committed

#### Scenario: Commit failure
- **WHEN** a storage error occurs while a confirmed batch is being committed
- **THEN** no draft from that batch is visible, its staged objects are cleaned up, and the batch can be retried
