<p align="center">
  <img src="https://img.shields.io/badge/Unity-6%20LTS-000000?style=for-the-badge&logo=unity&logoColor=white" alt="Unity 6 LTS"/>
  <img src="https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white" alt="C#"/>
  <img src="https://img.shields.io/badge/macOS%20%7C%20iPadOS%20%7C%20Linux-000000?style=for-the-badge&logo=apple&logoColor=white" alt="macOS, iPadOS, Linux"/>
  <img src="https://img.shields.io/badge/License-AGPL--3.0--or--later-blue?style=for-the-badge" alt="AGPL-3.0-or-later"/>
  <img src="https://img.shields.io/github/stars/tshrjn/openFIFA?style=for-the-badge&color=yellow" alt="Stars"/>
</p>

<h1 align="center">OpenFootball</h1>

<p align="center">
  <strong>Open-source next-gen football — built for hyperrealism inspired by GTA VI.</strong><br/>
  Full 11v11 broadcast matches &bull; Hyper-realistic ball physics &bull; 3D NeDO-draped kits &amp; 2K faces &bull; 2026–27 kits &amp; crests.<br/>
  Runs today on <strong>Mac, iPad &amp; Linux</strong> when you build it from source (no prebuilt download yet) — with <strong>Live Multiplayer on iPad, Mac &amp; Web</strong> coming soon.
</p>

<p align="center">
  <a href="#official-gameplay-trailer">Trailer</a> &bull;
  <a href="#play-it-on-your-devices">Devices</a> &bull;
  <a href="#features">Features</a> &bull;
  <a href="#roadmap--gta-vi-inspired-hyperrealism">Roadmap</a> &bull;
  <a href="#getting-started">Getting Started</a> &bull;
  <a href="#controls">Controls</a> &bull;
  <a href="#license">License</a>
</p>

---

## Official Gameplay Trailer

<p align="center">
  <a href="docs/media/kickoff.mp4?raw=true">
    <img src="docs/media/kickoff.gif" alt="OpenFootball trailer: match gameplay shown on a mock-up tablet" width="560"/>
  </a>
  <br/>
  <strong><a href="docs/media/kickoff.mp4?raw=true">&#9654; Watch the 16-second trailer with sound (MP4)</a></strong> &bull;
  <a href="docs/media/openfootball_trailer.mp4?raw=true">Watch the longer widescreen trailer</a>
  <br/>
  <em>In-engine gameplay captured on Linux. Device displays are mock-ups.</em>
</p>

---

## What is OpenFootball?

OpenFootball is an **open-source, broadcast-grade 11v11 football game** built from scratch in **Unity 6 LTS (URP)** — with a singular visual and simulation ambition: **push open-source sports gaming toward GTA VI–inspired hyperrealism**.

Every layer of the match is engineered from first principles in pure, deterministic C# (`OpenFifa.Core`, 2,400+ automated tests) paired with custom HLSL shaders and neural GPU cloth/hair simulation:

- **Hyper-realistic ball physics** — RK2 midpoint integration, wind vectors, smooth C² spin-shifted Reynolds drag crisis, Magnus curve/dip, Cross (2002) tangential turf elasticity, spin-coupled woodwork rebounds, and sloped elastic goal-net capture.
- **3D NeDO-draped kits &amp; 2K facial realism** — 3D jersey &amp; shorts meshes draped offline with NeDO cloth simulation, GPU Cosserat elastic rod ponytails, 2K dermal micro-pore normal/SSS maps, and per-player GPU craniofacial bone morphs.
- **Authentic matchday atmosphere** — Custom `OpenFifa/Turf` PBR grass shader with wet puddle reflections, FIFA pitch markings, on-pitch Main Referee &amp; touchline Assistant Referees, 2026–27 Premier League kits &amp; club crests, 4,255 voiced commentary &amp; stadium PA clips, and 54 layered match SFX/crowd tracks.

---

## Play It On Your Devices

| Platform | Status | Input &amp; Display |
|----------|--------|-------------------|
| **macOS** (Apple Silicon &amp; Intel, macOS 14+) | **Build from source** | Keyboard/Mouse, Xbox / PlayStation / MFi Bluetooth &amp; USB gamepads, 60 fps |
| **iPadOS** (iPad / iPad Pro) | **Build from source** | Native touch controls, Bluetooth gamepad, **External TV / HDMI Display** support |
| **Linux** (x86_64) | **Build from source** | Keyboard/Mouse &amp; gamepad; headless capture &amp; benchmark runner |
| **Web** (Browser / WebGPU) | **Coming Soon** | Instant play in browser + cross-platform live multiplayer |

