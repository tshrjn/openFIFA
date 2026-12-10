<p align="center">
  <img src="https://img.shields.io/badge/Unity-6%20LTS-000000?style=for-the-badge&logo=unity&logoColor=white" alt="Unity 6 LTS"/>
  <img src="https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white" alt="C#"/>
  <img src="https://img.shields.io/badge/macOS-000000?style=for-the-badge&logo=apple&logoColor=white" alt="macOS"/>
  <a href="#license"><img src="https://img.shields.io/badge/License-AGPL--3.0--or--later-blue?style=for-the-badge" alt="AGPL-3.0-or-later License"/></a>
  <img src="https://img.shields.io/github/stars/tshrjn/openfifa?style=for-the-badge&color=yellow" alt="Stars"/>
</p>

<h1 align="center">OpenFootball</h1>

<p align="center">
  <strong>The open-source AAA arcade soccer game for macOS</strong><br/>
  5v5 fast-paced matches. Premium gameplay. Console-style football controls. Built with Unity. Powered by AI agents.
</p>

<p align="center">
  <a href="#getting-started">Getting Started</a> &bull;
  <a href="#gameplay">Gameplay</a> &bull;
  <a href="#contributing">Contributing</a> &bull;
  <a href="#request-for-art">Art Wanted</a> &bull;
  <a href="#roadmap">Roadmap</a>
</p>

---

## What is OpenFootball?

OpenFootball is an **open-source, AAA arcade-style 5v5 soccer game** for macOS. Think modern console football meets Sensible Soccer — fast matches, premium-quality gameplay, standard console-style controls (keyboard/mouse + Xbox-like gamepad), and pure fun.

Built from scratch using **Unity 6 LTS** with a unique twist: the entire codebase is being developed through **AI-assisted long-horizon task automation** — every feature starts as a test, every component is independently verifiable, and the entire development process is documented in real-time.

> **This is not just a game. It's an experiment in building complex software with AI coding agents.**

<p align="center">
  <img src="screenshots/gameplay_hero.png" alt="OpenFootball Gameplay - Night Stadium" width="720"/>
  <br/>
  <em>Rush mode: 4v4 night match with broadcast HUD, stadium floodlights, and FIFA-style controls</em>
</p>

---

## News & Updates

| Date | Update |
|------|--------|
| **2026-03-02** | Rush mode playable! Night stadium, broadcast HUD, 3D goal nets, minimap radar. 680+ tests pass. |
| **2026-02-27** | Project scaffolding complete. 50 user stories defined. Development begins. |

<!-- Add new entries at the top of this table -->

---

## Features

| Feature | Status |
|---------|--------|
| 5v5 arcade matches (4v4 Rush mode) | **Done** |
| AI opponents with FSM behavior | **Done** |
| Console-style keyboard/mouse controls | **Done** |
| Broadcast-style camera | **Done** |
| Match flow (kickoff, halftime, fulltime) | **Done** |
| Goal celebrations + replays | Planned |
| Team selection + formations | Planned |
| Sound effects + crowd audio | Planned |
| AAA gameplay optimized for macOS (60fps, <200MB, controller rumble) | In Progress |
| Local multiplayer (same device) | Planned |

---

## Getting Started

### Prerequisites

- **Unity 6 LTS** (6000.x) with macOS Build Support
- **macOS 14+ Sonoma**
- Git

### Installation

```bash
git clone https://github.com/tshrjn/openfifa.git
cd openfifa
```

Open in Unity Hub → **Add project from disk** → select `openfifa/OpenFifa` → ensure Unity 6 LTS is the editor version → **Open**.

---

## How to Start & Play

> The game is playable with 680+ automated tests passing.

### Quick Start (Unity Editor)

1. **Open the project** in Unity Hub (see Installation above)
2. **Wait for import** — first open takes a few minutes while Unity compiles scripts
3. **Open `Assets/Scenes/Match.unity`** and press **Play**
   - The `MatchOrchestrator` auto-bootstraps everything: pitch, players, ball, goals, camera, HUD
   - Move with **WASD**, sprint with **Shift**, pass with **Space**, shoot with **F**
   - Switch players with **Q**, tackle with **E**
4. **Full game flow**: Kickoff → First half (3 min) → Halftime → Second half → Fulltime

### Build & Run from Terminal

