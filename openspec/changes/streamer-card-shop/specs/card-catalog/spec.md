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
A card image MUST be a static PNG, JPEG or WebP, or a static or animated GIF, identified by its file signature. Every accepted image MUST stay within the per-file limits in design D6: at most 10 MiB, a decoded-pixel total (width × height × frames) of at most 16,777,216, and at most 64 MiB of decoded RGBA memory. A GIF MUST be 2:3 portrait with a logical-screen width of 256–1024 px, have 1–32 frames, and loop in at most 10 s. A GIF MUST be stored and published as its original bytes, without cropping, resizing or re-encoding, and MUST be identified by the SHA-256 of those bytes. The server MUST check the declared dimensions and frame count before it allocates decode buffers. Each violation MUST return a typed error, and nothing may be stored.

#### Scenario: Reference animated card is accepted unchanged
- **WHEN** the admin uploads a 512×768, 8-frame, infinitely looping GIF89a of 2.2 MB
- **THEN** it is accepted, the stored bytes have the same SHA-256 as the uploaded file, and the asset records format `gif`, 512×768, 8 frames, loop count 0 and its content hash

#### Scenario: Static formats remain compatible
- **WHEN** the admin uploads a single-frame PNG, JPEG or WebP of up to 10 MiB within the pixel limit
- **THEN** it is accepted as before, with an optional 2:3 crop

#### Scenario: Animated static formats are rejected
- **WHEN** the admin uploads an animated PNG (APNG) or an animated WebP
- **THEN** the upload is rejected with error `media.animated_static_format`

#### Scenario: Extension or MIME type does not match the content
- **WHEN** a file named `card.png` contains GIF bytes
- **THEN** it is handled as a GIF by its signature, and a file whose signature is not a supported format is rejected with `media.unsupported_type`

#### Scenario: Over-limit animation is rejected
- **WHEN** a GIF has 33 frames, a width of 1025 px, a 3:4 aspect, a loop longer than 10 s, a frame rectangle outside the logical screen, or a size over 10 MiB
- **THEN** it is rejected with the matching typed error (`media.too_many_frames`, `media.dimensions`, `media.aspect`, `media.loop_duration`, `media.corrupt`, `media.too_large`) and nothing is stored

#### Scenario: Decompression bomb is rejected before decoding
- **WHEN** a file under 1 MiB declares a 65535×65535 logical screen or more than 16,777,216 decoded pixels
- **THEN** it is rejected with `media.decoded_pixels` before any frame buffer is allocated

#### Scenario: Truncated GIF is rejected
- **WHEN** a GIF ends before its trailer, or has bytes after its trailer
- **THEN** it is rejected with `media.corrupt`

### Requirement: Derived static images and cross-surface playback
Each card image MUST have a derived static poster (frame 1, fully composited) and a thumbnail. These derived images MUST NOT replace the original. Lists, grids, emails and wallpaper export MUST use the static derivatives. Detail and reveal views on the Card Hub web, the App, the streamer site and OBS MUST play the original animation with its encoded timing and loop. No view MAY play more than 2 animated cards at the same time. A 3:4 container MUST letterbox a 2:3 card and MUST NOT crop it.

#### Scenario: Reduced motion
- **WHEN** the viewer has reduced motion enabled (browser or OS setting, or an OBS overlay with `motion=static`)
- **THEN** animated cards show their static poster with a play control, and no animation starts automatically

#### Scenario: Legacy 3:4 slot
- **WHEN** a 512×768 card is shown in a 3:4 container
- **THEN** the full card, including its frame, name and number, is visible with empty side margins, and nothing is cropped

#### Scenario: Grid of animated cards
- **WHEN** a set grid shows 20 animated cards
- **THEN** every tile shows its static thumbnail, and only the opened card plays its animation

### Requirement: Rarity finish
Each rarity tier MUST have a finish from an extensible set that includes `none` (普), `holo` (閃), `gold_holo` (金) and `diamond` (鑽). The default seed MUST be 普/閃/金/鑽 with these finishes. Streamers MUST still be able to add, rename, recolor and reorder tiers. A static card face MUST render its tier's finish as an overlay. An animated GIF face MUST NOT receive an extra finish overlay.

#### Scenario: Default tiers
- **WHEN** the rarity page is opened with no tiers configured
- **THEN** 普, 閃, 金 and 鑽 are seeded in that order with finishes `none`, `holo`, `gold_holo` and `diamond`

#### Scenario: Finish on static and animated faces
- **WHEN** a static card and a GIF card both use tier 鑽
- **THEN** the static card shows the diamond finish overlay, and the GIF card plays its original frames with no added overlay

### Requirement: Idempotent batch manifest import
The admin MUST be able to import cards into one set from a manifest folder. Every item MUST be validated (format, limits, manifest-declared size, frames and loop, number, rarity mapping, content hash, and the source hash when the original is supplied) before anything is committed. The preview MUST include a per-item error report. Import MUST be idempotent per (set, number) and MUST NOT overwrite a card whose content differs. A batch MUST stay within 50 items, 200 MiB and 268,435,456 cumulative decoded pixels. Imported cards MUST be drafts until they are published.

#### Scenario: Reference batch imports
- **WHEN** the admin imports the 2026-12-05 v2 manifest with its 20 GIFs (5 each of 普, 閃, 金 and 鑽) into set `SOUL`
- **THEN** the preview lists 20 valid items, `SOUL-001`…`SOUL-020` are created as drafts with the mapped rarities, and each stored GIF's SHA-256 equals the uploaded file's hash

#### Scenario: Re-import is a no-op
- **WHEN** the same manifest and files are imported into the same set again
- **THEN** all 20 items are reported as 未變更, and no card, serial or asset is created

#### Scenario: Different content for an existing number
- **WHEN** a manifest item uses an existing number but its file has a different content hash
- **THEN** that item is reported with `import.content_conflict`, and the existing card is unchanged

#### Scenario: Manifest and file disagree
- **WHEN** a manifest item declares 8 frames and 512×768 but its file has 6 frames, the item's `original_file` hash differs from `source_sha256`, or its file is missing
- **THEN** the item is reported with `import.metadata_mismatch`, `import.source_hash_mismatch` or `import.file_missing`, and only the items the admin confirms and that are valid are committed

#### Scenario: Unsafe path or invalid number
- **WHEN** a manifest `file` contains `..` or an absolute path, or a `number` is duplicated, not digits, or belongs to a deleted card
- **THEN** the item is rejected with `import.path_invalid`, `import.number_duplicate`, `import.number_invalid` or `import.serial_retired`

#### Scenario: Unmapped rarity
- **WHEN** a manifest rarity label matches no tier's name or code
- **THEN** the affected items stay blocked until the admin maps the label to a tier in the preview

#### Scenario: Batch over limit
- **WHEN** a manifest lists 51 items, or the files exceed 200 MiB or 268,435,456 cumulative decoded pixels
- **THEN** the batch is rejected with `import.batch_limit` before any item is committed

#### Scenario: Commit failure
- **WHEN** a storage error occurs while a confirmed batch is being committed
- **THEN** no card from that batch is created, and the batch can be retried
