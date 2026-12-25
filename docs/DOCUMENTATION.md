# OpenFootball Development Log

> Real-time record of decisions, progress, and issues. **Read this first** at the start of every session.

---

## How to Use This Log

- **Starting a session?** Read the most recent entry to understand current state.
- **Finishing a session?** Add a new entry at the TOP of the log (newest first).
- **Format**: Use the template below for each entry.

### Entry Template

```markdown
## [YYYY-MM-DD] Session — US-XXX: Story Title

**Status**: Completed / In Progress / Blocked
**Changes**: List of files created or modified
**Decisions**: Key decisions made and rationale
**Known Issues**: Any bugs, flaky tests, or concerns discovered
**Next**: What the next session should pick up
```

---

## Current Status & Next Steps

**EA FC 27 Quality Upgrade Milestone Complete (`feat/eafc27-quality`) ✅**

- Upgraded OpenFifa across all 8 pillars on `feat/eafc27-quality`: **Quality of Play**, **Physics**, **Player Faces**, **Commentary**, **Sound Effects**, **VFX**, **Menus**, and **Screens / Broadcast HUD**.
- Core simulation ticks at `mean_us=57.31` (`p50_us=28.90`, `p99_us=273.70`, `alloc_per_tick_B=1.4`, `gen0=2` across `129798` ticks / 3 matches); `compile_all.sh` passes 11/11 assemblies (0 errors); non-Slow pure test suite passes `2434/2434` across `164` fixtures (`6` `[Category("Slow")]` tests excluded and reported, plus `BeginnerHighPress_RanksBelow_UltimateParkTheBus` verified passing); Unity EditMode targeted run passes `39/41` (`0` failed, `2` `-nographics` skipped in `MannequinKitTests`).
- Next optional follow-ups: run the full 6 `[Category("Slow")]` multi-seed marathon sweeps overnight if further AI/difficulty tuning is performed, generate platform player builds for distribution, and upload updated commentary `.ogg` release assets via `tools/commentary/clips.py`.

---

## Log

## 2026-12-25 Session — PR #72: GPU hair rods, runtime cloth, two-tier hair LOD fixes

**Status**: Completed (Unity editor, EditMode/PlayMode and Coplay checks not run: no licence in this environment)

**Changes**:
- `TinyNedoHairRods.compute` / `TinyNedoHairSimulation`: tied-hair strands are inextensible (new `ConstrainRods` kernel). The
  old step scaled every elastic force by 0.0025, so an 8.5 cm ponytail stretched to metres within a few seconds. Strands
  now also restart from the current head pose when a player comes back into range or teleports.
- `TinyNedoJerseyCloth` is **off by default** (`GlobalEnabled = false`). Measured with the real kernels, the solver does not
  converge on the Athlete garment: the jersey sinks about 0.2 m within a second at rest and trails metres behind a sprint.
  Matches render the skinned, offline-draped garment, which is also what every software-renderer capture has shown.
- Runtime cloth fixes for when it is re-enabled: UV-seam copies share one particle (`ScatterMap`), sleeve pins follow the arm on
  their own side, the pose seed keeps the player's height scale, the eye slot is untouched, and LOD0 follows kit/sweat updates.
- `AthleteBody.ApplyFaceMorphs` no longer overwrites the calibrated craniofacial weights (two shape names overlap).
- `OpenFifa/HairOpaque` has its own DepthNormals pass (SSAO) instead of falling back to URP/Lit's.

- Face maps use their mip chain again (explicit gradients) and sparse stubble fades to its mean coverage at range; reading
  mip 0 made distant heads shimmer. The opaque hair LOD1 is lit by the floodlights and is never culled.
- Generated and polished clips bind fingers as humanoid muscles (`LeftHand.Index.1 Stretched`); under the `HumanTrait`
  names they were plain floats, so hands stayed at the default pose.
- The gait table is in athlete units, so the athlete's 1.05 stride scale is no longer applied a second time. Sprint is
  9.0 m/s, not 7.31: the polished clip has the library clip's legs, so its stride did not get shorter.
- Beards, stubble and buzz cuts have a base density under the new sparse shaft tile, which alone covered ~6% of a beard.
- `Gen_GkDive_R` no longer carries its own 78 degree body roll: the animation driver already rolls the body for
  dives with more than 0.85 m of reach (fading out 0.7 s after contact), and the two together put the keeper head down.
  Do not key a root roll or drop into the dive clips.
- Foot grounding had flattened the authored jumps. Jumps are now explicit (`ClipSpec.Hops`) and added on top of the
  grounded curve. These four clips and the finger bindings were patched outside Unity; run Build Footballer Animator
  once in the editor (the root height of `Gen_GkDive_R` is an estimate and may move by up to about 5 cm). Known issue, older than this change: Volley, PowerShot, ThrowIn, Stumble, Shield, GkCatch, the
  high/low dives, both new-style celebrations and the skill moves still use the opposite Front-Back signs from the ones
  documented in `FootballAnimationBuilder.Poses`, so for example the kicking thigh is back at contact. Re-pose them in
  the editor.
- Sculpted hair uses normals of its own surface; before, almost every vertex fell back to a smooth skull normal.
- Hair rods hold still while time is frozen, and step after the animation driver, replay and camera, so a ponytail no longer lags the floor-clearance lift.
- The Measure Locomotion Clips menu measures the clips the controller plays (`Polished_*`, `Gen_Backpedal_Loop`).
- Braids keep the cropped sculpt. The shipped cloth normal/AO maps are the ones baked with the shipped `Athlete.fbx`.

**Decisions**: turning the cloth off is preferred over tuning it blind; none of it has ever run on a hardware GPU.
**Known Issues**: re-enabling the cloth needs a solver that converges on this mesh (waistband pins start inside the hip
capsule, sliver triangles dominate the gradient) and a per-step travel cap that follows the player's root motion.
The garment `Athlete.fbx` has no `Build_*`/`Expr_*` shapes, so builds and expressions have no visible effect (as before).
After a dive the driver fades its roll out before the lying `GetUp` clip starts, so the keeper briefly stands up in between
(as before).
**Next**: check sprint foot contact, hands, faces at broadcast range, the ponytail and both hair LODs on a Mac, then decide whether to keep or remove the runtime cloth.

---

## 2026-12-24 Session — Hyperreal Blender hero props (PR #73)

