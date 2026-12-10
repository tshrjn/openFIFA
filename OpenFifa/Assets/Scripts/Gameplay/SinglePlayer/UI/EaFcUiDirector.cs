using System;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    public enum EaFcScreenState
    {
        MainMenu = 0,
        SquadTactics = 1,
        Settings = 2,
        InMatch = 3,
        Pause = 4,
        HalfTime = 5,
        FullTime = 6,
        Replay = 7,
    }

    public enum EaFcCameraPreset
    {
        BroadcastTele = 0,
        EaTele = 1,
        CoOpWide = 2,
        Dynamic = 3,
        EndToEnd = 4,
    }

    public enum EaFcTimeOfDay
    {
        Daylight = 0,
        Dusk = 1,
        Night = 2,
    }

    public enum EaFcRadarMode
    {
        Mode2D = 0,
        Minimal = 1,
        Off = 2,
    }

    public struct EaFcAudioSettings
    {
        public float Master;
        public float Commentary;
        public float Sfx;
        public float Crowd;
        public float MenuMusic;

        public static EaFcAudioSettings Default => new EaFcAudioSettings
        {
            Master = 1.0f,
            Commentary = 0.9f,
            Sfx = 0.85f,
            Crowd = 0.8f,
            MenuMusic = 0.65f,
        };
    }

    /// <summary>
    /// Decoupled replay control bridge wired in Phase 2.5 to MatchReplayDirector (zero direct dependency).
    /// </summary>
    public sealed class EaFcInstantReplayBridge
    {
        public Func<bool> IsAvailable;
        public Func<bool> IsActive;
        public Func<bool> IsPaused;
        public Func<float> GetPlaybackSpeed;
        public Func<float> GetNormalizedTime;
        public Func<string> GetAngleName;
        public Action StartReplay;
        public Action StopReplay;
        public Action TogglePlayPause;
        public Action CycleSpeed;
        public Action CycleAngle;
        public Action<float> SeekNormalized;
    }

    /// <summary>
    /// Persistent EA FC user settings backed by PlayerPrefs (respecting CLI overrides at launch).
    /// </summary>
    public sealed class EaFcUserSettings
    {
        private const string PrefHalf = "eafc.match.halfMinutes";
        private const string PrefWeather = "eafc.match.weather";
        private const string PrefTod = "eafc.match.timeOfDay";
        private const string PrefSurfAuto = "eafc.match.surfaceAuto";
        private const string PrefSurf = "eafc.match.surface";
        private const string PrefCam = "eafc.visual.cameraPreset";
        private const string PrefQual = "eafc.visual.qualityTier";
        private const string PrefRadar = "eafc.visual.radarMode";
        private const string PrefSubs = "eafc.visual.subtitles";
        private const string PrefPreset = "eafc.controls.preset";
        private const string PrefTimed = "eafc.controls.timedFinishing";
        private const string PrefPassAssist = "eafc.controls.passAssist";
        private const string PrefShotAssist = "eafc.controls.shotAssist";
        private const string PrefAutoSprint = "eafc.controls.autoSprintTouch";
        private const string PrefLeftHanded = "eafc.controls.leftHandedTouch";

        public const string PrefAudioMaster = "audio.master";
        public const string PrefAudioCommentary = "audio.commentary";
        public const string PrefAudioSfx = "audio.sfx";
        public const string PrefAudioCrowd = "audio.crowd";
        public const string PrefAudioMenuMusic = "audio.menuMusic";

        public int HalfLengthMinutes = 6;
        public WeatherType Weather = WeatherType.Clear;
        public EaFcTimeOfDay TimeOfDay = EaFcTimeOfDay.Daylight;
        public bool SurfaceAuto = true;
        public PitchSurface SurfaceOverride = PitchSurface.Normal;

        public EaFcCameraPreset CameraPreset = EaFcCameraPreset.BroadcastTele;
        public RenderQualityTier QualityTier = RenderQualityTier.High;
        public EaFcRadarMode RadarMode = EaFcRadarMode.Mode2D;
        public bool SubtitlesEnabled = true;

        public int ControlPresetIndex; // 0 = Classic, 1 = Alternate
        public bool TimedFinishingEnabled = true;
        public float PassAssistOverride = -1f; // < 0 means use difficulty default
        public float ShotAssistOverride = -1f;
        public bool AutoSprintTouch;
        public bool LeftHandedTouch;

        public EaFcAudioSettings Audio = EaFcAudioSettings.Default;

        public void Load(SinglePlayerMatchController c, bool cliHalf, bool cliWeather, bool cliQuality)
        {
            HalfLengthMinutes = cliHalf ? Mathf.Max(1, Mathf.RoundToInt(c.HalfSeconds / 60f))
                : PlayerPrefs.GetInt(PrefHalf, Mathf.Max(1, Mathf.RoundToInt(c.HalfSeconds / 60f)));
            if (!cliHalf) c.HalfSeconds = HalfLengthMinutes * 60f;

            Weather = cliWeather ? c.Weather : (WeatherType)Mathf.Clamp(PlayerPrefs.GetInt(PrefWeather, (int)c.Weather), 0, 5);
            if (!cliWeather) c.Weather = Weather;

            TimeOfDay = (EaFcTimeOfDay)Mathf.Clamp(PlayerPrefs.GetInt(PrefTod, 0), 0, 2);
            SurfaceAuto = PlayerPrefs.GetInt(PrefSurfAuto, 1) != 0;
            SurfaceOverride = (PitchSurface)Mathf.Clamp(PlayerPrefs.GetInt(PrefSurf, (int)c.SurfaceOverride), 0, 3);
            if (!cliWeather && !SurfaceAuto) c.SurfaceOverride = SurfaceOverride;

            CameraPreset = (EaFcCameraPreset)Mathf.Clamp(PlayerPrefs.GetInt(PrefCam, 0), 0, 4);
            var defaultTier = Application.isMobilePlatform ? RenderQualityTier.Mobile : RenderQualityTier.High;
            QualityTier = cliQuality ? BroadcastLighting.Quality.Tier
                : (RenderQualityTier)Mathf.Clamp(PlayerPrefs.GetInt(PrefQual, (int)defaultTier), 0, 1);
            RadarMode = (EaFcRadarMode)Mathf.Clamp(PlayerPrefs.GetInt(PrefRadar, 0), 0, 2);
            SubtitlesEnabled = PlayerPrefs.GetInt(PrefSubs, 1) != 0;

            ControlPresetIndex = Mathf.Clamp(PlayerPrefs.GetInt(PrefPreset, 0), 0, 1);
            TimedFinishingEnabled = PlayerPrefs.GetInt(PrefTimed, 1) != 0;
            PassAssistOverride = PlayerPrefs.GetFloat(PrefPassAssist, -1f);
            ShotAssistOverride = PlayerPrefs.GetFloat(PrefShotAssist, -1f);
            AutoSprintTouch = PlayerPrefs.GetInt(PrefAutoSprint, 0) != 0;
            LeftHandedTouch = PlayerPrefs.GetInt(PrefLeftHanded, 0) != 0;

            Audio = new EaFcAudioSettings
            {
                Master = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefAudioMaster, 1.0f)),
                Commentary = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefAudioCommentary, 0.9f)),
                Sfx = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefAudioSfx, 0.85f)),
                Crowd = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefAudioCrowd, 0.8f)),
                MenuMusic = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefAudioMenuMusic, 0.65f)),
            };
        }

        public void SaveToPrefs()
        {
            PlayerPrefs.SetInt(PrefHalf, HalfLengthMinutes);
            PlayerPrefs.SetInt(PrefWeather, (int)Weather);
            PlayerPrefs.SetInt(PrefTod, (int)TimeOfDay);
            PlayerPrefs.SetInt(PrefSurfAuto, SurfaceAuto ? 1 : 0);
            PlayerPrefs.SetInt(PrefSurf, (int)SurfaceOverride);

            PlayerPrefs.SetInt(PrefCam, (int)CameraPreset);
            PlayerPrefs.SetInt(PrefQual, (int)QualityTier);
            PlayerPrefs.SetInt(PrefRadar, (int)RadarMode);
            PlayerPrefs.SetInt(PrefSubs, SubtitlesEnabled ? 1 : 0);

            PlayerPrefs.SetInt(PrefPreset, ControlPresetIndex);
            PlayerPrefs.SetInt(PrefTimed, TimedFinishingEnabled ? 1 : 0);
            PlayerPrefs.SetFloat(PrefPassAssist, PassAssistOverride);
            PlayerPrefs.SetFloat(PrefShotAssist, ShotAssistOverride);
            PlayerPrefs.SetInt(PrefAutoSprint, AutoSprintTouch ? 1 : 0);
            PlayerPrefs.SetInt(PrefLeftHanded, LeftHandedTouch ? 1 : 0);

            PlayerPrefs.SetFloat(PrefAudioMaster, Audio.Master);
            PlayerPrefs.SetFloat(PrefAudioCommentary, Audio.Commentary);
            PlayerPrefs.SetFloat(PrefAudioSfx, Audio.Sfx);
            PlayerPrefs.SetFloat(PrefAudioCrowd, Audio.Crowd);
            PlayerPrefs.SetFloat(PrefAudioMenuMusic, Audio.MenuMusic);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// Root EA FC 27 UI manager attached to SinglePlayerMatchController's GameObject.
    /// Orchestrates MainMenu, SquadTactics, Settings, InMatch, Pause, HalfTime, FullTime, and Replay screens,
    /// manages interactive/overlay canvases under transform, and exposes clean events/bridges for Phase 2.5.
    /// </summary>
    [RequireComponent(typeof(SinglePlayerMatchController))]
    [DefaultExecutionOrder(190)]
    public sealed class EaFcUiDirector : MonoBehaviour
    {
        // Decoupled events wired in Phase 2.5
        public event Action<string> OnUiSound;
        public event Action<EaFcAudioSettings> OnAudioSettingsChanged;
        public event Action<EaFcCameraPreset> OnCameraPresetChanged;
        public event Action<EaFcTimeOfDay> OnTimeOfDayChanged;
        public event Action<WeatherType> OnWeatherChanged;
        public event Action<string, string> OnKitSlotsChanged;
        public event Action<RenderQualityTier> OnQualityTierChanged;
        public event Action<TeamAIFormation, TeamAITactics> OnPreMatchTacticsChanged;
        public event Action OnInstantReplayRequested;

        public EaFcInstantReplayBridge InstantReplayBridge { get; set; }

        public SinglePlayerMatchController Controller { get; private set; }
        public EaFcUserSettings Settings { get; } = new EaFcUserSettings();
        public EaFcScreenState State { get; private set; } = EaFcScreenState.MainMenu;

        public Canvas InteractiveCanvas { get; private set; }
        public Canvas OverlayCanvas { get; private set; }
        public SafeAreaRoot InteractiveSafeArea { get; private set; }
        public SafeAreaRoot OverlaySafeArea { get; private set; }

        public string HomeKitSlot { get; private set; }
        public string AwayKitSlot { get; private set; }

        public RosterTeamSheet PreMatchSheet { get; private set; }
        public TeamAITactics PreMatchTactics { get; } = new TeamAITactics();

        public EaFcMainMenuScreen MainMenu { get; private set; }
        public EaFcSquadTacticsScreen SquadTactics { get; private set; }
        public EaFcSettingsScreen SettingsScreen { get; private set; }
        public EaFcMatchFlowScreens MatchFlow { get; private set; }
        public EaFcBroadcastOverlays Overlays { get; private set; }

        private SinglePlayerHud _hud;
        private Behaviour _localMulti;
        private SinglePlayerMatchSession _configuredSession;
        private RosterClub _sheetClub;
        private bool _captureRun, _autoStartArg, _uiShowcase;
        private bool _built;
        private bool _returnToHalfTime;
        private bool _subOpenedFromPause;
        private bool _preMatchSheetModified;

        private void Awake()
        {
            Controller = GetComponent<SinglePlayerMatchController>();
            _hud = GetComponent<SinglePlayerHud>();
            _localMulti = GetComponent("LocalMultiplayerMatch") as Behaviour;

            bool cliHalf = false, cliWeather = false, cliQuality = false;
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "-spCapture") _captureRun = true;
                else if (a == "-spAutoStart") _autoStartArg = true;
                else if (a == "-spUiShowcase") _uiShowcase = true;
                else if (a == "-spHalf") cliHalf = true;
                else if (a == "-spWeather") cliWeather = true;
                else if (a == RenderQualityTiers.Argument) cliQuality = true;
            }

            Settings.Load(Controller, cliHalf, cliWeather, cliQuality);
            EaFcTheme.UiSoundHandler = EmitUiSound;
            EaFcTheme.EnsureEventSystem();
        }

        private void Start()
        {
            EnsureBuilt();
            RefreshPreMatchSheet(forceReset: true);

            if (!Controller.Started)
            {
                bool lmActive = IsLocalMultiplayerSideSelect();
                if (lmActive)
                {
                    InteractiveCanvas.enabled = false;
                    SetScreen(EaFcScreenState.MainMenu);
                }
                else
                {
                    InteractiveCanvas.enabled = true;
                    SetScreen(EaFcScreenState.MainMenu);
                }
            }
            else
            {
                ConfigureStartedSession(Controller.Session);
                SetScreen(EaFcScreenState.InMatch);
            }

            ApplyAudioSettings();
            if (!_captureRun && Settings.CameraPreset != EaFcCameraPreset.BroadcastTele)
                ApplyCameraPreset(Settings.CameraPreset);
        }

        private void OnDestroy()
        {
            if (EaFcTheme.UiSoundHandler != null && ReferenceEquals(EaFcTheme.UiSoundHandler.Target, this))
                EaFcTheme.UiSoundHandler = null;
            MainMenu?.Dispose();
            MatchFlow?.Dispose();
            Overlays?.Dispose();
            if (InteractiveCanvas != null) Destroy(InteractiveCanvas.gameObject);
            if (OverlayCanvas != null) Destroy(OverlayCanvas.gameObject);
        }

        private void EnsureBuilt()
        {
            if (_built) return;
            _built = true;

            EaFcTheme.EnsureEventSystem();

            InteractiveCanvas = EaFcTheme.CreateOverlayCanvas(transform, "EA FC UI Canvas", 30, true, out var iSafe);
            InteractiveSafeArea = iSafe;

            OverlayCanvas = EaFcTheme.CreateOverlayCanvas(transform, "EA FC Broadcast Overlays", 15, false, out var oSafe);
            OverlaySafeArea = oSafe;

            MainMenu = new EaFcMainMenuScreen(this, InteractiveSafeArea.Root);
            SquadTactics = new EaFcSquadTacticsScreen(this, InteractiveSafeArea.Root);
            SettingsScreen = new EaFcSettingsScreen(this, InteractiveSafeArea.Root);
            MatchFlow = new EaFcMatchFlowScreens(this, InteractiveSafeArea.Root);
            Overlays = new EaFcBroadcastOverlays(Controller, OverlaySafeArea.Root);

            ExternalDisplayManager.Instance?.RequestRoute();
        }

        private void Update()
        {
            if (!_built) EnsureBuilt();

            // Mirror SinglePlayerHud.enabled so SinglePlayerCapture.KitCloseUps / LooksRun hide all HUD/UI canvases cleanly.
            bool hudEnabled = _hud == null || _hud.enabled;
            bool lmSideSelect = !Controller.Started && IsLocalMultiplayerSideSelect();

            if (!hudEnabled)
            {
                if (InteractiveCanvas.enabled) InteractiveCanvas.enabled = false;
                if (OverlayCanvas.enabled) OverlayCanvas.enabled = false;
                return;
            }
            if (!OverlayCanvas.enabled) OverlayCanvas.enabled = true;
            if (lmSideSelect)
            {
                if (InteractiveCanvas.enabled) InteractiveCanvas.enabled = false;
                return;
            }
            if (!InteractiveCanvas.enabled) InteractiveCanvas.enabled = true;

            // Process active screen shortcuts before syncing pause transitions so Esc in sub-screens returns cleanly to Pause.
            switch (State)
            {
                case EaFcScreenState.MainMenu:
                    MainMenu.Refresh();
                    MainMenu.UpdateShortcuts();
                    break;
                case EaFcScreenState.SquadTactics:
                    SquadTactics.UpdateShortcuts();
                    break;
                case EaFcScreenState.Settings:
                    SettingsScreen.UpdateShortcuts();
                    break;
                case EaFcScreenState.Pause:
                case EaFcScreenState.HalfTime:
                case EaFcScreenState.FullTime:
                case EaFcScreenState.Replay:
                    MatchFlow.UpdateShortcuts(State);
                    break;
            }

            // Re-assert pause if SinglePlayerMatchController toggled it off while inside a Pause sub-screen.
            var s = Controller.Session;
            if (s != null && _subOpenedFromPause && !_returnToHalfTime
                && (State == EaFcScreenState.SquadTactics || State == EaFcScreenState.Settings)
                && !s.Paused && !s.IsFinished)
            {
                s.Pause();
            }

            SyncStateWithMatch();

            if (s != null)
            {
                if (!ReferenceEquals(_configuredSession, s))
                    ConfigureStartedSession(s);

                ApplyControlsToSession();

                // Handle D-Pad quick substitution request
                if (s.PendingQuickSubRequest && s.Sim.Phase != SimMatchPhase.FullTime)
                {
                    s.ClearQuickSubRequest();
                    if (!s.Paused) s.Pause();
                    SetScreen(EaFcScreenState.SquadTactics, openFromPause: true, focusBench: true);
                }
            }

            Overlays?.Tick(s, State, InstantReplayBridge);
        }

        private void SyncStateWithMatch()
        {
            if (!Controller.Started || Controller.Session == null)
            {
                if (State != EaFcScreenState.MainMenu && State != EaFcScreenState.SquadTactics && State != EaFcScreenState.Settings)
                {
                    _returnToHalfTime = false;
                    SetScreen(EaFcScreenState.MainMenu);
                }
                return;
            }

            var s = Controller.Session;
            bool replayActive = InstantReplayBridge != null && InstantReplayBridge.IsActive != null && InstantReplayBridge.IsActive();

            if (replayActive)
            {
                if (State != EaFcScreenState.Replay) SetScreen(EaFcScreenState.Replay);
                return;
            }

            if (s.IsFinished)
            {
                if (State != EaFcScreenState.FullTime) SetScreen(EaFcScreenState.FullTime);
                return;
            }

            if (s.Sim.Phase == SimMatchPhase.HalfTime)
            {
                if (State != EaFcScreenState.HalfTime && State != EaFcScreenState.SquadTactics && State != EaFcScreenState.Settings)
                {
                    _returnToHalfTime = true;
                    SetScreen(EaFcScreenState.HalfTime);
                }
                return;
            }

            _returnToHalfTime = false;
            if (s.Paused)
            {
                if (State != EaFcScreenState.Pause && State != EaFcScreenState.SquadTactics && State != EaFcScreenState.Settings)
                    SetScreen(EaFcScreenState.Pause);
                return;
            }

            if (State != EaFcScreenState.InMatch)
                SetScreen(EaFcScreenState.InMatch);
        }

        // ------------------------------------------------------------------ Screen Navigation

        public void SetScreen(EaFcScreenState next, bool openFromPause = false, bool focusBench = false, int settingsTab = -1)
        {
            if (!_built) EnsureBuilt();
            State = next;
            _subOpenedFromPause = openFromPause && (next == EaFcScreenState.SquadTactics || next == EaFcScreenState.Settings);

            MainMenu.SetVisible(next == EaFcScreenState.MainMenu);
            SquadTactics.SetVisible(next == EaFcScreenState.SquadTactics, openFromPause, focusBench);
            SettingsScreen.SetVisible(next == EaFcScreenState.Settings, settingsTab, openFromPause);
            MatchFlow.ShowScreen(next);
        }

        public void OpenSquadTactics() => SetScreen(EaFcScreenState.SquadTactics, openFromPause: false);
        public void OpenSquadTacticsFromPause() => SetScreen(EaFcScreenState.SquadTactics, openFromPause: true);
        public void OpenSettings(int tab = 0) => SetScreen(EaFcScreenState.Settings, openFromPause: false, settingsTab: tab);
        public void OpenSettingsFromPause(int tab = 0) => SetScreen(EaFcScreenState.Settings, openFromPause: true, settingsTab: tab);

        public void CloseSubScreen(bool openedFromPause)
        {
            _subOpenedFromPause = false;
            if (Controller.Started && Controller.Session != null)
            {
                if (_returnToHalfTime && Controller.Session.Sim.Phase == SimMatchPhase.HalfTime)
                    SetScreen(EaFcScreenState.HalfTime);
                else if (Controller.Session.IsFinished)
                    SetScreen(EaFcScreenState.FullTime);
                else if (openedFromPause || Controller.Session.Paused)
                {
                    if (!Controller.Session.Paused) Controller.Session.Pause();
                    SetScreen(EaFcScreenState.Pause);
                }
                else
                    SetScreen(EaFcScreenState.InMatch);
            }
            else
            {
                SetScreen(EaFcScreenState.MainMenu);
            }
        }

        // ------------------------------------------------------------------ Match Lifecycle Actions

        public void KickOffMatch()
        {
            EmitUiSound("kickoff");
            Settings.SaveToPrefs();
            Controller.StartMatch(Controller.Level);
            ConfigureStartedSession(Controller.Session);
            SetScreen(EaFcScreenState.InMatch);
        }

        public void ResumeMatch()
        {
            EmitUiSound("confirm");
            if (Controller.Session != null && Controller.Session.Paused)
                Controller.Session.Resume();
            SetScreen(EaFcScreenState.InMatch);
        }

        public void ResumeSecondHalf()
        {
            EmitUiSound("kickoff");
            _returnToHalfTime = false;
            Controller.Session?.ResumeSecondHalf();
            SetScreen(EaFcScreenState.InMatch);
        }

        public void Rematch()
        {
            EmitUiSound("kickoff");
            _configuredSession = null;
            _returnToHalfTime = false;
            Controller.Rematch();
            ConfigureStartedSession(Controller.Session);
            SetScreen(EaFcScreenState.InMatch);
        }

        public void ChangeTeams()
        {
            EmitUiSound("back");
            _configuredSession = null;
            _returnToHalfTime = false;
            Controller.EndMatch();
            RefreshPreMatchSheet(forceReset: true);
            SetScreen(EaFcScreenState.MainMenu);
        }

        public void QuitToMainMenu()
        {
            EmitUiSound("back");
            _configuredSession = null;
            _returnToHalfTime = false;
            Controller.QuitToMenu();
            RefreshPreMatchSheet(forceReset: true);
            SetScreen(EaFcScreenState.MainMenu);
        }

        public void TriggerInstantReplay()
        {
            EmitUiSound("confirm");
            if (InstantReplayBridge != null && InstantReplayBridge.StartReplay != null)
            {
                InstantReplayBridge.StartReplay();
                if (InstantReplayBridge.IsActive != null && InstantReplayBridge.IsActive())
                    SetScreen(EaFcScreenState.Replay);
            }
            else
            {
                OnInstantReplayRequested?.Invoke();
            }
        }

        // ------------------------------------------------------------------ Config & Pre-Match Sync

        public void RefreshPreMatchSheet(bool forceReset = false)
        {
            var clubs = Controller.Clubs;
            if (clubs == null || clubs.Count == 0)
            {
                PreMatchSheet = null;
                _sheetClub = null;
                if (forceReset) PreMatchTactics.CopyFrom(new TeamAITactics());
                return;
            }
            int idx = Controller.HumanTeam == SimTeam.Away
                ? Mathf.Clamp(Controller.AwayClubIndex, 0, clubs.Count - 1)
                : Mathf.Clamp(Controller.HomeClubIndex, 0, clubs.Count - 1);
            var club = clubs[idx];
            if (!forceReset && ReferenceEquals(_sheetClub, club) && PreMatchSheet != null) return;

            _sheetClub = club;
            _preMatchSheetModified = false;
            PreMatchSheet = RosterMatchBuilder.BuildSheet(club);
            PreMatchTactics.CopyFrom(PreMatchSheet.Tactics);
        }

        public void SetKitSlots(string homeSlot, string awaySlot)
        {
            HomeKitSlot = MatchKitSelection.NormalizeSlotOverride(homeSlot);
            AwayKitSlot = MatchKitSelection.NormalizeSlotOverride(awaySlot);
            OnKitSlotsChanged?.Invoke(HomeKitSlot, AwayKitSlot);
        }

        public void NotifyPreMatchTacticsChanged()
        {
            _preMatchSheetModified = true;
            OnPreMatchTacticsChanged?.Invoke(PreMatchTactics.Formation, PreMatchTactics);
        }

        public void NotifyWeatherChanged(WeatherType weather) => OnWeatherChanged?.Invoke(weather);
        public void NotifyTimeOfDayChanged(EaFcTimeOfDay tod) => OnTimeOfDayChanged?.Invoke(tod);
        public void NotifyQualityTierChanged(RenderQualityTier tier) => OnQualityTierChanged?.Invoke(tier);

        public void ApplyAudioSettings()
        {
            var a = Settings.Audio;
            AudioListener.volume = a.Master;
            if (Controller.CommentaryAudio != null)
                Controller.CommentaryAudio.Volume = a.Commentary;
            OnAudioSettingsChanged?.Invoke(a);
        }

        public void ApplyCameraPreset(EaFcCameraPreset preset)
        {
            var cam = Controller.BroadcastCamera;
            if (cam != null && !_captureRun)
            {
                switch (preset)
                {
                    case EaFcCameraPreset.EaTele:
                        cam.BroadcastRigHeight = 16.5f;
                        cam.BroadcastRigFov = 30f;
                        cam.BroadcastNearSetback = 11.5f;
                        cam.BroadcastFarSetback = 22.5f;
                        cam.LeadSeconds = 0.55f;
                        break;
                    case EaFcCameraPreset.CoOpWide:
                        cam.BroadcastRigHeight = 24.0f;
                        cam.BroadcastRigFov = 32f;
                        cam.BroadcastNearSetback = 18.0f;
                        cam.BroadcastFarSetback = 34.0f;
                        cam.LeadSeconds = 0.7f;
                        break;
                    case EaFcCameraPreset.Dynamic:
                        cam.BroadcastRigHeight = 13.0f;
                        cam.BroadcastRigFov = 34f;
                        cam.BroadcastNearSetback = 9.0f;
                        cam.BroadcastFarSetback = 18.5f;
                        cam.LeadSeconds = 0.42f;
                        break;
                    case EaFcCameraPreset.EndToEnd:
                        cam.BroadcastRigHeight = 20.5f;
                        cam.BroadcastRigFov = 31f;
                        cam.BroadcastNearSetback = 16.0f;
                        cam.BroadcastFarSetback = 29.0f;
                        cam.MaxYawDegrees = 32f;
                        break;
                    default: // BroadcastTele
                        cam.BroadcastRigHeight = BroadcastRig.DefaultHeight;
                        cam.BroadcastRigFov = BroadcastRig.DefaultFov;
                        cam.BroadcastNearSetback = BroadcastRig.DefaultNearSetback;
                        cam.BroadcastFarSetback = BroadcastRig.DefaultFarSetback;
                        cam.LeadSeconds = 0.5f;
                        cam.MaxYawDegrees = 25f;
                        break;
                }
                cam.Snap();
            }
            OnCameraPresetChanged?.Invoke(preset);
        }

        public void ApplyControlsToSession()
        {
            var input = Controller.Input;
            if (input == null) return;

            var wantPreset = Settings.ControlPresetIndex == 1 ? ControlPreset.Alternate() : ControlPreset.Classic();
            if (input.Gamepad.Preset == null || input.Gamepad.Preset.Name != wantPreset.Name)
                input.Gamepad.Preset = wantPreset;

            input.Settings.AutoSprintFromStick = Settings.AutoSprintTouch;

            if (Settings.PassAssistOverride >= 0f)
                input.Settings.AssistLevel = Settings.PassAssistOverride;
            else if (Controller.Session != null)
                input.Settings.AssistLevel = Controller.Session.Profile.PassAssist;

            float aspect = Screen.height > 0 ? Screen.width / (float)Screen.height : 4f / 3f;
            if (input.Touch.Layout == null || input.Touch.Layout.LeftHanded != Settings.LeftHandedTouch)
                input.Touch.Layout = TouchLayout.ForAspect(aspect, Settings.LeftHandedTouch);
        }

        private void ConfigureStartedSession(SinglePlayerMatchSession s)
        {
            if (s == null) return;
            _configuredSession = s;

            // Enable HoldAtHalfTime for interactive human matches (never during automated captures/bots).
            bool interactive = !_captureRun && !_autoStartArg && !Controller.AiVsAi && !Controller.ScriptedHuman;
            if (interactive) s.Sim.Config.HoldAtHalfTime = true;

            int humanIdx = SimTeamAIAdapter.TeamIndex(Controller.HumanTeam);

            // Apply pre-match tactics & formation at kick-off
            if (_preMatchSheetModified || (PreMatchSheet != null && PreMatchTactics != null))
            {
                s.SetUserTactics(humanIdx, PreMatchTactics);
                ApplyPreMatchSheetAtKickoff(s, humanIdx);
            }

            ApplyControlsToSession();
            ApplyAudioSettings();

            if (!_captureRun && (!_autoStartArg || _uiShowcase))
            {
                var oppForm = s.Director.Brains[1 - humanIdx].Tactics.Formation;
                var homeForm = humanIdx == 0 ? PreMatchTactics.Formation : oppForm;
                var awayForm = humanIdx == 1 ? PreMatchTactics.Formation : oppForm;
                Overlays?.ShowMatchdayIntro(Settings.Weather.ToString(), Settings.TimeOfDay.ToString(), homeForm, awayForm);
            }
        }

        private void ApplyPreMatchSheetAtKickoff(SinglePlayerMatchSession s, int teamIdx)
        {
            if (s.Sim.Tick > 0 || PreMatchSheet == null) return;

            var pitch = s.Sim.Config.Pitch;
            var form = PreMatchTactics.Formation;
            var targetArr = teamIdx == 0 ? s.Sim.Setup.Home : s.Sim.Setup.Away;
            var formSpots = teamIdx == 0 ? s.Sim.Setup.HomeFormation : s.Sim.Setup.AwayFormation;
            int first = teamIdx * MatchSetup.PlayersPerTeam;

            for (int slot = 0; slot < MatchSetup.PlayersPerTeam; slot++)
            {
                var aiSlot = TeamAIFormations.GetSlot(form, slot);
                var spot = RosterMatchBuilder.KickOffSpot(aiSlot, pitch, slot);
                formSpots[slot] = spot;
                int sign = s.Sim.AttackSign(teamIdx == 0 ? SimTeam.Home : SimTeam.Away);
                s.Sim.State.Players[first + slot].Position = new SimVec3(spot.X * sign, 0f, spot.Z * sign);

                if (PreMatchSheet.Starters[slot] != null)
                {
                    var rp = PreMatchSheet.Starters[slot];
                    var attr = RosterMatchBuilder.ToSimAttributes(rp);
                    attr.IsGoalkeeper = slot == 0;
                    targetArr[slot] = attr;
                    int id = first + slot;
                    if (Controller.Names != null && id < Controller.Names.Length) Controller.Names[id] = rp.KnownAs;
                    if (Controller.ShirtNumbers != null && id < Controller.ShirtNumbers.Length) Controller.ShirtNumbers[id] = rp.ShirtNumber;
                    if (s.Options.PlayerIds != null && id < s.Options.PlayerIds.Length) s.Options.PlayerIds[id] = rp.Id;
                    s.Stats.SetPlayerMetadata(id, rp.KnownAs, rp.Id);
                }
            }

            if (PreMatchSheet.Bench != null && PreMatchSheet.Bench.Length > 0)
            {
                var benchNames = PreMatchSheet.GetBenchNames();
                var benchIds = PreMatchSheet.GetBenchIds();
                if (teamIdx == 0) { s.Options.HomeBenchNames = benchNames; s.Options.HomeBenchIds = benchIds; }
                else { s.Options.AwayBenchNames = benchNames; s.Options.AwayBenchIds = benchIds; }
            }

            s.AI.SetFormation(teamIdx, form);
            s.AI.RefreshRatings();
            Controller.SyncVisuals();
        }

        public void ShowUiShowcaseOverlay(string kind)
        {
            if (!_built) EnsureBuilt();
            Overlays?.ClearShowcaseOverlays();
            switch ((kind ?? string.Empty).ToLowerInvariant())
            {
                case "intro":
                    Overlays?.ShowMatchdayIntro(Settings.Weather.ToString(), Settings.TimeOfDay.ToString(), PreMatchTactics.Formation, TeamAIFormation.F4231);
                    break;
                case "goal":
                    Overlays?.ShowGoalSplash(SimTeam.Home, 9, 10, 34, 0, false, 0.42f, 29.5f, IntentAction.FinesseShot, KickStyle.Default);
                    break;
                case "card":
                    Overlays?.ShowCardPlate(SimTeam.Away, 15, 67, 0, false, false);
                    break;
                case "replay":
                    Overlays?.SetReplayOverlay(true, "Hero Orbit", 0.35f);
                    break;
            }
        }

        private bool IsLocalMultiplayerSideSelect() => _localMulti != null && _localMulti.enabled;

        private void EmitUiSound(string cue) => OnUiSound?.Invoke(cue);
    }
}
