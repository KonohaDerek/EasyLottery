## ADDED Requirements

### Requirement: Multi-streamer grouped collection
The mobile app MUST use only the Card Hub API with one viewer account and MUST show the collection grouped by streamer, then by set and rarity, with viewer-defined groups, search, and filters.

#### Scenario: Cards from two streamers
- **WHEN** a viewer has redeemed cards from two streamers
- **THEN** the collection shows two streamer groups under the same account

### Requirement: Redeem with pack-opening animation
The app MUST redeem a code against the Card Hub and play the pack-opening animation that reveals the card.

#### Scenario: Successful redemption
- **WHEN** a valid code is entered
- **THEN** the animation plays and the card appears in the collection

### Requirement: Capture protection and wallpapers
The phase-one store release MUST target Android and MUST block screenshots and recording of card screens on Android. Shared React Native code SHOULD remain portable to iOS, and iOS Safari web flows remain supported; native iOS capture protection, wallpaper export, and store submission are deferred until payment-model review is complete. Android phase one MUST offer wallpaper export within platform limits.

#### Scenario: Android capture
- **WHEN** a screenshot or recording is taken on a card screen on Android
- **THEN** the captured image is blank

#### Scenario: Native iOS release is deferred
- **WHEN** phase-one acceptance is evaluated
- **THEN** native iOS store submission and native iOS capture protection are out of scope

#### Scenario: Android sets wallpaper
- **WHEN** the viewer chooses "set as wallpaper"
- **THEN** Android saves the watermarked image and lets the viewer set it as the home or lock screen


### Requirement: Animated card media compatibility
Clients MUST support GIF playback and static fallback. Lists, shop, collection and ring of ten face-down cards use static thumbnails/card backs; card detail and revealed cards play GIF only when visible, with bounded concurrent playback and cancellation on navigation/background. On reduced motion, decoder failure or network failure use static thumbnail then placeholder. Embedded effects are not duplicated. Android phase one and iOS Safari web are acceptance targets; native iOS remains deferred. Android wallpaper export uses a static composited frame rendered at device resolution with existing viewer watermark; no animated wallpaper. Capture protection stays unchanged. #340/#341/#342 own the ten-card transaction and scissors/ring/reveal/collection workflow; no client-side draw or partial ownership.

#### Scenario: Animated card is revealed
- **WHEN** a viewer opens a revealed GIF card
- **THEN** the animation plays without duplicate embedded effects and the list retains static thumbnails

#### Scenario: Playback unavailable or reduced motion
- **WHEN** animation is disabled or cannot load
- **THEN** static thumbnail or placeholder is displayed without changing ownership