There is no prebuilt download yet. An iPad TestFlight build is the first one planned. Until then, follow
[Getting Started](#getting-started) to build and play it in Unity 6.

---

## Features

| Pillar | What's Live on `main` |
|--------|------------------------|
| **11v11 Match Simulation &amp; Tactics** | Full 11v11 (plus 4v4 Rush &amp; Local 2P), 7 difficulty tiers (Beginner → Ultimate), 8 formations, live tactical styles, 5-star skill moves, `TriggerRun` / `CallShort` / `PassAndGo`, `KeeperRush`, 7-tier `AcceleRATE` kinematics, 7-man bench substitutions |
| **Hyper-Realistic Ball Physics** | RK2 midpoint integrator, wind vectors, Reynolds drag crisis, Magnus swerve/knuckleball, timed finishing &amp; charge meter, Cross tangential turf bounce, spin-coupled posts &amp; crossbar, deformable 3D goal nets |
| **3D Cloth, Hair &amp; 2K Faces** | Offline NeDO draped 3D jerseys/shorts (experimental runtime Tiny-NeDO GPU cloth, off by default), Cosserat hair rods + Kajiya-Kay/Marschner hair shader, 2K facial pore/SSS maps, GPU craniofacial morphs, crisp `1024×512` back prints |
| **2026–27 Kits, Crests &amp; Officials** | All 20 Premier League 2026–27 home/away/third/GK kits, club-specific metallic Roundel / Classic Shield / Modern crests, custom roster pack loader, skinned **Main Referee &amp; 2 Assistant Referees** with flags, full FIFA chalk markings |
| **HDR Stadium, Weather &amp; Broadcast Camera** | Tele Broadcast camera framing, procedural `OpenFifa/Turf` PBR grass with wet rain puddles, Daylight / Golden-Hour Dusk / Night Floodlights + Heavy Rain, multi-angle instant replays |
| **Commentary, PA &amp; Stadium Audio** | 85 commentary categories (1,103 lines, 4,255 voiced lead/analyst/PA `.ogg` clips via `commentary-audio-v3`), 54 layered match SFX/crowd/ambient WAVs, live ducking |
| **Menus &amp; Broadcast HUD** | Kick Off hub, Squad &amp; Tactics editor, Settings, Matchday Intro, dynamic Scorebug, Minimap Radar, Goal/Card/Replay broadcast overlays, Pause / Half-Time / Full-Time flow |

---

## Roadmap — GTA VI–Inspired Hyperrealism

Our roadmap is focused on two flagship frontiers: **cross-platform live multiplayer** and **GTA VI–caliber real-time hyperrealism**.

- [ ] **Live Multiplayer — iPad, Mac &amp; Web (Coming Soon)**
  - Real-time online 1v1 and co-op matches across **iPad, Mac, and Web browsers**
  - Rollback / deterministic lockstep networking built directly on our pure C# `OpenFifa.Core` simulation
  - Lobby matchmaking, friend invites, and cross-device spectator mode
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
git clone https://github.com/tshrjn/openFIFA.git
cd openFIFA

# Download the 4,255 voiced commentary & stadium PA clips (commentary-audio-v3, 34.6 MB)
./tools/commentary/fetch_clips.sh
```

### 2. Play in Unity Editor

1. Open Unity Hub → **Add project from disk** → select `openFIFA/OpenFifa`.
2. Open `Assets/Scenes/SinglePlayerMatch.unity` and press **Play**.
3. Pick your clubs, kits, time of day, weather, and difficulty in the Kick Off hub, then hit **PLAY KICK OFF**.

### 3. Build for Mac, iPad, or Linux

```bash
# macOS (Apple Silicon / Intel)
UNITY=/Applications/Unity/Hub/Editor/6000.3.10f1/Unity.app/Contents/MacOS/Unity
"$UNITY" -batchmode -nographics -quit \
  -projectPath ./OpenFifa \
  -executeMethod OpenFifa.Editor.BuildScript.BuildMacOSDev
open OpenFifa/build/macOS/OpenFifa.app

# Fast zero-Unity C# verification (compiles all 11 assemblies & runs pure C# tests)
bash tools/csbuild/compile_all.sh
bash tools/csbuild/run_pure_tests.sh
```

See [`docs/ROSTER_FORMAT.md`](docs/ROSTER_FORMAT.md) for custom roster packs on Mac &amp; iPad, and [`docs/CONTROLS.md`](docs/CONTROLS.md) for full control details.

---

## Controls

| Action | Keyboard / Mouse | Gamepad (Xbox / DualSense) |
|--------|------------------|----------------------------|
| Move | `WASD` / Arrow keys | Left Stick |
| Sprint | `Left Shift` (hold) | `RT` / `R2` |
| Pass / Switch Player | `Space` / `Q` | `A` / `Cross` &bull; `LB` / `L1` |
| Through Ball | `W` | `Y` / `Triangle` |
| Shoot / Timed Finish | `D` / Left Click | `B` / `Circle` |
| Lob / Cross | `E` | `X` / `Square` |
| Skill Moves | Right-stick / flick | Right Stick |
| Jockey / Sprint Jockey | `Ctrl` | `LT` / `L2` (+ `RT` / `R2`) |
| Tackle / Slide Tackle | `S` | `B` / `X` |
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