```bash
# Set your Unity path
UNITY=/Applications/Unity/Hub/Editor/6000.3.10f1/Unity.app/Contents/MacOS/Unity

# Build the macOS app
$UNITY -batchmode -nographics -quit \
  -projectPath ./OpenFifa \
  -executeMethod OpenFifa.Editor.BuildScript.BuildMacOSDev

# Launch
open OpenFifa/build/macOS/OpenFifa.app
```

### Run Tests

```bash
# Fast logic tests (580+ tests, <1s)
$UNITY -runTests -batchmode -nographics \
  -projectPath ./OpenFifa \
  -testPlatform EditMode \
  -testResults ./test-results/editmode.xml

# Physics & gameplay tests (100+ tests, ~3min)
$UNITY -runTests -batchmode \
  -projectPath ./OpenFifa \
  -testPlatform PlayMode \
  -testResults ./test-results/playmode.xml
```

### Capture Screenshots

```bash
$UNITY -batchmode \
  -projectPath ./OpenFifa \
  -executeMethod OpenFifa.Editor.ScreenshotCapture.CaptureAll \
  -logFile ./screenshots/unity_log.txt
# → screenshots/01_broadcast_view.png ... 05_birds_eye.png
```

### Match Flow

1. **Main Menu** → Play, Settings, or Credits
2. **Team Select** → Choose your team (4+ teams)
3. **Match** → 3-minute halves, 5v5, no offsides
   - Kickoff → First half → Halftime → Second half → Fulltime
   - Goals trigger celebration + replay camera
4. **Results** → Final score, match stats, play again

---

## Gameplay

OpenFootball is designed for quick, fun matches:

- **5v5 format** — faster pace than 11v11, easier to follow
- **3-minute halves** — complete matches in ~7 minutes
- **Simplified rules** — no offsides, no VAR, just play
- **Keyboard/mouse + Xbox gamepad** — standard console-style football controls
- **AI opponents** — difficulty scales from casual to challenging

### Controls (console-style)

| Action | Keyboard / Mouse | Xbox Gamepad |
|--------|-----------------|--------------|
| Move | WASD / Arrow keys | Left Stick |
| Pass | Space | A button |
| Through ball | W | Y button |
| Shoot | D / Left Click | B button |
| Tackle / Slide | S | X button |
| Sprint | Left Shift (hold) | RT (hold) |
| Switch player | Q | LB |
| Lob pass | E | RB |
| Pause | Escape | Start / Menu |

---

## Contributing

We welcome contributions from everyone! OpenFootball is built by the community, for the community.

### Ways to Contribute

