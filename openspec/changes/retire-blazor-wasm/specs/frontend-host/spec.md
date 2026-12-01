## ADDED Requirements

### Requirement: API serves Vue after Wasm retirement

The API SHALL serve Vue from its own wwwroot/vue and robots.txt from /robots.txt, with no Blazor shell or WebAssembly framework assets.

#### Scenario: Vue document and retired asset requests

- **WHEN** a client requests / or /vue/index.html
- **THEN** the response contains /vue/assets/ references
- **AND** /index.html and /_framework/blazor.webassembly.js return 404

### Requirement: Existing bookmarks resolve to Vue

The API SHALL redirect known /legacy routes to Vue using HTTP 302 and preserve query strings, return 404 for unknown /legacy routes, and redirect integer editor IDs to the corresponding Vue edit query.

#### Scenario: Known and unknown legacy bookmarks

- **WHEN** a client requests /legacy/market?from=bookmark
- **THEN** the response is 302 with Location /market?from=bookmark
- **AND** /legacy and /legacy/ redirect to /
- **AND** /legacy/unknown returns 404

#### Scenario: Editor bookmarks

- **WHEN** a client requests /pokebox/editor/12 or /roulette/editor/12
- **THEN** the response is 302 to /pokebox?edit=12 or /roulette?edit=12 respectively