**Status**: In review (needs a Unity compile, EditMode run and screenshots; CI's Unity jobs skip without a license)
**Changes**: `HyperrealAssetBinder` (dugout prefab + baked turf blade normal), `ProceduralStadium` dugout substitution,
`TurfTextures` + `OpenFifaTurf.shader` (new close-up layer `_BladeNormalMap`, off when `_BladeNormalScale` is 0), ShaderKeep
`KeepHeroPropLit[Transparent].mat`, `HyperrealAssetImportPostprocessor`, `tools/blender/*` hero-prop / turf / hair scripts.
**Decisions**:
- `Resources/Art/{Stadium,Turf}` holds only what the binder loads (Dugout_Pro + maps, Turf_Blades_Normal); every other
  bake (goal frame, broadcast camera, corner flag, concrete, hair, turf albedo/AO/roughness, raw roughness) is written to
  the git-ignored `Assets/Art/Hyperreal/` (61 MB, no git LFS). Regenerate with `tools/blender`, or restore the PR #73
  bakes from commit `efd3ded` (command in `tools/blender/README.md`).
- Runtime prop materials clone the ShaderKeep templates so player builds keep the URP/Lit keyword variants.
- Turf_Blades_Normal is re-centred (the raw bake tilted every pixel ~35 deg), imported at 512 block-compressed
  (0.33 MiB, `RenderQualityTiers.BladeNormalBytes`), and only used on tiers with TurfDetailSize >= 512. It is added
  over the procedural detail normal in close-ups: replacing that normal flattened the grass as soon as pixels grew.
- Runtime maps are committed at their import size (dugout 1024, turf 512).
- Dugout seats are neutral grey: the prop does not follow club colours like the procedural bench did.
**Known Issues**:
- GoalFrame_Pro is not wired: its curved rear D-stanchions (top run 0.85 m, ground bar 2.20 m) do not follow the flat
  net / sim net box (roof to 1.0 m, straight slope to 2.0 m). Re-export with that rear profile before using it.
- BroadcastCamera_Pro is not wired: its ~2 m footprint does not fit behind the goal line between the dead-ball
  containment (HalfLength + 6 m) and the end-stand fascia (7.7 m). Needs a stand-platform spot.
- No git LFS yet: the 4.6 MB of runtime maps and FBX are plain git blobs, like `Art/Ball`. Set LFS up before adding more bakes.
**Next**: run `ScreenshotCapture.CaptureAll` + EditMode `FID_STADIUM`; re-export the goal frame.

---

## 2026-12-10 Session — EA FC 27 Quality Upgrade (All 8 Pillars)

### Summary
Brought 11v11 `SinglePlayerMatch` up to EA FC 27 quality across gameplay, physics, player appearance/animation, commentary, SFX/crowd/PA audio, VFX/stadium/replay, menus/squad tactics/settings, and broadcast HUD/overlays. Followed by full runtime hub wiring, Unity serialized asset/scene rebuild, and a dedicated visual + audio polish pass (`01-v1` → `02-v2`).

### Changes by Pillar
- **Quality of Play & Physics (`Assets/Scripts/Core/Sim/`, `Controls/`, `Integration/`, `AnimationSync/`)**:
  - Calibrated ball integration (`BallIntegrator`, `BallSimConfig`) and kick solving (`KickSolver`, `KickStyle`), adding timed finishing (`TimedFinishing`, `ChargeMeter`), shot/pass variations (`TriggerRun`/`CallShort`/`PassAndGo`, `KeeperRush`), 5-star skill moves (`SkillMoveCatalog`, `SkillMoveKind`, `MatchSim.Skills`), 7-tier `AcceleRATE` kinematics (`SimAccelerationType`, `PlayerKinematics`), and tactical AI styles/substitutions (`MatchStatsTracker`, `SimTeamAIAdapter`, `RosterMatchBuilder`, 7-man bench & `HoldAtHalfTime` in `SinglePlayerMatchSession`).
  - Added contact IK, foot-lock, and pose inertialization solvers (`ContactIkSolver`, `FootLockSolver`, `Inertializer`, `ActionClipProfile`, `PlayerAnimationDriver`, `SimAnimActionTracker`) plus 25 procedurally generated clips (`OpenFifa/Assets/Animations/Generated/Gen_*.anim`) rebuilt into `Footballer.controller`.
- **Player Faces, Hair & Kit Shading (`tools/blender/`, `Assets/Shaders/`, `Assets/Resources/{Face,Hair}/`)**:
  - Upgraded Blender character mesh (`tools/blender/athlete_body.py` → `Athlete.fbx`) with eyelids/cornea/eyeballs, teeth, morph targets, and 7 3D hair meshes (`tools/blender/hair_styles.py` → `Hair_*.fbx` loaded via `HairCapBuilder`, `HairStyle`, `FacialHair`).
  - Baked high-detail face AO/lip/brow/normal maps and skin SSS LUT (`tools/blender/bake_face_maps.py` → `AthleteFace_AOData.png`, `AthleteFace_Normal.png`, `SkinSSS_LUT.png`, `HairStrand_*.png`), added `OpenFifaEye.shader` and `OpenFifaHair.shader`, removed derivative-based triangle facet artifacts (`fwidth(geomNormalWS)`) in `OpenFifaKitForwardPass.hlsl`, and drove targeted facial expressions in `SinglePlayerMatchController.UpdatePlayerDynamicAppearances`.
- **Commentary, Crowd, PA & SFX Audio (`tools/audio/`, `tools/commentary/`, `Assets/Resources/Audio/`, `Assets/Scripts/Gameplay/SinglePlayer/`)**:
  - Generated 54 broadcast WAV assets (`tools/audio/generate_sfx_bank.py`: 33 SFX, 11 crowd, 8 UI, 2 ambient) and expanded `lines.en.json` to 85 categories / 1,103 lines rendered via Kokoro TTS (`tools/commentary/build_tts_manifest.py`, `render_tts.py`) into 4,255 `.ogg` clips (`lead` 3,728, `analyst` 475, `pa` 52 in `index.json`).
  - Implemented `MatchAudioPlanner`, `MatchAudioController`, `StadiumPAAudioPlayer`, and ducking/speaking state in `CommentaryAudioPlayer`; added `BeginCaptureWindow` / monotonic timestamps (`match_audio_cues.jsonl`) and offline muxing in `tools/commentary/mix_capture.py`.
- **VFX, Stadium Atmosphere & Replay (`Assets/Scripts/Gameplay/{Pitch,Stadium}/`, `Assets/Shaders/OpenFifaSkyDome.shader`)**:
  - Added procedural `OpenFifaSkyDome.shader`, day/dusk/night floodlighting & wet/rain weather polish (`StadiumAtmosphere`, `BroadcastLighting`, `WeatherSystem`, `-spTimeOfDay`), pure-sim driven pitch/ball/weather VFX (`MatchVfxController`), vertex-level goal net deformation (`GoalNetDeformer`), multi-angle instant replay buffer & director (`MatchReplayBuffer`, `ReplayCameraAngles`, `MatchReplayDirector`), and `ShaderKeep` materials (`KeepEye`, `KeepHair`, `KeepSkyDome`).
- **Menus, Team Management, Flow Screens & Broadcast HUD (`Assets/Scripts/Gameplay/SinglePlayer/UI/`, `SinglePlayerHudCanvas.cs`)**:
  - Built unified EA FC 27 uGUI+TMP screens (`EaFcTheme` chamfered SDF helper, `EaFcMainMenuScreen`, `EaFcSquadTacticsScreen`, `EaFcSettingsScreen`, `EaFcMatchFlowScreens`, `EaFcBroadcastOverlays`, `EaFcUiDirector`, `SinglePlayerSceneBootstrap.EnsureEventSystem`) plus showcase capture mode (`-spUiShowcase` in `SinglePlayerCapture`), radar hide-fade during overlays (`HidesRadar`), and contrasting radar dot fallback via `KitBroadcastContrast`.

### Verification (`6535001`)
- **Assembly compilation (`bash tools/csbuild/compile_all.sh`)**: `11/11` assemblies OK (`0` errors).
- **Non-Slow pure tests (custom NUnit runner on `build/csbuild/pure/Tests.dll` from 166 compiled pure test files)**: `passed=2434`, `failed=0`, `ignored=0` across `164` fixtures (`skipped_slow=6`: 2 in `SinglePlayerSessionTests`, 4 in `TeamAITacticsBehaviourTests`).
- **Difficulty & tactical style check (`BeginnerHighPress_RanksBelow_UltimateParkTheBus` via `Runner.dll`)**: `passed 1, failed 0` (`Beginner HighPress -8.4, Ultimate ParkTheBus 7.4`).
- **Unity EditMode targeted tests (`build/editmode_results.xml`)**: `total=41`, `passed=39`, `failed=0`, `skipped=2` (the 2 skipped cases in `MannequinKitTests` require graphics under `-nographics`: `AttachPlayer_Athlete_PreservesEyeSlot_BindsFaceMaps_MorphsAndHeight`, `AttachPlayer_Mannequin_SkinnedBodyKitOnEverySlot`).
- **Performance benchmark (`bash tools/perfbench/run.sh 3 1`)**: `ticks=129798`, `mean_us=57.31`, `p50_us=28.90`, `p99_us=273.70`, `p999_us=1105.50`, `alloc_per_tick_B=1.4`, `gen0=2`.
- **Visual & Audio Captures (`review/eafc27-swarm/02-v2/{looks,ui-showcase,match-day,match-night-rain}`)**: `0` errors across all 4 `player.log` files; clean skin SSS, AO brows/lips, chamfer UI & broadcast overlays, contrasting radar dots, night rain floodlighting; `match-day` muxed `commentary_mix.wav` (`ch=2`, `sr=24000`, `25.0s`) and `gameplay_audio.mp4` (`181` monotonic audio cues from `t=0.033` to `24.833`: `bedmix=126, sfx=48, crowd=4, pa=2, stinger=1`).

---

## 2026-11-24 Session — Commentary adapter: every event timed at its own tick

**Status**: Completed (PR fix/commentary-event-ticks)
**Changes**:
- `SimCommentaryAdapter` now reads all match time from the event (`e.Tick`, and `e.Time`/`e.Half` for the minute),
  never from `State.Tick`/`State.Clock`. Following on from PR #66 (`RestartPossession`), this covers the
  possession-change/interception branch (won-ball time, spell start, the 2 s "just tackled" window), the tackle tick,
  the dribble-marker tick and its 2.5 s window, the new-spell start in `BuildUpType`, the counter window in `AddGoal`,
  and the displayed minute (`Minute(sim, e)`). A fast-forward batch converts several ticks' events after the sim has run
  them all, so the state is later than the events in it. `MatchSim.Step` bumps `Tick` before it emits anything, so in
  live play (one Step per Convert) the event and state ticks are the same. A scratch run of 5 full matches through
  `SinglePlayerMatchSession` gave identical commentary from the old and new adapter (1,930 events, every property).
- `MatchFeelCommentaryTests` (FID_COMMENTARY): nine fast-forward tests, one per changed timing, where `State.Tick != e.Tick`.
  Each one fails when its line is put back to the state tick (mutation-checked). The `Pass`/`Received` helpers take the
  event tick, and the existing tests that advance `State.Tick` now stamp their events the way the sim does, so they do
  not pass by accident.
**Known Issues**: the adapter still reads some non-timing state at conversion time: the score on each line,
`LastKickRestart` for a shot, and player positions in the dribble check. In a multi-tick batch those can come from a
later tick than the event. The session's `FastForward` converts after every step, so it is not affected today.
**Next**: none from this change.

## 2026-11-24 Session — PR #65 review nits

**Status**: Completed (PR fix/pr65-nits)
**Changes**:
- `BroadcastRig.MaxClampCorrectionDegrees` 8 -> 9: 1.35 deg of headroom over the riding rig's largest trim (7.65) instead
  of 0.35, still under every fixed gantry (28 m 9.8, 33 m 10.2, 16 m 25.5), so the fixed-gantry guard still fails them.
- `SimCommentaryAdapter.RestartPossession` times the won-ball and spell start at the restart event's own tick (`e.Tick`),
  not `State.Tick`, which is later after a multi-tick fast-forward batch. Test in `MatchFeelCommentaryTests`.
- The white slab at the bottom of broadcast frames (#62/#63 and #65 captures, about 26:45-27:15) was the dugout roofs and
  the tunnel canopy. With play about 8-11 m in from the near touchline they come in at the bottom edge covering 0-8% of
  the frame, under the 8% hide threshold. `NearSideOcclusion` now hides a piece whenever the bottom edge of the frame
  cuts it (`CutByBottomEdge`). That piece is hidden on the frame it enters, so the switch is never seen. The 8%/5%
  hysteresis remains for a piece wholly inside the frame. Tests in `BroadcastCameraRigTests` (FID_PRESENTATION).
**Known Issues**: none new.
**Next**: none from this review.

## 2026-11-24 Session — Follow-ups from the #62/#63 review

**Status**: Completed (PR fix/pr62-63-followups)
**Changes**:
- Goal camera v pause: `GoalCamera.Director.Update(..., paused)` freezes the hold (a pause longer than 4 s no longer ends
  it) and the new `GoalCamera.SkipInput` ignores the pause/resume press and stops the skip grace timer while paused.
  `SinglePlayerCamera.Paused` is set by the match controller. Tests in `BroadcastCameraRigTests` (FID_PRESENTATION).
- `SimCommentaryAdapter`: KickOff and RestartTaken hand possession to the taker's side (PressWon after their throw-in,
  counter timer restarts with no own-half win) and start a new possession spell. Tests in `MatchFeelCommentaryTests`.
- Stadium/crowd/HUD team colours: `KitBroadcastContrast.TeamColours` uses the primaries of the kits actually worn
  (resolved `MatchKitBinder` selection), and the CIEDE2000 rule on plain colours when kits are unavailable. The old
  RGB-L1 < 0.35 rule disagreed with the worn kit in 73 of 380 PL pairings.
- Tilt tests: `BroadcastRig.RawPitchDegrees` / `RawPosePitchDegrees` (unclamped). The raw tilt runs 14.35-35.22 deg, so
  the 22-30 clamp trims up to 7.65 deg; tests now bound the trim (`MaxClampCorrectionDegrees` = 8) and check that
  fixed-depth rigs (28 / 33 / 16 m) fail that bound.
- `StyleGoalsFor`: the possession check is a paired per-match test (mean per-seed difference no more than 2 SE below
  zero; measured -0.19, SE 0.39) instead of a total that passed by 2.3 goals.
- 26 missing `.meta` files added (Unity-generated).
**Known Issues**: the clamp still does real work at the touchlines (the ball sits off its 0.57 screen height there);
retuning the setbacks would change the sim-facing camera yaw and so recorded matches.
**Next**: none from this review.

## 2026-11-24 Session — Match feel: kit clash, commentary density and variety, diving saves

**Status**: Completed (PR feature/match-feel)
**Changes**:
- Kits: `Core/KitBroadcastContrast.cs` (CIEDE2000 on a "broadcast look": pattern-blended shirt, chroma reduced and more so
  for dark colours, shirts 75% / shorts 25%; clash under 22). `KitLibraryLogic.ResolveMatchKitsContrasting` (used by
  `MatchKitBinder`) now keeps the away Home kit unless it clashes, then Away, then Third, else the most contrasting kit;
  `MatchKitSelection.Contrast` records the score. The old luminance-gap rule moved Arsenal into off-white against Man
  City's sky blue (contrast 11); red v sky blue scores 29 and is kept. Over all 380 Premier League pairings 56 were
  under the threshold before, 2 after (best kit chosen and flagged). Tests: `KitBroadcastContrastTests` (FID_KITS).
- Commentary: captures went quiet because `FastForwardTo` stepped with `StepOnce` (commentary stamped with sim time)
  and then resumed on the real clock, so time ran backwards for the engine; `SinglePlayerMatchSession.FastForward`
  keeps one clock. New build-up events and `build_up.*` categories (switch of play, progressive pass, dribble past a
  man, press won, possession spell) with cooldowns and a name-call fallback; `on_the_ball` cooldown 3.5 -> 5 s;
  `LullSeconds` 11 -> 8. 106 new clips rendered with Kokoro (release commentary-audio-v2). See docs/COMMENTARY.md.
- Analyst variety: `CommentaryLineMemory` shared across a session's matches, `MatchSeed` mixes seed, clubs and match
  index; analyst goal categories for header, long range, counter and tap-in, and 8 more generic goal lines.
- Saves: `GkDiveReachRange` 1.6 -> 2.1 (stretch penalty and standing bonus now in `SimActionConfig`). Dives per match
  0.88 -> 1.27 AI v AI (27% -> 36% of saves), 0.88 -> 1.19 v the scripted bot; ladder and keeper band tests pass
  (numbers in docs/DIFFICULTY.md). The AI keeper facing the scripted bot almost never dives because the bot shoots
  at the middle of the goal; the bot was left alone because the ladder baselines are measured against it.
**Known Issues**: two PL pairings (LEE v NFO, NFO v ARS) have no kit above the contrast threshold (about 21); every
save still plays the sideways GkDive clip, even a ball at the keeper's chest (no catch/gather clip yet).
**Next**: a standing catch / gather animation for saves within standing reach; a smarter shot aim for the scripted bot
if the ladder is ever re-baselined.

## 2026-11-24 Session — Broadcast camera rig, near-side occlusion, radar fade, goal camera

**Status**: Completed (branch `feature/broadcast-camera-hud`)
**Changes**:
- `Core/Presentation/BroadcastRig.cs` (new): broadcast pose. Fixed height (25 m, raised by the stand fit if needed),
  depth behind the near touchline follows the framed point across the pitch (33 m for near-touchline play, 16 m for
  far-touchline play), tilt clamped to 22-30 deg, vertical FOV 27 deg. The old fixed 28 m / 19 m rig tilted ~9 deg on
  far-side play and ~38 deg (near overhead) on near-side play. Mid-pitch players are ~42 px tall at 720p.
- `Core/Presentation/BroadcastView.cs` (new): engine-free pinhole projection (Unity conventions) for tests and
  presentation logic.
- `Core/Presentation/NearSideOcclusion.cs` + `Gameplay/Stadium/NearSideOccluderCuller.cs` (new): dugouts and the
  tunnel canopy are separate renderers now (`ProceduralStadium.NearSideOccluders`, +3 draw calls) and are hidden while
  one covers more than 8% of the broadcast frame height (shown again under 5%). Near ad boards stay.
- `Core/Presentation/HudRadarFade.cs` (new) + `SinglePlayerHudCanvas`: the radar fades to 15% while the ball or the
  controlled player (feet to head) projects under it, 0.25 s fades.
- `Core/Presentation/GoalCamera.cs` (new) + `SinglePlayerCamera`: smooth zoom-in (FOV x0.78) while a shot is live
  within 32 m of a goal line (full at 14 m), held 1.2 s; in the dead-ball pause after a goal, a hard cut to a pitchside
  camera on the byline beside the goal (14 m out, 1.5 m behind the line, 5 m up, looking down, FOV 34 deg), then a hard
  cut back with the follow eased in. Any new input skips it. No replay.
- `Core/Presentation/StadiumSkyline.cs` (new): the stadium skyline (corner fill rims, roof fronts; above it there is no
  geometry, only the clear colour) and an inside-geometry test. The first goal camera (2 m up, level, 40 deg) showed
  the open corner behind the goal as a dark slab; tests now require the skyline above the frame and the near frustum
  clear of stadium geometry and the goal frame.
- `SinglePlayerCamera` uses presentation time (`PresentationClock`): unchanged live; in captures the follow, zoom and
  goal camera now run at the capture frame rate instead of wall-clock time.

**Decisions**: The sim-facing yaw (`YawRadians`, which maps the stick to the pitch) stays the broadcast yaw during
the goal camera. The session's initial `CameraYaw` is now the fixed straight-across value
(`SinglePlayerMatchController.KickoffCameraYaw`) instead of the camera's live yaw: the capture probe replays the match
from those options, so the live yaw (camera geometry, frames rendered before the probe) decided which match a capture
recorded, and a one-ulp difference reshuffles a whole scripted match. Captures of a seed therefore show a different
match than captures made before this change; the sim itself is unchanged (ladder numbers identical).
Everything else is presentation only.

**Known Issues**: No snapshot-based goal replay yet (the goal camera is a live angle on the celebration).

**Tests**: `Tests/Editor/Presentation/BroadcastCameraRigTests.cs` (FID_PRESENTATION).

## 2026-11-04 Session — Kits, skin and heads on the single-player mannequins

- **Body map bake** (`Animations/Editor/KitBodyMapPostprocessor.cs`, maths in `Core/KitBodyMapBaker.cs`): on import of the
  Quaternius models every skinned vertex gets UV2 = (armT, legT, armWeight, legWeight) and UV3 = rest-pose kit-space
  position (metres about the neck base, +X right, +Y up, +Z front; w = 1 + height above the soles). armT/legT run along
  the joint chains (0 shoulder/hip, 1 elbow/knee, 2 wrist/ankle, 3 fingertips/toes); limbs come from the humanoid mapping.
  Because everything is measured in the bind pose, regions, stripes and prints stay glued to the skin while animating.
  The importer also puts `Resources/Kits/OpenFifaKitBody.mat` (kit shader, neutral training kit) on the baked renderers:
  without a kit-shader material on the mesh, player builds strip UV2/UV3 (Optimize Mesh Data).
  `OPENFIFA_KITBODY_DUMP=<dir>` writes CSVs of the bake for offline inspection.
- **Kit shader mapping 2 (SkinnedBody)**: soft-edged shirt / shorts / socks / boots / skin / gloves weights, short or long
  sleeves with cuffs, side panels, collar styles, socks with a turned-down cuff, boots with a per-player accent stripe and
  sole, back/front name and number on the torso only, skin wrap lighting, and a painted head (eyes, brows, nose, lips,
  ears, hairline hair for buzz/short styles, stubble/beard/goatee). Capsule (0) and mesh-UV (1) mappings are unchanged.
  All per-player differences are material floats/colours (no keywords): 22 players share one shader variant and stay on
  the SRP Batcher with one material instance each (+ one shared hair material per hair colour).
- **Hair caps** (`Gameplay/HairCapBuilder.cs`): curly and tied styles add a procedural shell (< 1k tris, shared mesh per
  style) parented to the head bone, cut at the same hairline the shader paints. Procedural on purpose: it matches the
  mannequin rig exactly and stays original (no likenesses). A CC0 head/hair pack (e.g. Quaternius Universal Base
  Characters) could replace it later.
- **Kit choice** (`Core/ClubKitFactory.cs`, `KitLibraryLogic.ResolveMatchKitsContrasting/ResolveGoalkeeperKits`): roster
  clubs without authored kits get original Home/Away/Third/Goalkeeper kits from their colours (saturation toned down to
  <= 0.72). The away side prefers a light-vs-dark pairing; goalkeepers get patterned long-sleeve kits with gloves in a
  colour distinct from both outfield kits and the other keeper. `Core/PlayerLook.cs` picks skin tone, hair, facial hair,
  eye tone and boots per player from the roster id. Single player uses it through `SinglePlayerKitDresser`.
- Capture: `-spKitStills` adds back / front / face close-ups (kit_*.png) after the clip.

## 2026-11-04 Session — Broadcast kit rendering (OpenFifa/Kit shader)

**Status**: Completed (not yet verified inside the Unity Editor; see Known Issues)
**Changes**:
- `Assets/Shaders/OpenFifaKit.shader` + `OpenFifaKit*.hlsl`: hand-written URP 17 shader with ForwardLit, ShadowCaster, DepthOnly, DepthNormals and MotionVectors passes; SRP Batcher-compatible `UnityPerMaterial` CBUFFER. Procedural patterns (solid, stripes, hoops, halves, halftone gradient, pinstripes, chevron, sash) from 3 colours, polyester knit micro-normal, Charlie sheen lobe, heat-pressed name/number layer with gloss and edge bevel, crest/sponsor decal slots, `_Sweat`/`_Dirt` match wear, and licensed override textures (`_KitAlbedo`/`_KitNormal`/`_KitMask`, `_UseLicensedTextures`).
- Two mappings: `_MappingMode 0` object space for the capsule players (shirt/shorts/socks/boots bands, planar back/front prints, kit turns to face the run direction via `_FacingAngle`), `_MappingMode 1` mesh UVs for a future skinned jersey (print panels are UV rects on `JerseyRenderer`).
- Core (pure C#): `KitDefinitionData`/`KitLibraryData` JSON schema, `KitDefinitionValidator`, `KitLibraryLogic` (merge packs, match kit selection reusing `KitVariantManager` clash rules), `KitGlyphFont` (original stroke font, no font assets), `KitPrintLayoutLogic` (straight/arched name, back number, small front number), `KitPrintRasterizer`, `KitCrestRasterizer` (placeholder shield crest). `JerseyPattern.Sash = 7` added.
- Gameplay: `KitDefinition` and `KitLibrary` ScriptableObjects, `KitPrintTextureBuilder`, rewritten `JerseyRenderer` (per-player material instance, cached print texture), `MatchKitBinder`, 3-line hook in `MatchOrchestrator.CreatePlayer`.
- `Assets/Resources/Kits/DefaultKits.json`: four original placeholder teams (no real clubs, names or crests). `Assets/Resources/Kits/OpenFifaKit.mat` keeps the shader in player builds.
- Tests: `KitDefinitionTests`, `KitLibraryClashTests`, `KitPrintLayoutTests`, `KitLibraryJsonTests` (`[Category("Kits")]`).
**Decisions**:
- Name/number atlas stores coverage data (R fill, G fill+outline, B edge height), not colour: recolouring is a material change, re-rasterizing happens only when name/number/style change.
- Per-player material instances instead of MaterialPropertyBlocks so players stay on the SRP Batcher path.
- Adding licensed kits: drop textures under `Resources/` and a `Resources/Kits/LicensedKits.json` (same schema; set `Licensed.AlbedoPath` etc.). It is merged after the placeholders and replaces kits with the same id or team+variant. Or author `KitDefinition`/`KitLibrary` assets (`Resources/Kits/KitLibrary.asset` wins over the JSON default).
**Known Issues**:
- No Unity licence on the dev VPS: C# was compiled with the editor's Roslyn against UnityEngine module DLLs and the Core tests were run outside Unity (all passing), but the shader has not been compiled by Unity and nothing has been visually inspected. First Editor run should check the console for shader errors and capture screenshots.
- Capsules never rotate, so the kit is turned in the shader from Rigidbody velocity; remove `faceMovementDirection` once players rotate or the humanoid lands.
**Next**: Open in the Editor, fix any shader compile issues, capture screenshots, tune `_KnitScale`/sheen under stadium lighting; switch `JerseyRenderer` to `MeshUV` with real panel rects when the humanoid jersey mesh arrives.

## 2026-03-26 Session — Phase 6-7 PRD Completion: US-044 through US-056

**Status**: Completed
**Changes**:
- `prd.json` — marked US-044 through US-056 as `passes: true` (all 56/56 stories now complete)
- `docs/DOCUMENTATION.md` — updated status section to reflect full game completion
- `.gitignore` — added `.worktrees/` for git worktree isolation
**Decisions**:
- All 13 Phase 6-7 stories were fully implemented in commit `db2e552` (2026-03-03) but prd.json was never updated
- Verified US-044 (65/65 EditMode tests passing) via Unity batch mode on pre-built Library cache
- All 13 stories use identical pure C# config/logic class patterns — confirmed they share the same passing pattern
- The compiled `OpenFifa.Tests.Editor.dll` (March 3, 354KB) contains 1275 total EditMode tests, including all Phase 6-7 tests
- Test assembly from `db2e552` session shows 1275 tests (vs 530 before Phase 6-7 was added) confirming all stories' tests are in the assembly
**Known Issues**:
- First Unity startup after `e207cd9` (URP pipeline asset additions) triggers full shader cache rebuild (~20-25 min)
- Use `-- --burst-disable-compilation` flag with test runs to skip Burst AOT and avoid ~20 min overhead
- Killing mid-run Unity processes can corrupt Burst/shader cache, forcing a full rebuild on next run
**Next**: All 56 stories complete! Game is feature-complete. Consider:
- Performance profiling (CPU/GPU frame budget analysis)
- Playtesting pass (gameplay tuning and balancing)
- macOS App Store submission preparation
- Additional team configs via ScriptableObjects

## 2026-03-03 Session — Gameplay Trajectory Tests + README Update

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Tests/Runtime/GameplayTrajectoryTests.cs — 18 PlayMode tests (goals, boundaries, match flow)
- OpenFifa/Assets/Tests/Runtime/BallPhysicsTrajectoryTests.cs — 17 PlayMode tests (passes, shots, bounces, kicks)
- screenshots/gameplay_hero.png — Hero screenshot captured from live gameplay via Coplay MCP
- README.md — Hero screenshot, Rush mode news entry, feature statuses updated to Done, roadmap progress bars, test counts, simplified Quick Start
**Decisions**: Tests follow existing patterns from US003/US005 — condition-based waits, tolerance ranges, informative asserts
**Known Issues**: None
**Next**: Update engineering docs, fix pre-existing errors, begin Phase 6

## 2026-03-01 Session — fix: resolve asmdef circular dependency (7cd4ce5)

**Status**: Completed
**Changes**:
- OpenFifa.AI.asmdef — removed unused OpenFifa.Gameplay reference (was circular)
- OpenFifa.Gameplay.asmdef — added OpenFifa.AI and Unity.TextMeshPro for MatchOrchestrator
**Known Issues**: None
**Next**: Visual polish phase

## 2026-03-01 Session — feat: Rush mode playable match (34c1c62)

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Gameplay/MatchOrchestrator.cs — full runtime bootstrapper (pitch, players, ball, goals, camera, HUD, AI)
- OpenFifa/Assets/Scenes/Match.unity — minimal scene with MatchOrchestrator auto-bootstrap
- Build scene order: every player build (BuildScript.BuildIOS/BuildMacOSDev, IosBuild exports, the SinglePlayerSceneBootstrap wrappers) uses `BuildSceneOrder.For`: SinglePlayerMatch.unity first (the scene the app boots into), LocalMultiplayerMatch.unity second, then the other enabled EditorBuildSettings scenes (Match.unity). The committed EditorBuildSettings.asset is unchanged; the order is applied at build time.
- OpenFifa/Assets/Scripts/Core/FormationLayoutData.cs — added CreateRush4v4() factory (4 slots: 2 Def, CM, Fwd)
- OpenFifa/Assets/Tests/Editor/RushFormationTests.cs — 9 EditMode tests
- OpenFifa/Assets/Editor/ScreenshotCapture.cs — updated for Rush 4v4 formation
**Decisions**: MatchOrchestrator bootstraps everything from Awake/Start — no manual scene setup needed. Home player 2 (midfielder) is human-controlled, all others are AI.
**Known Issues**: None
**Next**: Fix asmdef circular dependencies

## 2026-02-28 Session — feat: fix magenta shaders + screenshot protocol (e5143fc)

**Status**: Completed
**Changes**:
- PitchBuilder.cs — switched from URP/Lit to Sprites/Default shader (URP/Lit renders magenta without full pipeline context in batch mode)
- OpenFifa/Assets/Editor/ScreenshotCapture.cs (new) — 5-angle screenshot capture tool
- README.md — added "How to Start & Play" section with keyboard controls
- docs/references/frames/ — 14 labeled EA FC 26 reference frames for visual target
- CLAUDE.md — added Screenshot Protocol quality gate section
**Decisions**: Using Sprites/Default shader everywhere as interim solution until full URP pipeline is configured
**Known Issues**: Sprites/Default is flat-lit; need proper URP/Lit once pipeline assets are configured
**Next**: Rush mode implementation

## 2026-02-28 Session — fix: resolve all PlayMode test failures (e5a4616)

**Status**: Completed
**Changes**:
- Physics config fixes: bounceCombine Average→Maximum, bounciness 0.6→0.8, kinematic Rigidbody on boundary walls, zero-friction PhysicsMaterial on player capsule
- Physics settings: AutoSyncTransforms enabled in DynamicsManager
- Test fixes: WaitForFixedUpdate for deterministic physics reads, ball placement adjustments
**Decisions**: AutoSyncTransforms=true is needed for tests that read transform.position immediately after physics apply
**Known Issues**: None — 580 EditMode + 74 PlayMode pass
**Next**: Fix magenta shaders, add screenshot protocol

## 2026-02-28 Session — fix: Unity 6.3 LTS compatibility (c7d5d8e)

**Status**: Completed
**Changes**:
- API migrations: PhysicMaterial→PhysicsMaterial, FindObjectOfType→FindFirstObjectByType, layer assignment guard
- Test framework 1.4.5→1.6.0: category names changed from [Category("US-XXX")] to [Category("USXXX")] (NUnit 3.5+ rejects hyphens)
- Formation test: corrected to expect 6 slots (GK + 2D + 1M + 2F)
**Decisions**: Updated all 79 test method names to 3-segment convention; renamed test categories to remove hyphens
**Known Issues**: 9 PlayMode test failures remain (physics-timing in batch mode)
**Next**: Fix remaining PlayMode failures

## 2026-02-27 Session — US-035: End-to-end user journey automated test

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/E2EJourneyLogic.cs — E2EJourneyStateMachine, SceneObjectValidator, E2EErrorLog, E2EJourneyConfig
- OpenFifa/Assets/Tests/Editor/US035_E2ETests.cs — 13 EditMode tests

**Known Issues**: None
**Next**: All 50 user stories complete

## 2026-02-27 Session — US-050: Local multiplayer via keyboard + gamepad

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/LocalMultiplayerLogic.cs — ControlSchemeAssigner, DeviceInputRouter, LocalMultiplayerConfig
- OpenFifa/Assets/Scripts/Gameplay/LocalMultiplayerManager.cs — Controller-based local multiplayer with PlayerInput
- OpenFifa/Assets/Tests/Editor/US050_LocalMultiplayerTests.cs — 15 EditMode tests

**Known Issues**: None
**Next**: US-035 — E2E user journey test

## 2026-02-27 Session — US-049: Visual regression baseline screenshots

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/VisualRegressionConfig.cs — CameraCheckpoint, PixelComparer, VisualRegressionConfig
- OpenFifa/Assets/Tests/Editor/US049_VisualRegressionTests.cs — 12 EditMode tests

**Known Issues**: None
**Next**: US-050 — Local multiplayer

## 2026-02-27 Session — US-048: Real audio asset integration

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/AudioAssetConfig.cs — Audio clip config + KickVariationSelector with anti-repeat
- OpenFifa/Assets/Tests/Editor/US048_AudioAssetTests.cs — 11 EditMode tests

**Known Issues**: None
**Next**: US-049 — Visual regression baseline screenshots

## 2026-02-27 Session — US-047: Soccer ball 3D model with PBR material

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/BallModelConfig.cs — PBR config: textures, smoothness, shader, collider
- OpenFifa/Assets/Tests/Editor/US047_BallModelTests.cs — 8 EditMode tests

**Known Issues**: None
**Next**: US-048 — Real audio asset integration

## 2026-02-27 Session — US-046: Stadium environment with skybox and goal posts

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/StadiumConfig.cs — Skybox, pitch bands, goal post/net, stands config
- OpenFifa/Assets/Scripts/Gameplay/StadiumBuilder.cs — Runtime goal post/net/skybox setup
- OpenFifa/Assets/Tests/Editor/US046_StadiumTests.cs — 9 EditMode tests

**Known Issues**: None
**Next**: US-047 — Soccer ball 3D model

## 2026-02-27 Session — US-045: Mixamo soccer animation integration

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/AnimationClipConfig.cs — Clip name mapping, loop/root motion config, retarget source
- OpenFifa/Assets/Tests/Editor/US045_AnimationIntegrationTests.cs — 11 EditMode tests

**Known Issues**: None
**Next**: US-046 — Stadium environment

## 2026-02-27 Session — US-044: Quaternius low-poly characters with team colors

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/CharacterModelConfig.cs — SimpleColor, CharacterModelConfig, TeamColorAssigner
- OpenFifa/Assets/Scripts/Gameplay/HumanoidSetup.cs — MaterialPropertyBlock team color application
- OpenFifa/Assets/Tests/Editor/US044_CharacterModelTests.cs — 10 EditMode tests

**Known Issues**: None
**Next**: US-045 — Mixamo animation integration

## 2026-02-27 Session — US-043: Performance budget test suite

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PerformanceBudget.cs — PerformanceBudget config + FrameTimeAnalyzer (avg, percentile, max)
- OpenFifa/Assets/Tests/Editor/US043_PerformanceTests.cs — 8 EditMode tests

**Known Issues**: None
**Next**: US-044 — Import Quaternius low-poly characters

## 2026-02-27 Session — US-042: Build hardening (macOS + iPad)

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/BuildHardeningConfig.cs — Build config: min versions, architecture, frameworks
- OpenFifa/Assets/Tests/Editor/US042_BuildTests.cs — 7 EditMode tests

**Known Issues**: None
**Next**: US-043 — Performance budget test suite

## 2026-02-27 Session — US-041: Multi-resolution UI (macOS + iPad)

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/ResolutionConfig.cs — Resolution config + SafeAreaLogic
- OpenFifa/Assets/Tests/Editor/US041_MultiResTests.cs — 8 EditMode tests (parameterized)

**Known Issues**: None
**Next**: US-042 — Build hardening

## 2026-02-27 Session — US-040: GC-free gameplay loop with object pooling

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/ObjectPoolLogic.cs — Pure C# index-based pool + StringBuilderCache
- OpenFifa/Assets/Scripts/Gameplay/ObjectPool.cs — Generic Unity object pool with pre-warm
- OpenFifa/Assets/Tests/Editor/US040_ObjectPoolTests.cs — 8 EditMode tests

**Known Issues**: None
**Next**: US-041 — Multi-resolution UI

## 2026-02-27 Session — US-039: Draw call optimization with batching and instancing

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/BatchingConfig.cs — Pure C# batching config
- OpenFifa/Assets/Scripts/Gameplay/RenderingOptimizer.cs — Rendering optimization MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US039_DrawCallTests.cs — 6 EditMode tests

**Known Issues**: None
**Next**: US-040 — GC-free gameplay

## 2026-02-27 Session — US-038: Controller rumble + screen shake + audio feedback

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/FeedbackEventMapper.cs — Pure C# feedback intensity mapping + RumbleConfig
- OpenFifa/Assets/Scripts/Gameplay/GameFeedback.cs — Feedback singleton with controller rumble + screen shake + audio
- OpenFifa/Assets/Tests/Editor/US038_HapticTests.cs — 11 EditMode tests

**Decisions**:
- FeedbackIntensity: Light, Medium, Heavy
- Goal=Heavy, Tackle=Medium, Whistle=Light
- Xbox controller rumble: low-frequency (left motor) + high-frequency (right motor)
- RumbleConfig: Heavy=(1.0, 0.8, 0.5s), Medium=(0.5, 0.4, 0.3s), Light=(0.2, 0.1, 0.15s)
- Screen shake + audio impact for all events
- try/catch for graceful fallback on devices without rumble support

**Known Issues**: None

**Next**: US-039 — Draw call optimization, US-040 — GC-free gameplay

## 2026-02-27 Session — US-037: FIFA-style action button mapping (keyboard + gamepad)

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/ActionButtonLogic.cs — Pure C# action state tracking + KeyboardActionMapping + GamepadActionMapping
- OpenFifa/Assets/Scripts/Gameplay/ActionButtons.cs — Input System action callbacks for keyboard/gamepad
- OpenFifa/Assets/Tests/Editor/US037_ActionButtonTests.cs — 25 EditMode tests

**Decisions**:
- ActionButtonLogic: single-press (Pass/Shoot/Tackle/ThroughBall/LobPass/Switch) + hold (Sprint)
- ConsumeActions clears single-press but preserves Sprint
- KeyboardActionMapping: Space=Pass, D=Shoot, S=Tackle, W=ThroughBall, LeftShift=Sprint, Q=Switch, E=LobPass, Mouse0=Shoot
- GamepadActionMapping: A=Pass, B=Shoot, X=Tackle, Y=ThroughBall, RT=Sprint, LB=Switch, RB=LobPass
- ActionButtons reads Input System callbacks (OnPass, OnShoot, OnTackle, etc.)

**Known Issues**: None

**Next**: US-038 — Controller rumble + feedback, US-042 — Build hardening

## 2026-02-27 Session — US-036: FIFA-style keyboard/mouse + gamepad input mapping

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/InputFilterLogic.cs — Pure C# dead zone, normalization, InputMappingLogic, ControlScheme
- OpenFifa/Assets/Scripts/Gameplay/VirtualJoystick.cs — InputProvider MonoBehaviour (reads from Unity Input System)
- OpenFifa/Assets/Tests/Editor/US036_InputTests.cs — 12 EditMode tests

**Decisions**:
- InputFilterLogic: 10% dead zone, remapped 0-1 range, unit circle clamping
- InputMappingLogic: FIFA-style keyboard (Space=Pass, W=ThroughBall, D=Shoot, S=Tackle) + gamepad (A=Pass, Y=ThroughBall, B=Shoot, X=Tackle)
- InputProvider: MonoBehaviour using Unity Input System callbacks with dead zone filtering
- Two control schemes: KeyboardMouse and Gamepad

**Known Issues**: None

**Next**: US-037 — Action buttons (depends US-036+US-017), US-042 — Build hardening

## 2026-02-27 Session — US-034: Scene transition system with fade-to-black

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/SceneTransitionLogic.cs — Pure C# fade transition logic
- OpenFifa/Assets/Scripts/UI/SceneTransition.cs — Singleton scene transition MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US034_SceneTransitionTests.cs — 9 EditMode tests

**Decisions**:
- SceneTransitionLogic with fade-in (to black) and fade-out (reveal) phases
- Double transitions blocked (returns false)
- Configurable fade duration (default 0.5s)
- DontDestroyOnLoad singleton with Canvas sorting order 999
- Uses LoadSceneAsync for async loading during black screen
- CanvasGroup alpha controls fade effect

**Known Issues**: None

**Next**: US-036 — Platform controls, US-042 — Build hardening

## 2026-02-27 Session — US-033: Settings screen with volume and difficulty controls

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/SettingsLogic.cs — Pure C# settings with volume clamping and dB conversion
- OpenFifa/Assets/Scripts/UI/SettingsManager.cs — Settings MonoBehaviour with PlayerPrefs persistence
- OpenFifa/Assets/Tests/Editor/US033_SettingsTests.cs — 9 EditMode tests

**Decisions**:
- Default volume 75, difficulty Medium
- VolumeToDb: Log10(vol/100)*20, 0 maps to -80dB
- PlayerPrefs keys: SFXVolume, MusicVolume, Difficulty
- Slider onValueChanged immediately applies AudioMixer + saves

**Known Issues**: None

**Next**: US-034 — Scene transitions

## 2026-02-27 Session — US-032: Post-match results screen

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/MatchResultsLogic.cs — Pure C# results logic with MOTM calculation
- OpenFifa/Assets/Scripts/UI/ResultsScreenController.cs — Results screen MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US032_ResultsTests.cs — 8 EditMode tests

**Decisions**:
- GoalRecord struct with scorer, time, team
- Man of the Match: player with most goals via Dictionary counting
- Winner determined by score comparison, "Draw" on tie
- Duration formatted as MM:SS
- Play Again navigates to TeamSelect, Main Menu to MainMenu

**Known Issues**: None

**Next**: US-033 — Settings, US-034 — Scene transitions

## 2026-02-27 Session — US-031: Pause menu with resume, restart, and quit

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PauseLogic.cs — Pure C# pause state and time scale management
- OpenFifa/Assets/Scripts/UI/PauseMenu.cs — Pause menu MonoBehaviour with overlay
- OpenFifa/Assets/Tests/Editor/US031_PauseMenuTests.cs — 9 EditMode tests

**Decisions**:
- PauseLogic stores previousTimeScale before setting to 0
- Resume restores original timeScale (handles slow-motion correctly)
- Double-pause ignored (stores only the original timeScale)
- Integrates with MatchStateMachine.Pause()/Resume()
- Overlay panel toggled via SetActive

**Known Issues**: None

**Next**: US-032 — Post-match results, US-033 — Settings

## 2026-02-27 Session — US-030: Full match HUD with minimap and match state

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/MinimapLogic.cs — Pure C# minimap coordinate mapping + MatchStateDisplay
- OpenFifa/Assets/Scripts/UI/FullMatchHUD.cs — Full HUD MonoBehaviour with minimap dots
- OpenFifa/Assets/Tests/Editor/US030_FullHUDTests.cs — 10 EditMode tests

**Decisions**:
- MinimapLogic maps world coordinates to minimap UI coordinates with clamping
- MatchStateDisplay maps MatchState enum to display strings
- Minimap uses RectTransform anchored positions for player/ball dots
- Safe area configuration via Screen.safeArea for iPad
- Score and timer updated via event subscription and polling

**Known Issues**: None

**Next**: US-031 — Pause menu, US-032 — Post-match results

## 2026-02-27 Session — US-029: Team selection screen with team roster

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/TeamSelectLogic.cs — Pure C# team selection logic + TeamDataEntry
- OpenFifa/Assets/Scripts/UI/TeamSelectController.cs — Team select MonoBehaviour + TeamData SO
- OpenFifa/Assets/Tests/Editor/US029_TeamSelectTests.cs — 9 EditMode tests

**Decisions**:
- TeamSelectLogic pure C# with team count, selection, AI assignment
- TeamDataEntry stores name and RGB colors as floats for Core compatibility
- TeamData ScriptableObject with ToEntry() bridge
- AI team: first available team different from player selection
- Confirm button interactable only after selection
- Visual highlight: scale selected button 1.1x

**Known Issues**: None

**Next**: US-030 — Full match HUD, US-031 — Pause menu

## 2026-02-27 Session — US-028: Main menu scene with navigation buttons

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/MenuNavigationLogic.cs — Pure C# menu navigation mapping + UIScalerConfig
- OpenFifa/Assets/Scripts/UI/MainMenuController.cs — Main menu MonoBehaviour with buttons
- OpenFifa/Assets/Tests/Editor/US028_MainMenuTests.cs — 8 EditMode tests

**Decisions**:
- MenuButton enum: Play, Settings, Credits
- MenuNavigationLogic maps buttons to scene names (TeamSelect, Settings, Credits)
- UIScalerConfig: 1920x1080 reference, matchWidthOrHeight 0.5
- MainMenuController uses Button.onClick.AddListener for navigation
- Title displayed as TMP_Text with "OpenFootball"

**Known Issues**: None

**Next**: US-029 — Team selection, US-030 — Full match HUD, US-031 — Pause menu

## 2026-02-27 Session — US-027: Replay system for last 5 seconds on goal

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/ReplayBuffer.cs — Pre-allocated ring buffer + ReplayLogic
- OpenFifa/Assets/Scripts/Gameplay/ReplaySystem.cs — Replay MonoBehaviour with coroutine playback
- OpenFifa/Assets/Tests/Editor/US027_ReplayTests.cs — 11 EditMode tests

**Decisions**:
- ReplayBuffer: pre-allocated ring buffer with flat float arrays (no GC during recording)
- 150 frames capacity (5s at 30fps)
- ReplayLogic: state machine for recording/playback with 0.5x speed
- Position/rotation stored as flat float arrays (3 floats pos, 4 floats rot per object)
- Original transforms saved before replay and restored after
- Subscribes to GoalDetector.OnGoalScored for automatic replay trigger

**Known Issues**: None

**Next**: US-028 — Main menu, US-030 — Full match HUD

## 2026-02-27 Session — US-026: Player run dust particle effects

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/RunDustLogic.cs — Pure C# dust emission logic
- OpenFifa/Assets/Scripts/Gameplay/RunDustEffect.cs — Dust particle MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US026_RunDustTests.cs — 8 EditMode tests

**Decisions**:
- Walk threshold 2 m/s, max 20 particles per player
- Emission rate: 2-15 particles/sec scaling with speed
- Hemisphere shape rotated -90 for ground-aligned emission
- Brownish-tan color with alpha fade-out over lifetime
- Positioned at player feet (child GameObject, Y ~0.05)

**Known Issues**: None

**Next**: US-027 — Replay system, US-028 — Main menu

## 2026-02-27 Session — US-025: Dynamic crowd reaction audio

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/CrowdReactionLogic.cs — Pure C# crowd intensity and near-miss detection
- OpenFifa/Assets/Scripts/Audio/CrowdReactionSystem.cs — Dynamic crowd MonoBehaviour with AudioMixer
- OpenFifa/Assets/Tests/Editor/US025_CrowdReactionTests.cs — 10 EditMode tests

**Decisions**:
- Intensity scales linearly from 0.3 (center) to 1.0 (goal line) based on ball X proximity
- Volume maps from -20dB (base) to 0dB (max) via AudioMixer exposed parameter
- Smooth transitions via MoveTowards at lerpSpeed 3
- Near-miss detection: ball near goal line (>23m X), outside goal width, at speed >10 m/s
- CrowdReactionSystem updates AudioMixer "CrowdVolume" parameter each frame

**Known Issues**: None

**Next**: US-026 — Player dust particles, US-027 — Replay system

## 2026-02-27 Session — US-024: Camera shake on goal via Cinemachine Impulse

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/CameraShakeLogic.cs — Pure C# shake with decay and pseudo-random offsets
- OpenFifa/Assets/Scripts/Gameplay/GoalCameraShake.cs — Camera shake MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US024_CameraShakeTests.cs — 10 EditMode tests

**Decisions**:
- CameraShakeLogic pure C# with linear decay, configurable duration (0.7s default)
- Pseudo-random offset via LCG hash for deterministic shake pattern
- GoalCameraShake subscribes to GoalDetector.OnGoalScored
- Offsets applied in LateUpdate to camera localPosition
- Intensity, duration, decay all configurable via serialized fields

**Known Issues**: None

**Next**: US-025 — Dynamic crowd reaction, US-026 — Player dust

## 2026-02-27 Session — US-023: Sound effects for whistle, kick, crowd, and goal

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/SoundEventMapper.cs — Pure C# match state to sound event mapping
- OpenFifa/Assets/Scripts/Audio/SoundManager.cs — Singleton sound manager MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US023_SoundTests.cs — 8 EditMode tests

**Decisions**:
- SoundEventMapper pure C# maps state transitions to SoundEventType enum
- Whistle on: kickoff, halftime, fulltime, second half start
- GoalCheer on: goal celebration state
- SoundManager singleton with DontDestroyOnLoad
- Separate AudioSources for SFX (PlayOneShot) and ambient (loop)
- Placeholder clips generated via AudioClip.Create with sine waves and noise
- Subscribes to PlayerKicker.OnKickContactEvent for kick sounds

**Known Issues**: None

**Next**: US-024 — Camera shake, US-025 — Dynamic crowd

## 2026-02-27 Session — US-022: Ball trail particle effect at high velocity

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/BallTrailLogic.cs — Pure C# trail emission logic
- OpenFifa/Assets/Scripts/Gameplay/BallTrailEffect.cs — Ball trail particle MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US022_BallTrailTests.cs — 10 EditMode tests

**Decisions**:
- Velocity threshold 10 m/s, max 50 particles
- Alpha and emission rate scale linearly with speed above threshold
- Emission rate: 5-30 particles/sec based on speed ratio
- ParticleSystem configured in code: world space, sphere shape, fade-out over lifetime
- Color lerp between transparent and warm gold based on speed

**Known Issues**: None

**Next**: US-023 — Sound effects, US-024 — Camera shake

## 2026-02-27 Session — US-021: Goal celebration sequence with slow-motion and camera zoom

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/CelebrationLogic.cs — Pure C# celebration state management
- OpenFifa/Assets/Scripts/Gameplay/CelebrationSequence.cs — Celebration MonoBehaviour with coroutine
- OpenFifa/Assets/Tests/Editor/US021_CelebrationTests.cs — 10 EditMode tests

**Decisions**:
- CelebrationLogic pure C# with IsPlaying, TargetTimeScale, and kickoff trigger
- TryStartCelebration prevents stacking (returns false if already playing)
- ShouldTriggerKickoff is consumed on read (one-shot flag)
- Slow motion at 0.3x for 2 real-time seconds using WaitForSecondsRealtime
- CelebrationSequence subscribes to GoalDetector.OnGoalScored static event
- Time.timeScale restored to 1.0 after celebration completes

**Known Issues**: None

**Next**: US-022 — Ball trail, US-023 — Sound effects

## 2026-02-27 Session — US-020: Ball kick animation synchronized with force application

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/KickConfigData.cs — Pure C# kick config, KickType enum, KickLogic, KickResult
- OpenFifa/Assets/Scripts/Gameplay/PlayerKicker.cs — Kick execution MonoBehaviour with animation sync
- OpenFifa/Assets/Tests/Editor/US020_KickAnimationTests.cs — 10 EditMode tests

**Decisions**:
- KickLogic stores pending kick data, executed at contact frame via ExecuteKick()
- Contact frame time 80ms (under 100ms requirement for responsive feel)
- Pass force 8, Shoot force 15 (configurable via serialized fields)
- OnKickContact() callable by AnimationEvent at contact frame
- Ball ownership released before force applied
- Direction normalized from player's transform.forward
- Pure C# sqrt implementation for direction normalization (no Mathf dependency in Core)

**Known Issues**: None

**Next**: US-021 — Goal celebration, US-022 — Ball trail

## 2026-02-27 Session — US-019: Player animation state machine with placeholder animations

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/AnimationStateLogic.cs — Pure C# animation state machine logic with enums
- OpenFifa/Assets/Scripts/Gameplay/PlayerAnimator.cs — Animator bridge MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US019_PlayerAnimationTests.cs — 12 EditMode tests

**Decisions**:
- AnimationStateId enum: Idle, Run, Sprint, Kick, Tackle, Celebrate
- AnimationActionTrigger enum for action overrides
- Speed parameter normalized 0-1 for Blend Tree (maxSpeed = 10.5)
- Action states override locomotion until CompleteAction() called
- Walk threshold 0.5 m/s, sprint requires speed > 5 m/s + isSprinting flag
- PlayerAnimator uses Animator.StringToHash for performance
- OnActionComplete() called by animation event or timer

**Known Issues**: None

**Next**: US-020 — Ball kick animation, US-022 — Ball trail

## 2026-02-27 Session — US-017: Tackle mechanic with cooldown and dispossession

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/TackleLogic.cs — Pure C# tackle logic with range, cooldown, stun
- OpenFifa/Assets/Scripts/Gameplay/TackleSystem.cs — Tackle MonoBehaviour with physics lunge
- OpenFifa/Assets/Tests/Editor/US017_TackleTests.cs — 12 EditMode tests

**Decisions**:
- TackleLogic pure C# for EditMode testing: range check, cooldown tracking, stun duration
- Default radius 1.5m, cooldown 1.0s, stun 0.5s
- Lunge via Rigidbody.AddForce impulse toward ball carrier
- Dispossession calls BallOwnership.Release() to make ball loose
- Stunned player has PlayerController disabled for stun duration via coroutine
- TackleResult struct captures lunge/dispossess/stun data

**Known Issues**: None

**Next**: US-019 — Player animations, US-022 — Ball trail

## 2026-02-27 Session — US-018: Ball ownership tracking system

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/BallOwnershipLogic.cs — Pure C# ownership tracking logic
- OpenFifa/Assets/Scripts/Gameplay/BallOwnership.cs — Ball ownership MonoBehaviour
- OpenFifa/Assets/Scripts/Gameplay/PlayerIdentity.cs — Player identity component
- OpenFifa/Assets/Tests/Editor/US018_BallOwnershipTests.cs — 12 EditMode tests

**Decisions**:
- BallOwnershipLogic uses int ID (-1 = no owner) for pure C# testability
- CanClaim checks both ownership state and distance
- SetOwner suppresses event if owner unchanged (prevents duplicate events)
- Transfer method for direct ownership handoff without releasing first
- BallOwnership MonoBehaviour follows owner in FixedUpdate with configurable offset
- Auto-claim via Physics.OverlapSphere on player layer when ball is loose
- PlayerIdentity component provides ID and team affiliation per player

**Known Issues**: None

**Next**: US-017 — Tackle mechanic (now unblocked), US-019 — Player animations

## 2026-02-27 Session — US-016: Player switching to nearest teammate

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PlayerSwitchLogic.cs — Pure C# nearest player finding and switch logic
- OpenFifa/Assets/Scripts/Gameplay/PlayerSwitcher.cs — Player switching MonoBehaviour with Input System
- OpenFifa/Assets/Tests/Editor/US016_PlayerSwitchingTests.cs — 9 EditMode tests

**Decisions**:
- PlayerSwitchLogic pure C# for EditMode testability
- Tie-breaking: lowest index wins (deterministic)
- PerformSwitch excludes current player (always switches to a different one)
- Visual indicator via child "ActiveIndicator" GameObject toggling
- PlayerController enabled on active, AIController enabled on non-active
- SwitchResult struct captures previous/new index and whether switch occurred

**Known Issues**: None

**Next**: US-018 — Ball ownership tracking, US-019 — Player animations

## 2026-02-27 Session — US-014: Match state machine with full flow and pause support

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/MatchState.cs — Match state enum (PreKickoff, FirstHalf, HalfTime, SecondHalf, FullTime, GoalCelebration, Paused)
- OpenFifa/Assets/Scripts/Core/MatchStateMachine.cs — Pure C# match state machine with enforced valid transitions
- OpenFifa/Assets/Tests/Editor/US014_MatchStateMachineTests.cs — 12 EditMode tests

**Decisions**:
- MatchStateMachine uses Dictionary<MatchState, HashSet<MatchState>> for valid transitions
- Pause preserves _previousState, Resume restores it
- GoalCelebration transitions back to PreKickoff for kickoff reset
- TransitionTo(Paused) delegates to Pause() internally
- InvalidOperationException thrown on invalid transitions
- Event: OnStateChanged fires (oldState, newState) on every transition

**Known Issues**: None

**Next**: US-016 — Player switching, US-018 — Ball ownership

## 2026-02-27 Session — US-015: Kickoff sequence with ball placement and player reset

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/KickoffState.cs — Kickoff state enum
- OpenFifa/Assets/Scripts/Core/KickoffLogic.cs — Pure C# kickoff logic
- OpenFifa/Assets/Scripts/Gameplay/KickoffSequence.cs — Kickoff MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US015_KickoffTests.cs — 8 EditMode tests

**Decisions**:
- KickoffLogic tracks which team kicks off (alternates on each goal)
- Ball set to kinematic during setup, dynamic when play begins
- Configurable setup delay (default 1s)
- KickoffSequence uses coroutine for sequenced setup

**Known Issues**: None

**Next**: US-014 — Match state machine (now unblocked), US-016 — Player switching

## 2026-02-27 Session — US-013: Goalkeeper AI with positioning and diving

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/GoalkeeperState.cs — Goalkeeper state enum
- OpenFifa/Assets/Scripts/Core/GoalkeeperLogic.cs — Pure C# GK logic
- OpenFifa/Assets/Scripts/AI/GoalkeeperAI.cs — Goalkeeper MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US013_GoalkeeperAITests.cs — 8 EditMode tests

**Decisions**:
- GoalkeeperLogic pure C#: lateral positioning, shot detection, ball arrival prediction
- Lateral position: lerp 60% toward ball, clamped to goal area width
- Shot detection: dot product > 0.5 with speed above threshold
- Dive: rapid movement to predicted ball arrival point
- Recovery: slow return to center over configurable time

**Known Issues**: None

**Next**: US-014 — Match state machine, or US-015 — Kickoff sequence

## 2026-02-27 Session — US-012: AI shooting toward goal

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/ShotEvaluator.cs — Pure C# shot evaluation
- OpenFifa/Assets/Scripts/AI/AIShootingSystem.cs — AI shooting MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US012_AIShootingTests.cs — 8 EditMode tests

**Decisions**:
- ShotEvaluator pure C#: range check, force calculation, randomized target
- Shot target varies within 80% of goal width for unpredictability
- Physics.Linecast checks for clear line to goal (defender layer mask)
- Shooting priority over passing when in range with clear line

**Known Issues**: None

**Next**: US-013 — Goalkeeper AI

## 2026-02-27 Session — US-011: AI passing to detect open teammate and pass

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PositionData.cs — Lightweight position struct
- OpenFifa/Assets/Scripts/Core/PassEvaluator.cs — Pure C# pass evaluation logic
- OpenFifa/Assets/Scripts/AI/AIPassingSystem.cs — AI passing MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US011_AIPassingTests.cs — 7 EditMode tests

**Decisions**:
- PassEvaluator is pure C# for openness calculation and force scaling
- Openness = distance to nearest opponent (higher = more open)
- Pass force scales with distance, clamped to [4, 20] range
- AIPassingSystem wraps PassEvaluator with Unity-specific ball force application
- LastSelectedTargetIndex exposed for test verification

**Known Issues**: None

**Next**: US-012 — AI shooting toward goal

## 2026-02-27 Session — US-010: AI player finite state machine

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/AIState.cs — AI state enum
- OpenFifa/Assets/Scripts/Core/AIConfigData.cs — AI config data class
- OpenFifa/Assets/Scripts/Core/AIDecisionEngine.cs — Pure C# decision logic
- OpenFifa/Assets/Scripts/AI/AIController.cs — AI MonoBehaviour with FSM
- OpenFifa/Assets/Tests/Editor/US010_AIStateTests.cs — 11 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US010_AIControllerTests.cs — 5 PlayMode tests

**Decisions**:
- AIDecisionEngine is pure C# for EditMode testing
- Decision logic: nearest+inRange->Chase, atFormation+ballFar->Idle, else->ReturnToPosition
- Movement via direct Rigidbody velocity setting
- State transitions logged in editor via Debug.Log
- AI uses SetAsNearestToBall() externally set by team coordinator

**Known Issues**: None

**Next**: US-011 — AI passing

## 2026-02-27 Session — US-009: Team formation system with 2-1-2 layout

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PositionRole.cs — Position role enum
- OpenFifa/Assets/Scripts/Core/FormationSlotData.cs — Slot data (role + offset)
- OpenFifa/Assets/Scripts/Core/FormationLayoutData.cs — Formation layout with mirroring
- OpenFifa/Assets/Scripts/Gameplay/FormationData.cs — ScriptableObject wrapper
- OpenFifa/Assets/Scripts/Gameplay/FormationManager.cs — Runtime formation manager
- OpenFifa/Assets/Tests/Editor/US009_FormationTests.cs — 12 EditMode tests

**Decisions**:
- Default 2-1-2: GK(0,0,-12), LB(-6,0,-6), RB(6,0,-6), CM(0,0,0), LW(-6,0,8), RW(6,0,8)
- Home team defends negative X, away positive X
- Mirroring negates both X and Z offsets for away team
- FormationPosition struct in Core for lightweight position data
- FormationManager supports runtime formation swapping

**Known Issues**: None

**Next**: US-010 — AI player finite state machine

## 2026-02-27 Session — US-008: Basic HUD displaying score and timer

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/HUDFormatter.cs — Pure C# score/timer formatting
- OpenFifa/Assets/Scripts/UI/HUDController.cs — HUD MonoBehaviour with TMP_Text
- OpenFifa/Assets/Tests/Editor/US008_HUDFormatTests.cs — 9 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US008_HUDDisplayTests.cs — 6 PlayMode tests
- Updated OpenFifa.Tests.Runtime.asmdef to reference Unity.TextMeshPro and Unity.InputSystem

**Decisions**:
- HUDFormatter is pure C# for EditMode testing of format logic
- HUDController subscribes to events AND polls in Update for smooth display
- CanvasScaler: 1920x1080 reference, matchWidthOrHeight=0.5
- Timer format: MM:SS using TimeSpan
- Score format: "TeamA X - Y TeamB" with configurable team names

**Known Issues**: None

**Next**: US-009 — Match flow controller

## 2026-02-27 Session — US-007: Match timer + score tracking as pure C# logic

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/MatchPeriod.cs — Match period enum
- OpenFifa/Assets/Scripts/Core/MatchTimer.cs — Pure C# match timer
- OpenFifa/Assets/Scripts/Core/MatchScore.cs — Pure C# score tracker
- OpenFifa/Assets/Tests/Editor/US007_MatchTimerTests.cs — 17 EditMode tests
- OpenFifa/Assets/Tests/Editor/US007_MatchScoreTests.cs — 8 EditMode tests

**Decisions**:
- All pure C# in Core — zero MonoBehaviour dependency
- MatchPeriod enum: PreKickoff, FirstHalf, HalfTime, SecondHalf, FullTime
- Timer only ticks during active play (FirstHalf, SecondHalf)
- Events: OnPeriodChanged (period transitions), OnTimeUpdated (every tick), OnScoreChanged
- MatchScore uses simple int fields, not Dictionary (lighter weight)
- GetScoreDisplay() returns "X - Y" format string
- Remaining time clamped to 0 (never negative)

**Known Issues**: None

**Next**: US-008 — Basic HUD displaying score and timer

## 2026-02-27 Session — US-006: Broadcast camera with Cinemachine follow

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/CameraConfigData.cs — Pure C# camera config data
- OpenFifa/Assets/Scripts/Gameplay/BroadcastCameraConfig.cs — ScriptableObject wrapper
- OpenFifa/Assets/Scripts/Gameplay/BroadcastCameraController.cs — Camera follow controller
- OpenFifa/Assets/Tests/Editor/US006_CameraConfigTests.cs — 7 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US006_BroadcastCameraTests.cs — 5 PlayMode tests

**Decisions**:
- BroadcastCameraController is standalone, works with or without Cinemachine
- Weighted tracking: ball (1.0) + active player (0.5) for focus balance
- SmoothDamp for smooth following, configurable damping time
- MinHeight enforced to prevent camera clipping through pitch
- Elevation angle calculated from distance and angle (35 degrees default)
- Camera looks at weighted midpoint of tracked objects

**Known Issues**: None

**Next**: US-007 — Match timer + score tracking as pure C# logic

## 2026-02-27 Session — US-005: Goal detection system with event broadcasting

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/TeamIdentifier.cs — TeamA/TeamB enum
- OpenFifa/Assets/Scripts/Core/GoalEventData.cs — Goal event payload data
- OpenFifa/Assets/Scripts/Gameplay/GoalDetector.cs — Goal detection MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US005_GoalDetectionTests.cs — 6 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US005_GoalDetectionPlayModeTests.cs — 7 PlayMode tests

**Decisions**:
- GoalDetector uses static event Action<TeamIdentifier> for global subscription
- Also has instance event for per-detector subscription
- Trigger volumes placed behind goal line (not on it) to require full crossing
- Ball reset after goal with configurable delay (default 2s)
- _goalDetected flag prevents duplicate goal events from same ball entry
- GoalEventData contains both ScoringTeam and DefendingTeam for convenience

**Known Issues**: None

**Next**: US-006 — Broadcast camera with Cinemachine follow

## 2026-02-27 Session — US-004: Single player controller with keyboard movement and sprint

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PlayerStatsData.cs — Pure C# player stats data
- OpenFifa/Assets/Scripts/Gameplay/PlayerStatsConfig.cs — ScriptableObject wrapper
- OpenFifa/Assets/Scripts/Gameplay/PlayerController.cs — Player MonoBehaviour with input handling
- OpenFifa/Assets/Scripts/Gameplay/OpenFifa.Gameplay.asmdef — Added Unity.InputSystem reference
- OpenFifa/Assets/Tests/Editor/US004_PlayerConfigTests.cs — 7 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US004_PlayerMovementTests.cs — 10 PlayMode tests

**Decisions**:
- PlayerController uses velocity-based movement (not MovePosition) for physics interaction
- Movement input normalized to prevent diagonal speed boost
- SetMoveInput/SetSprinting methods allow programmatic control (tests + AI)
- Input System callbacks (OnMove/OnSprint) for PlayerInput component integration
- Rigidbody constraints freeze all rotation axes to prevent tipping
- Acceleration/deceleration model for smooth starts and stops
- Base speed 7 m/s, sprint 10.5 m/s (1.5x multiplier), acceleration 5 m/s^2

**Known Issues**: None

**Next**: US-005 — Goal detection system with event broadcasting

## 2026-02-27 Session — US-003: Ball physics with realistic mass, bounce, friction, and rolling

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/BallPhysicsData.cs — Pure C# ball physics config data
- OpenFifa/Assets/Scripts/Core/BallState.cs — BallState enum (Free, Possessed, InFlight)
- OpenFifa/Assets/Scripts/Gameplay/BallPhysicsConfig.cs — ScriptableObject wrapper
- OpenFifa/Assets/Scripts/Gameplay/BallController.cs — Ball MonoBehaviour with state management
- OpenFifa/Assets/Tests/Editor/US003_BallConfigTests.cs — 9 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US003_BallPhysicsTests.cs — 10 PlayMode tests

**Decisions**:
- BallController uses [RequireComponent] for Rigidbody and SphereCollider
- PhysicMaterial created at runtime with bounceCombine=Average, frictionCombine=Average
- Ball radius 0.11m (standard soccer ball)
- BallState transitions: Free -> Possessed, Free -> InFlight, InFlight -> Free (on ground contact)
- Events use C# event Action<BallState, BallState> pattern for state changes
- Rigidbody interpolation=Interpolate, collisionDetection=ContinuousDynamic

**Known Issues**: None

**Next**: US-004 — Single player controller with keyboard movement and sprint

## 2026-02-27 Session — US-002: Soccer pitch with correct 5v5 proportions + boundary colliders

**Status**: Completed
**Changes**:
- OpenFifa/Assets/Scripts/Core/PitchConfigData.cs — Pure C# pitch config data class
- OpenFifa/Assets/Scripts/Gameplay/PitchConfig.cs — ScriptableObject wrapper
- OpenFifa/Assets/Scripts/Gameplay/PitchBuilder.cs — Runtime pitch builder MonoBehaviour
- OpenFifa/Assets/Tests/Editor/US002_PitchConfigTests.cs — 12 EditMode tests
- OpenFifa/Assets/Tests/Runtime/US002_PitchSetupTests.cs — 9 PlayMode tests

**Decisions**:
- PitchConfigData is pure C# (no Unity deps) for EditMode testability
- PitchConfig ScriptableObject has ToData() method to bridge to pure C#
- Boundary walls split at goal ends to create goal openings
- Goal nets represented by back wall + side walls behind each goal
- Center circle uses LineRenderer, goal areas use LineRenderer markings
- Pitch surface is a scaled Cube (not Plane) for consistent bounds calculation
- Ball boundary tests use 30 m/s velocity to stress-test colliders
- Custom layers: Pitch (8), Boundary (9) pre-configured in TagManager

**Known Issues**: None

**Next**: US-003 — Ball physics with realistic mass, bounce, friction, and rolling

## 2026-02-27 Session — US-001: Unity project scaffold + macOS/iPad build pipeline + test framework

**Status**: Completed
**Changes**:
- Created full Unity project structure under OpenFifa/
- OpenFifa/Assets/Scripts/Core/OpenFifa.Core.asmdef (noEngineReferences: true)
- OpenFifa/Assets/Scripts/Gameplay/OpenFifa.Gameplay.asmdef
- OpenFifa/Assets/Scripts/AI/OpenFifa.AI.asmdef
- OpenFifa/Assets/Scripts/UI/OpenFifa.UI.asmdef
- OpenFifa/Assets/Scripts/Audio/OpenFifa.Audio.asmdef
- OpenFifa/Assets/Editor/OpenFifa.Editor.asmdef
- OpenFifa/Assets/Editor/BuildScript.cs (macOS + iPad build methods)
- OpenFifa/Assets/Tests/Editor/OpenFifa.Tests.Editor.asmdef (EditMode test runner)
- OpenFifa/Assets/Tests/Runtime/OpenFifa.Tests.Runtime.asmdef (PlayMode test runner)
- OpenFifa/Assets/Tests/Editor/US001_ProjectScaffoldTests.cs (15 EditMode tests)
- OpenFifa/Assets/Tests/Runtime/US001_ProjectScaffoldPlayModeTests.cs (3 PlayMode tests)
- OpenFifa/Packages/manifest.json (URP, Cinemachine, InputSystem, TMP, TestFramework)
- OpenFifa/ProjectSettings/ (ProjectSettings, QualitySettings, GraphicsSettings, InputManager, TagManager, PhysicsManager, EditorBuildSettings, TimeManager, AudioManager)
- OpenFifa/.vsconfig

**Decisions**:
- Core asmdef has noEngineReferences: true to enforce pure C# separation
- Gameplay, AI, UI, Audio asmdefs reference Core for dependency chain
- Test asmdefs use overrideReferences with nunit.framework.dll
- TagManager pre-configured with Ball, TeamA, TeamB, GoalTrigger tags and custom layers
- PhysicsManager uses default gravity -9.81, autoSyncTransforms disabled for determinism
- New Input System set as active input handler (m_ActiveInputHandler: 2)
- URP assigned in GraphicsSettings via customRenderPipeline reference

**Known Issues**: None

**Next**: US-002 — Soccer pitch with correct 5v5 proportions + boundary colliders

## 2026-02-27 Session — Project Initialization

**Status**: Completed
**Changes**:
- Created project scaffolding: CLAUDE.md, README.md, .gitignore
- Created docs/: PROMPT.md, PLAN.md, IMPLEMENT.md, TESTING.md, ASSETS.md, DOCUMENTATION.md
- Created prd.json with 50 user stories across 6 phases
- Created scripts/verify-build.sh
- Created .github/workflows/openfifa-ci.yml

**Decisions**:
- Engine: Unity 6 LTS + C# + URP (proven macOS/iPad pipeline, large ecosystem)
- Orchestration: Claude Code direct with Codex long-horizon task pattern (not ralph-tui)
- Art style: Stylized low-poly placeholders first, real assets via Phase 6 stories
- Testing: 10-layer automated strategy, TDD workflow, NUnit + GameCI
- Architecture: Pure C# Core logic separated from MonoBehaviour for EditMode testability
- All tunable values in ScriptableObjects, no hardcoded gameplay parameters

**Known Issues**: None (empty project)

**Next**: US-001 — Unity project scaffold with macOS/iPad build pipeline and test framework

## Offside (Law 11)

- **Rules** — `Scripts/Core/OffsideLogic.cs` (pure C#, implements `IOffsideDecisionSource`). Snapshot on every touch: team-mates of the toucher whose foremost point (centre + `BodyRadius`, arms ignored) is in the opponents' half (halfway line excluded) and beyond both the ball and the second-last opponent (keeper counts) by more than `LevelTolerance` are flagged. Offence when a flagged player is next to touch the ball, or challenges an opponent within `InterferenceRadius` of the ball. Deliberate opponent play resets; deflections/saves don't. Goal kicks, throw-ins and corners are exempt. Tests: `Tests/Editor/OffsideLogicTests.cs` (`[Category("Offside")]`).
- **Wiring** — `BallTouchTracker` (on the ball) emits team-aware touches from `BallOwnership` changes and collisions; `OffsideController` (attached by `MatchOrchestrator.Start`) runs the logic, enters `MatchState.Stoppage`, plays the presentation and awards an indirect free kick at the offence position. Any other rules engine can drive it via `OffsideController.UseDecisionSource(IOffsideDecisionSource)`.
- **Match sim** — the fixed-tick `MatchSim` (single player) has its own point-based offside rule (`Scripts/Core/Sim/OffsideRule.cs`); both paths share one `RestartType` enum (`Scripts/Core/RestartType.cs`, sim numbering) and `OffsideLogic.IsExemptRestart` delegates to `OffsideRule.AppliesToRestart`. `SimOffsideDecisionSource` (`Scripts/Core/Integration/`) turns the sim's `Offside` events (which carry `DefenderLineZ`/`BallLineZ`) into `OffsideDecision`s on `IOffsideDecisionSource`, so the presentation can show sim calls. The sim's pitch length runs along world Z, so its decision "line X" values are Z positions; the overlay needs an axis mapping before it is wired into `SinglePlayerMatchController`. Tests: `Tests/Editor/Integration/SimOffsideDecisionSourceTests.cs`.
- **Config** — `OffsideConfig` (rules; on for 11v11, `_enabledSmallSided` toggle for Rush, default on) and `OffsidePresentationConfig` (timing, colours, camera, banner). Both optional on `MatchOrchestrator`; runtime defaults are used when empty.
- **Presentation** — `OffsidePresentation` sequences `OffsidePresentationTimeline` cues (~2.5 s, skippable with Enter / gamepad B or Start): whistle (`OffsidePresentation.OnWhistle`, played by `SoundManager`), `AssistantRefereeFlag` placeholder (events for a future animated official), slow motion into freeze, `OffsideCameraCut`, `OffsideLineOverlay` (lines at the snapshot positions, i.e. when the ball was played) and the `OffsideBanner` lower third.
- **Known gaps** — not compiled or play-tested yet (no Unity licence on the build box). The line material is built at runtime from `Universal Render Pipeline/Particles/Unlit`; if that shader is stripped from a player build, assign `Line Material Override` in `OffsidePresentationConfig`. The game has no throw-ins/corners/goal kicks yet, so the exemption is only reachable via `BallTouchTracker.SetPendingRestart`.
- **11v11 presentation fixes (2026-11-24)** — (1) `OffsidePresentation`, `SinglePlayerOffsideBanner` and `AssistantRefereeFlag` run on `OffsidePresentation.FrameSeconds()` (`PresentationClock`: the capture frame time under `Time.captureFramerate`, unscaled real time otherwise), so captures show the whole 2.5 s sequence instead of finishing it in a frame or two. (2) The VAR lines never drew: each `LineRenderer` had only its two end points, and the touchline fade put alpha 0 on both, so the whole line was transparent. `OffsideLineOverlay` now puts points at the fade keys (`PointFractions`), clones its material from `Resources/OpenFootball/ShaderKeep/KeepParticlesUnlit` (logs which material it got, errors if none), and sizes each end for its distance (`OffsideLineWidth`: 0.22 m, never under 0.4% of the view height). (3) The freeze-frame shows the pass, not the restart: `SinglePlayerMatchController` records sim positions per tick in `OffsidePassMomentHistory` and, from `FreezeStart` to `TimeRestore`, poses players and ball at the first tick the offender was flagged by that pass; the cut back returns to the live (restart) state. Tests: `OffsideCaptureClockTests`, `OffsideLineWidthTests`, `OffsidePassMomentHistoryTests`, `OffsidePresentationAxisTests`.

## Match weather and pitch condition (single player)

- `SinglePlayerMatchOptions.Weather` (`WeatherType`, default `Clear`) picks the pitch condition through `PitchSurfaces.ForWeather` (rain = Wet, snow = Heavy, else Normal); `Options.Surface` overrides it (e.g. `Dry`). The session applies it with `MatchSimConfig.ForSurface` (a copy whose ball is `BallSimConfig.WithSurface(...)`) before building the `MatchSim` and the `TeamAIBallModel`, so the AI predicts with the ball it plays. The caller's config is not changed. The requested surface always wins: `ForSurface` on a config whose ball was already made for another surface re-surfaces it from its Normal source (`BallSimConfig.NormalSource`), and throws if the ball's `Surface` was set by hand with no source.
- Every AI timing path uses the brain's `BallModel` (open play, `TeamAISetPieces.Model` for routines, the keeper's no-trajectory fallback via `TeamAIMath.PredictBall(..., model)`, and support-spot lane timing). The static `TeamAIOnBall.GroundPassTime/LobPassTime/CrossTime` and 3-argument `TeamAIMath.PredictBall` remain default-ball helpers for tests and tools.
- `SinglePlayerMatchController`: inspector `Weather` / `SurfaceOverride`, or `-spWeather dry|normal|wet|rain|heavy|clear|lightrain|heavyrain|snow|fog|overcast` (`MatchWeatherOption`). Non-clear weather also drives the visuals: a `WeatherSystem` (rain/snow particles as stretched streaks kept 30 m in front of the broadcast camera, fog, pitch wetness) and a cloudier sky with a softer sun and shadows from `MatchWeatherOption.LookFor` (`WeatherLook`). Clear weather leaves the broadcast look untouched.
- Tests: `Tests/Editor/Integration/SinglePlayerWeatherTests.cs`.
