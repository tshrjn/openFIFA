<p align="center">
  <img src="https://img.shields.io/badge/Unity-6%20LTS-000000?style=for-the-badge&logo=unity&logoColor=white" alt="Unity 6 LTS"/>
  <img src="https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white" alt="C#"/>
  <img src="https://img.shields.io/badge/macOS%20%7C%20iPadOS%20%7C%20Linux-000000?style=for-the-badge&logo=apple&logoColor=white" alt="macOS, iPadOS, Linux"/>
  <img src="https://img.shields.io/badge/License-AGPL--3.0--or--later-blue?style=for-the-badge" alt="AGPL-3.0-or-later"/>
  <img src="https://img.shields.io/github/stars/tshrjn/openFIFA?style=for-the-badge&color=yellow" alt="Stars"/>
</p>

<h1 align="center">OpenFootball</h1>

<p align="center">
  <strong>11 against 11. Your iPad is the pitch.</strong><br/>
  Play by touch or pair a controller. On Mac, use a gamepad or keyboard.<br/>
  Build the open-source game for iPad, Mac or Linux.
</p>

<p align="center">
  <a href="#play-it-on-your-devices">Play on iPad or Mac</a> &bull;
  <a href="#controls">Controls</a> &bull;
  <a href="#roadmap">Roadmap</a> &bull;
  <a href="#license">License</a>
</p>

<p align="center">
  <a href="docs/media/kickoff.mp4?raw=true">
    <img src="docs/media/kickoff.gif" alt="OpenFootball gameplay in a simulated tablet display. Watch the 16-second trailer." width="560"/>
  </a><br/>
  <strong><a href="docs/media/kickoff.mp4?raw=true">Watch the 16-second trailer with sound</a></strong> &bull;
  <a href="docs/media/openfootball_trailer.mp4">Watch the widescreen trailer</a><br/>
  <sub>In-engine gameplay captured on Linux. Device displays are mockups.</sub>
</p>

## What is OpenFootball?

OpenFootball is an **open-source, broadcast-grade 11v11 football game** built from scratch in **Unity 6 LTS (URP)** — with a singular visual and simulation ambition: **push open-source sports gaming toward GTA VI–inspired hyperrealism**.

Every layer of the match is engineered from first principles in pure, deterministic C# (`OpenFifa.Core`, 2,400+ automated tests) paired with custom HLSL shaders and neural GPU cloth/hair simulation:

- **Hyper-realistic ball physics** — RK2 midpoint integration, wind vectors, smooth C² spin-shifted Reynolds drag crisis, Magnus curve/dip, Cross (2002) tangential turf elasticity, spin-coupled woodwork rebounds, and sloped elastic goal-net capture.
- **Real-time 3D NeDO cloth &amp; 2K facial realism** — Draped 3D jersey &amp; shorts meshes driven by Tiny-NeDO FP16 GPU compute shaders, Cosserat elastic rod hair dynamics, 2K dermal micro-pore normal/SSS maps, and per-player GPU craniofacial bone morphs.
- **Authentic matchday atmosphere** — Custom `OpenFifa/Turf` PBR grass shader with wet puddle reflections, FIFA pitch markings, on-pitch Main Referee &amp; touchline Assistant Referees, 2026–27 Premier League kits &amp; club crests, 4,255 voiced commentary &amp; stadium PA clips, and 54 layered match SFX/crowd tracks.

---

## Play It On Your Devices

