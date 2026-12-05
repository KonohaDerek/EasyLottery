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

### Requirement: Animated card faces in the app
The app MUST show collection lists from static thumbnails, and MUST play a card's original animated media in the card detail and reveal views with its encoded timing and loop. When the OS reduced-motion setting is on, the app MUST show the static poster with a play control. The app MUST NOT play more than 2 animated cards at the same time.

#### Scenario: Open an animated card
- **WHEN** the viewer opens a GIF card from the collection
- **THEN** the detail view plays the full 2:3 animation without cropping, and the collection grid stays on static thumbnails

#### Scenario: Reduced motion in the app
- **WHEN** the OS reduced-motion setting is on
- **THEN** card detail and reveal views show the static poster until the viewer taps play

#### Scenario: Wallpaper from an animated card
- **WHEN** the viewer sets an animated card as wallpaper on Android
- **THEN** the exported wallpaper is the watermarked static poster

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