- **Code** — Pick a user story from [`prd.json`](prd.json), write tests, implement the feature
- **Art & Assets** — See [Request for Art](#request-for-art) below
- **Testing** — Run the game, report bugs, write test cases
- **Documentation** — Improve docs, tutorials, code comments
- **Game Design** — Suggest mechanics, balance tweaks, game feel improvements

### Development Workflow

1. Check [`prd.json`](prd.json) for available user stories
2. Read [`docs/IMPLEMENT.md`](docs/IMPLEMENT.md) for coding conventions
3. Write tests first (TDD) — see [`docs/TESTING.md`](docs/TESTING.md)
4. Implement the feature
5. Run the full test suite
6. Submit a PR with the story ID in the title (e.g., `US-003: Ball physics`)

### Code Standards

- **Namespace**: `OpenFifa.*`
- **Testing**: NUnit 3, `[Category("USXXX")]` tags, tolerance-based assertions
- **Architecture**: Pure C# logic separated from MonoBehaviour, ScriptableObjects for tuning
- **Style**: `[SerializeField] private` fields, no public fields on MonoBehaviours

See [`CLAUDE.md`](CLAUDE.md) for the complete coding guide.

### Contributor License Agreement

Every contribution needs the openFIFA [Contributor License Agreement](CLA.md): you keep your copyright and grant a
license that also lets the project offer commercial licenses. Agree by ticking the box in the pull request template.
See [`CONTRIBUTING.md`](CONTRIBUTING.md).

---

## Request for Art

**We need artists!** OpenFootball currently uses placeholder assets (Unity primitives with solid colors). We're looking for contributors to help with:

### Characters
- High-fidelity humanoid character models (15-30K triangles per character)
- Team jersey textures with player numbers, names, and team crests (10+ teams with distinct colors)
- Goalkeeper-specific model variant with unique gear
- LOD variants: LOD0 (30K tri), LOD1 (5K tri), LOD2 (1K tri)

### Animations
- Motion-capture quality: dribbling, first touch, ball control, headers, bicycle kicks
- Celebrations: 5+ unique goal celebrations with cinematic flair
- Goalkeeper: diving saves, punching, distributing, catching
- Animation blending for smooth 60fps transitions

### Environment
- Full stadium models (8 crowd sections, floodlight towers, player tunnels, advertising boards)
- Pitch details (4K grass texture with mowed bands, corner flags, nets)
- Scoreboard, dugouts, and broadcast camera positions

### Lighting
- Dynamic stadium floodlights, volumetric effects, time-of-day presets (Day, Dusk, Night)

### Audio
- Crowd chants and reactions (10+ variations for different game situations)
- Spatial 3D audio positioning on the pitch
- Dynamic crowd volume reactive to game events
- Commentary clips (optional, stretch goal)
- Menu music

### Art Style Guide

We're targeting **AAA visual quality inspired by EA FC / FIFA / PES** — photorealistic characters, detailed stadiums, and broadcast-camera clarity. We're targeting photorealistic quality with broadcast-camera clarity -- think EA FC 25 / eFootball visual fidelity.

**Accepted formats**: FBX, glTF/GLB (models), PNG (textures, up to 4K), WAV (audio), TTF/OTF (fonts)

**License requirement**: Assets committed to this repository must be redistributable in source form and must allow commercial use and relicensing as part of openFIFA, for example **CC0, CC-BY, or MIT**. Licenses with ShareAlike or NonCommercial terms, and assets that may only be shipped inside a built game (Mixamo, Unity Asset Store EULA content, most TurboSquid/CGTrader licenses), cannot be committed. See [`CONTRIBUTING.md`](CONTRIBUTING.md#third-party-assets-and-code).

See [`docs/ASSETS.md`](docs/ASSETS.md) for the full asset pipeline guide and list of sources we're using.

---

## Roadmap

Development is organized into 7 phases with 56 user stories:

```
Phase 1: Foundation        [US-001 — US-008]  ██████████  100%
Phase 2: Core Gameplay     [US-009 — US-018]  ██████████  100%
Phase 3: Game Feel         [US-019 — US-027]  ██████████  100%
Phase 4: UI & Menus        [US-028 — US-035]  ██████████  100%
Phase 5: Polish & Platform  [US-036 — US-043]  ██████████  100%
Phase 6: Asset Integration [US-044 — US-050]  ██████████  100%
Phase 7: AAA Polish        [US-051 — US-056]  ░░░░░░░░░░  0%
```

See [`docs/PLAN.md`](docs/PLAN.md) for detailed milestones and [`prd.json`](prd.json) for all user stories.

---

## Architecture

OpenFootball follows a **test-driven, agent-friendly architecture**:

```
OpenFifa/
├── Assets/
│   ├── Scripts/
│   │   ├── Core/          # Pure C# game logic (EditMode testable)
│   │   ├── Gameplay/      # MonoBehaviour controllers
│   │   ├── AI/            # Player AI, formations, goalkeeper
│   │   ├── UI/            # HUD, menus, transitions
│   │   └── Audio/         # Sound management
│   ├── ScriptableObjects/ # All tunable parameters
│   ├── Scenes/            # MainMenu, TeamSelect, Match, Results
│   ├── Prefabs/           # Player, Ball, Pitch, Goal, UI elements
│   └── Tests/
│       ├── Editor/        # EditMode tests (fast, pure logic)
│       └── Runtime/       # PlayMode tests (physics, integration)
├── docs/                  # Long-horizon task docs
└── prd.json               # User stories & task graph
```

Key principle: **Pure C# logic is separated from MonoBehaviour** so core game logic (scoring, match state, formations, AI decisions) can be tested in EditMode (milliseconds) without starting the Unity engine.

---

## Tech Stack

| Component | Technology |
|-----------|-----------|
| Engine | Unity 6 LTS (2022.3+) |
| Render Pipeline | Universal Render Pipeline (URP) |
| Language | C# |
| Testing | NUnit 3 (Unity Test Framework) |
| CI/CD | GameCI (GitHub Actions) |
| Camera | Cinemachine |
| Input | Unity Input System |
| Physics | PhysX |
| UI | Unity UI + TextMeshPro |
| Target | macOS 14+ Sonoma |

---

## AI-Driven Development

OpenFootball is an experiment in **agent-driven game development**. Every feature is:

1. **Specified** as a user story with testable acceptance criteria ([`prd.json`](prd.json))
2. **Test-driven** — tests written before implementation ([`docs/TESTING.md`](docs/TESTING.md))
3. **Built by AI agents** — Claude Code sessions following the long-horizon task pattern
4. **Verified automatically** — 10-layer test suite with zero human visual verification required
5. **Documented in real-time** — every session logs decisions and progress ([`docs/DOCUMENTATION.md`](docs/DOCUMENTATION.md))

Inspired by:
- [OpenAI Codex Long Horizon Tasks](https://developers.openai.com/cookbook/examples/codex/long_horizon_tasks/)
- [Anthropic's AI-Built C Compiler](https://www.anthropic.com/engineering/claude-compiler)
- [Cursor's Planner-Worker-Judge Architecture](https://www.cursor.com/blog/scaling-with-agents)

---

## Star History

<a href="https://star-history.com/#tshrjn/openfifa&Date">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=tshrjn/openfifa&type=Date&theme=dark" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=tshrjn/openfifa&type=Date" />
   <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=tshrjn/openfifa&type=Date" />
 </picture>
</a>

---

## License

Copyright (C) 2026 Tushar Jain.

Everything in this repository (source code and original assets) that is not listed in
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) is licensed under the
**GNU Affero General Public License v3.0 or later** (SPDX: `AGPL-3.0-or-later`), with an additional permission for the
Unity engine and Apple platform SDKs. See [`LICENSE`](LICENSE) for the full license text and
[`LICENSE-EXCEPTION.md`](LICENSE-EXCEPTION.md) for the exception.

**In plain English** (this summary is not the license and not legal advice):

- You may use, study, modify and share openFIFA for free, including for education and research.
- If you distribute openFIFA (modified or not), you must offer its complete source code, under the same license, to
  everyone you give it to. If you run a modified version as a network service (for example an online multiplayer
  server), you must offer its source code to its users.
- The Unity exception lets openFIFA be built and shipped with the Unity engine, Unity's own packages and Apple's
  macOS/iOS/iPadOS SDKs, even though those are not open source. It covers only those components, not any other
  proprietary code.

### Commercial licensing

If you want to use openFIFA in a closed-source or commercial product without the AGPL's obligations, a separate
commercial license is available from the copyright holder. To ask about one, open a
[GitHub issue with the `commercial-license` label](https://github.com/tshrjn/openFIFA/issues/new?template=commercial-license.md)
(the "Commercial license enquiry" template adds the label for you; issues are public, so keep confidential details out),
or reach [@tshrjn](https://github.com/tshrjn) on GitHub.

This is the same dual-licensing model used by [Qt](https://www.qt.io/licensing/) and
[MySQL](https://www.mysql.com/about/legal/licensing/oem/): open source under a copyleft license, with a commercial
license for those who cannot meet its terms. Contributions are accepted under the [CLA](CLA.md), which is what makes
the commercial option possible.

### Third-party assets

Third-party assets and code bundled with openFIFA (for example the commentary voices, the TextMesh Pro resources and
the Liberation Sans font) keep their own licenses. See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

### Real-world names and data

Real club, player, league and stadium names and related data (for example the Premier League roster pack) are not
covered by the AGPL, by the Unity exception or by any openFIFA commercial license, and openFIFA grants no rights in
them. Their use does not imply endorsement by or affiliation with any of them. See
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md#real-world-names-and-data-not-licensed).

---

## Community

- [GitHub Issues](https://github.com/tshrjn/openfifa/issues) — Bug reports and feature requests
- [GitHub Discussions](https://github.com/tshrjn/openfifa/discussions) — Questions, ideas, and general chat
<!-- - [Discord](https://discord.gg/openfifa) — Real-time community chat -->

---

<p align="center">
  Built with determination and AI agents.<br/>
  <strong>Star this repo</strong> if you believe open-source gaming deserves better.
</p>