| Platform | Status | Input &amp; Display |
|----------|--------|-------------------|
| **iPadOS** | [Build with Unity and Xcode](#play-on-ipad) | Touch controls, Bluetooth gamepad, external display |
| **macOS** | [Build with Unity](#build-on-mac) | Keyboard, Xbox or PlayStation controller |
| **Linux** | Build from source | Keyboard or gamepad |
| **Web** | Coming soon | Online multiplayer is planned exclusively for browsers |

The native builds include local multiplayer. For now, you need to build from source. There is no public TestFlight invite or browser match link yet.

---

## Features

| Pillar | What's Live on `main` |
|--------|------------------------|
| **11v11 Match Simulation &amp; Tactics** | Full 11v11 (plus 4v4 Rush &amp; Local 2P), 7 difficulty tiers (Beginner → Ultimate), 8 formations, live tactical styles, 5-star skill moves, `TriggerRun` / `CallShort` / `PassAndGo`, `KeeperRush`, 7-tier `AcceleRATE` kinematics, 7-man bench substitutions |
| **Hyper-Realistic Ball Physics** | RK2 midpoint integrator, wind vectors, Reynolds drag crisis, Magnus swerve/knuckleball, timed finishing &amp; charge meter, Cross tangential turf bounce, spin-coupled posts &amp; crossbar, deformable 3D goal nets |
| **3D Cloth, Hair &amp; 2K Faces** | Offline NeDO draped 3D jerseys/shorts + runtime Tiny-NeDO FP16 GPU cloth, Tiny-NeDO hair rods + Kajiya-Kay/Marschner hair shader, 2K facial pore/SSS maps, GPU craniofacial morphs, crisp `1024×512` back prints |
| **2026–27 Kits, Crests &amp; Officials** | All 20 Premier League 2026–27 home/away/third/GK kits, club-specific metallic Roundel / Classic Shield / Modern crests, custom roster pack loader, skinned **Main Referee &amp; 2 Assistant Referees** with flags, full FIFA chalk markings |
| **HDR Stadium, Weather &amp; Broadcast Camera** | Tele Broadcast camera framing, procedural `OpenFifa/Turf` PBR grass with wet rain puddles, Daylight / Golden-Hour Dusk / Night Floodlights + Heavy Rain, multi-angle instant replays |
| **Commentary, PA &amp; Stadium Audio** | 85 commentary categories (1,103 lines, 4,255 voiced lead/analyst/PA `.ogg` clips via `commentary-audio-v3`), 54 layered match SFX/crowd/ambient WAVs, live ducking |
| **Menus &amp; Broadcast HUD** | Kick Off hub, Squad &amp; Tactics editor, Settings, Matchday Intro, dynamic Scorebug, Minimap Radar, Goal/Card/Replay broadcast overlays, Pause / Half-Time / Full-Time flow |

---

## Roadmap

- [ ] **Browser-only online multiplayer** (coming soon)
  - Join a match from a link and play against a friend in the browser.
  - Keep local multiplayer available in the native builds.
- [ ] **GTA VI–Inspired Hyperrealism**
  - Next-gen photogrammetry-grade facial skin shading, expressive eye wetness, micro-sweat beads, and muscle/tendon deformation
  - Volumetric stadium god-rays, dynamic cloud shadows, atmospheric haze, and rain-soaked kit darkening
  - Full-body motion matching &amp; physics-blended collisions, shirt-pulling, and turf divot/slide-mark persistence
  - Dense animated 3D stadium crowds with scarves, flags, and reactive seat-wave choreography
- [ ] **Career, Tournaments &amp; Community Roster Hub**
  - Full season tables, cup competitions, transfer window, and one-tap community roster pack sharing

---

## Getting Started

### Prerequisites

- **Unity 6 LTS** (`6000.3.10f1` or newer 6000.x) with macOS / iOS / Linux Build Support
- **Git** (and Python 3 for optional commentary/capture tools)

### 1. Clone &amp; Fetch Voiced Commentary Clips

```bash
git clone --branch media/apple-kickoff https://github.com/tshrjn/openFIFA.git
cd openFIFA

# Optional commentary download. Requires tar and zstd on PATH.
./tools/commentary/fetch_clips.sh
```

### 2. Play in Unity Editor

1. Open Unity Hub → **Add project from disk** → select `openFIFA/OpenFifa`.
2. Open `Assets/Scenes/SinglePlayerMatch.unity` and press **Play**.
3. Pick your clubs, kits, time of day, weather, and difficulty in the Kick Off hub, then hit **PLAY KICK OFF**.

### Play on iPad

1. On a Mac, install Xcode and add **iOS Build Support** for the project’s editor version in Unity Hub.
2. In Unity, go to **File → Build Profiles**. Select iOS, switch platforms, then use **OpenFootball → Build → iOS** to export the project.
3. If the export contains a Podfile, install [CocoaPods](https://guides.cocoapods.org/using/getting-started.html), run `cd OpenFifa/build/iOS && pod install` from the repository root, and open `Unity-iPhone.xcworkspace`. Without a Podfile, open `OpenFifa/build/iOS/Unity-iPhone.xcodeproj`.
4. Select the **Unity-iPhone** app target and choose your team under **Signing & Capabilities**. Enable automatic signing and use a unique bundle identifier.
5. Connect your iPad, choose it as the run destination and press **Run**. Use touch controls or connect a controller over Bluetooth before kick-off.

### Build on Mac

Run from the root of the checkout with Unity closed.

```bash
UNITY=/Applications/Unity/Hub/Editor/6000.3.10f1/Unity.app/Contents/MacOS/Unity
"$UNITY" -batchmode -quit -buildTarget OSXUniversal \
  -projectPath "$PWD/OpenFifa" \
  -executeMethod OpenFifa.Editor.BuildScript.BuildMacOSDev
open OpenFifa/build/macOS/OpenFootball.app
```

Choose your teams and hit **PLAY KICK OFF**. To help test the game, [open an issue](https://github.com/tshrjn/openFIFA/issues/new) with your device model, control scheme and the moment you noticed a problem.

See [`docs/ROSTER_FORMAT.md`](docs/ROSTER_FORMAT.md) for custom roster packs on Mac &amp; iPad, and [`docs/CONTROLS.md`](docs/CONTROLS.md) for full control details.

---

## Controls

| Action | Keyboard | Gamepad (Xbox / DualSense) |
|--------|------------------|----------------------------|
| Move | `WASD` | Left Stick |
| Sprint | `Left Shift` (hold) | `RT` / `R2` |
| Pass / Switch Player | `Space` / `Q` | `A` / `Cross` &bull; `LB` / `L1` |
| Through Ball | `R` | `Y` / `Triangle` |
| Shoot / Timed Finish | `F` | `B` / `Circle` |
| Lob / Cross | `E` | `X` / `Square` |
| Skill Moves | `I` `J` `K` `L` | Right Stick |
| Jockey / Sprint Jockey | `C` (+ `Left Shift`) | `LT` / `L2` (+ `RT` / `R2`) |
| Tackle / Slide Tackle | `F` / `E` | `B` / `X` |
| Pause | `Escape` | `Start` / `Options` |

---

## Architecture

```text
openFIFA/
├── OpenFifa/
│   └── Assets/
│       ├── Scripts/
│       │   ├── Core/          # Pure C# simulation, physics, AI, tactics, rosters (zero UnityEngine deps)
│       │   ├── Gameplay/      # Unity presentation, Cloth (Tiny-NeDO), Pitch, Stadium, SinglePlayer UI
│       │   ├── AI/            # Legacy & adapter AI components
│       │   └── Audio/         # Match audio planner & controller
│       ├── Shaders/           # OpenFifa/Kit, OpenFifa/Hair, OpenFifa/Turf, OpenFifa/SkyDome, OpenFifa/Eye
│       ├── Resources/         # Tiny-NeDO compute shaders & FP16 weights, 2K Face/Hair maps, 54 Audio WAVs
│       ├── StreamingAssets/   # 2026-27 Premier League & fictional rosters, Commentary bank & audio index
│       └── Tests/             # 2,400+ pure C# & Unity EditMode tests
├── tools/                     # Blender cloth/face/hair pipelines, commentary TTS/mux, csbuild, perfbench
└── docs/                      # Media, controls, roster format, architecture & session logs
```

---

## Contributing

Run the fast C# checks from the repository root before opening a change.

```bash
bash tools/csbuild/compile_all.sh
bash tools/csbuild/run_pure_tests.sh
```

Contributions are welcome! Check [`.github/ISSUE_TEMPLATE/`](.github/ISSUE_TEMPLATE/), [`CONTRIBUTING.md`](CONTRIBUTING.md), and [`docs/TESTING.md`](docs/TESTING.md). All contributions are accepted under the [CLA](CLA.md).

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

Third-party assets and code bundled with openFIFA (for example the commentary voices, NeDO/Tiny-NeDO cloth runtime,
TextMesh Pro resources, and the Liberation Sans font) keep their own licenses. See
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

### Real-world names and data

Real club, player, league and stadium names and related data (for example the Premier League roster pack) are not
covered by the AGPL, by the Unity exception or by any openFIFA commercial license, and openFIFA grants no rights in
them. Their use does not imply endorsement by or affiliation with any of them. See
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md#real-world-names-and-data-not-licensed).

---

## Community

- [GitHub Issues](https://github.com/tshrjn/openFIFA/issues) — Bug reports, gameplay feedback, and feature ideas
- [Report a bug](https://github.com/tshrjn/openFIFA/issues/new?template=bug_report.yml) — something broke, crashed or looked wrong
- [Share gameplay feedback](https://github.com/tshrjn/openFIFA/issues/new?template=gameplay_feedback.yml) — you played a match; tell us how it felt
- [Suggest an idea](https://github.com/tshrjn/openFIFA/issues/new?template=idea.yml) — a mode, mechanic, tool or improvement

---

<p align="center">
  <strong>Star this repo</strong> if you believe open-source football deserves GTA VI–level ambition.
</p>
