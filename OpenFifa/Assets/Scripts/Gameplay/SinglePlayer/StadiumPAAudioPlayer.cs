using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Plays stadium public-address announcements from StreamingAssets/Commentary/audio/&lt;lang&gt;/pa/*.ogg
    /// on goals, half-time, yellow/red cards, and added-time notifications. Coordinates with
    /// <see cref="CommentaryAudioPlayer"/> so PA never steamrolls commentary and contributes to crowd ducking,
    /// while still selecting clips and logging "pa" cues to <see cref="MatchAudioController"/> during -spCapture.
    /// </summary>
    public sealed class StadiumPAAudioPlayer : MonoBehaviour
    {
        public const float DefaultPaVolume = 0.72f;
        public const string PaCategoryGoal = "pa_goal";
        public const string PaCategoryHalfTime = "pa_halftime";
        public const string PaCategoryAddedTime = "pa_added_time";
        public const string PaCategoryYellowCard = "pa_yellow_card";
        public const string PaCategoryRedCard = "pa_red_card";

        private const int ParallelLoads = 4;
        private const float FadeSeconds = 0.15f;
        private const double GoalDelaySeconds = 0.9;
        private const double CardDelaySeconds = 0.25;
        private const double HalfTimeDelaySeconds = 0.45;
        private const double AddedTimeDelaySeconds = 0.35;
        private const double MaxWaitForCommentaryGapSeconds = 2.6;
        private const double StaleDropSeconds = 7.0;
        private const double MinCooldownBetweenAnnouncements = 1.5;

        private struct PendingAnnouncement
        {
            public string CategoryId;
            public double EarliestPlayTime;
            public double QueuedAt;
            public bool HighPriority;
            public float Pan;
        }

        private AudioSource _source;
        private CommentaryAudioIndex _index;
        private CommentaryEngine _engine;
        private CommentaryAudioPlayer _commentaryAudio;
        private MatchAudioController _matchAudio;
        private string _folder;
        private bool _enabled = true;
        private bool _preloaded;

        private readonly Dictionary<string, AudioClip> _clips = new Dictionary<string, AudioClip>(StringComparer.Ordinal);
        private readonly HashSet<string> _requested = new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<string> _loadQueue = new Queue<string>();
        private readonly Dictionary<string, List<string>> _categoryClips = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _lastIndexByCategory = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<PendingAnnouncement> _pending = new List<PendingAnnouncement>(4);

        private int _inFlight;
        private double _clock;
        private double _activeUntil = -1.0;
        private double _lastPlayTime = -10.0;
        private float _fade = -1f;
        private int _lastTickUnityFrame = -1;
        private bool _addedTimeAnnouncedH1;
        private bool _addedTimeAnnouncedH2;
        private uint _rng = 0x51A7u;

        private float _masterVolume = MatchAudioController.DefaultMasterVolume;
        private float _crowdVolume = MatchAudioController.DefaultCrowdVolume;
        private float _lastPrefMaster = -1f;
        private float _lastPrefCrowd = -1f;

        /// <summary>The commentary audio index containing the "pa" voice catalog.</summary>
        public CommentaryAudioIndex Index => _index;

        /// <summary>Number of PA OGG clips decoded into memory.</summary>
        public int LoadedCount => _clips.Count;

        /// <summary>True while a PA announcement is active (also tracked during headless -spCapture).</summary>
        public bool IsSpeaking => _activeUntil > _clock || (_source != null && _source.isPlaying);

        /// <summary>Master- and crowd-scaled base playback volume.</summary>
        public float Volume => Mathf.Clamp01(DefaultPaVolume * _masterVolume * _crowdVolume);

        /// <summary>When false, skips OGG loading/playback while still resolving PA clips for capture logging.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (!value) StopAll();
                else if (_index != null && !_preloaded) Preload();
            }
        }

        private void Awake()
        {
            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = false;
            _source.spatialBlend = 0f;
            _source.priority = 16;
            _source.bypassReverbZones = true;

            _commentaryAudio = GetComponent<CommentaryAudioPlayer>();
            _matchAudio = GetComponent<MatchAudioController>();
            ReloadVolumesFromPrefs();
        }

        private void Start()
        {
            if (_commentaryAudio == null) _commentaryAudio = GetComponent<CommentaryAudioPlayer>();
            if (_matchAudio == null) _matchAudio = GetComponent<MatchAudioController>();
            if (_index == null)
            {
                if (_commentaryAudio != null && _commentaryAudio.Index != null)
                {
                    SetIndex(_commentaryAudio.Index, "en");
                }
                else
                {
                    LoadIndex("en");
                }
            }
            if (_enabled && _index != null && !_preloaded)
            {
                Preload();
            }
        }

        /// <summary>Configures the PA player explicitly with shared index, peer components, and output state.</summary>
        public void Initialize(
            CommentaryAudioIndex index,
            string languageFolder,
            CommentaryAudioPlayer commentaryAudio,
            MatchAudioController matchAudio,
            bool enabled,
            CommentaryEngine engine = null)
        {
            if (commentaryAudio != null) _commentaryAudio = commentaryAudio;
            if (matchAudio != null) _matchAudio = matchAudio;
            if (engine != null) _engine = engine;
            _enabled = enabled;

            if (!string.IsNullOrEmpty(languageFolder))
            {
                _folder = languageFolder;
            }
            else if (string.IsNullOrEmpty(_folder))
            {
                _folder = Path.Combine(Application.streamingAssetsPath, "Commentary", "audio", "en");
            }
            if (index != null)
            {
                _index = index;
                RebuildCategoryCache();
            }
            else if (_index == null)
            {
                LoadIndex("en");
            }

            if (_enabled && _index != null && !_preloaded)
            {
                Preload();
            }
            else if (!_enabled)
            {
                StopAll();
            }
        }

        /// <summary>Binds sibling commentary and match audio controllers.</summary>
        public void BindPeers(CommentaryAudioPlayer commentaryAudio, MatchAudioController matchAudio)
        {
            if (commentaryAudio != null) _commentaryAudio = commentaryAudio;
            if (matchAudio != null) _matchAudio = matchAudio;
        }

        /// <summary>Optional commentary engine used to coordinate non-repeating PA line selection.</summary>
        public void AttachEngine(CommentaryEngine engine)
        {
            _engine = engine;
        }

        /// <summary>Assigns an already-parsed <see cref="CommentaryAudioIndex"/> without reading index.json twice.</summary>
        public void SetIndex(CommentaryAudioIndex index, string language = "en")
        {
            _folder = Path.Combine(Application.streamingAssetsPath, "Commentary", "audio", language);
            _index = index;
            RebuildCategoryCache();
        }

        /// <summary>Reads index.json for <paramref name="language"/> so PA clip selection works with or without audio output.</summary>
        public bool LoadIndex(string language = "en")
        {
            _folder = Path.Combine(Application.streamingAssetsPath, "Commentary", "audio", language);
            string path = Path.Combine(_folder, "index.json");
            try
            {
                if (!File.Exists(path)) return false;
                _index = CommentaryAudioIndex.Parse(File.ReadAllText(path), out string error);
                if (_index == null) Debug.LogWarning("[StadiumPA] audio index rejected: " + error);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[StadiumPA] audio unavailable: " + e.Message);
                _index = null;
            }
            RebuildCategoryCache();
            return _index != null;
        }

        /// <summary>Queues all PA clips in the index for asynchronous OGG loading.</summary>
        public void Preload()
        {
            if (_index == null || !_enabled || string.IsNullOrEmpty(_folder)) return;
            _preloaded = true;
            foreach (string id in _index.ClipIds(CommentaryVoice.StadiumPA))
            {
                if (string.IsNullOrEmpty(id) || !_requested.Add(id)) continue;
                _loadQueue.Enqueue(id);
            }
            PumpLoads();
        }

        /// <summary>Reloads master and crowd channel volumes from PlayerPrefs.</summary>
        public void ReloadVolumesFromPrefs()
        {
            float master = Mathf.Clamp01(PlayerPrefs.GetFloat(MatchAudioController.PrefMaster, MatchAudioController.DefaultMasterVolume));
            float crowd = Mathf.Clamp01(PlayerPrefs.GetFloat(MatchAudioController.PrefCrowd, MatchAudioController.DefaultCrowdVolume));
            _lastPrefMaster = master;
            _lastPrefCrowd = crowd;
            _masterVolume = master;
            _crowdVolume = crowd;
            UpdateSourceVolume();
        }

        /// <summary>Sets master and crowd channel multipliers immediately.</summary>
        public void SetVolume(float masterVolume, float crowdVolume)
        {
            _masterVolume = Mathf.Clamp01(masterVolume);
            _crowdVolume = Mathf.Clamp01(crowdVolume);
            UpdateSourceVolume();
        }

        /// <summary>Clears queued/playing announcements and per-half added-time flags for a fresh match.</summary>
        public void ResetForMatch()
        {
            _pending.Clear();
            _addedTimeAnnouncedH1 = false;
            _addedTimeAnnouncedH2 = false;
            _lastPlayTime = -10.0;
            StopAll();
        }

        /// <summary>Immediately stops active PA playback.</summary>
        public void StopAll()
        {
            if (_source != null) _source.Stop();
            _activeUntil = -1.0;
            _fade = -1f;
        }

        /// <summary>
        /// Inspects this frame's match events and sim clock for Goal, HalfTime, YellowCard, RedCard, and Added Time
        /// triggers, then advances pending announcements.
        /// </summary>
        public void ProcessEvents(IReadOnlyList<MatchEvent> events, MatchSim sim, double presentationTime)
        {
            _lastTickUnityFrame = Time.frameCount;
            _clock = presentationTime;

            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    var e = events[i];
                    float pan = ComputePitchPan(e.Position.X);
                    switch (e.Type)
                    {
                        case MatchEventType.Goal:
                            EnqueueAnnouncement(PaCategoryGoal, presentationTime + GoalDelaySeconds, true, pan);
                            break;
                        case MatchEventType.HalfTime:
                            EnqueueAnnouncement(PaCategoryHalfTime, presentationTime + HalfTimeDelaySeconds, true, 0f);
                            break;
                        case MatchEventType.YellowCard:
                            EnqueueAnnouncement(PaCategoryYellowCard, presentationTime + CardDelaySeconds, false, pan);
                            break;
                        case MatchEventType.RedCard:
                            EnqueueAnnouncement(PaCategoryRedCard, presentationTime + CardDelaySeconds, true, pan);
                            break;
                    }
                }
            }

            if (sim != null && sim.AddedTimeSeconds > 0f)
            {
                var st = sim.State;
                if ((st.Phase == SimMatchPhase.InPlay || st.Phase == SimMatchPhase.Stoppage) &&
                    st.Clock >= sim.Config.HalfDurationSeconds)
                {
                    if (st.Half == 1 && !_addedTimeAnnouncedH1)
                    {
                        _addedTimeAnnouncedH1 = true;
                        EnqueueAnnouncement(PaCategoryAddedTime, presentationTime + AddedTimeDelaySeconds, false, 0f);
                    }
                    else if (st.Half >= 2 && !_addedTimeAnnouncedH2)
                    {
                        _addedTimeAnnouncedH2 = true;
                        EnqueueAnnouncement(PaCategoryAddedTime, presentationTime + AddedTimeDelaySeconds, false, 0f);
                    }
                }
            }

            TickInternal(presentationTime);
        }

        /// <summary>Explicitly queues a Stadium PA announcement for <paramref name="categoryId"/>.</summary>
        public bool TriggerAnnouncement(string categoryId, double presentationTime, bool highPriority = false, float pan = 0f)
        {
            if (string.IsNullOrEmpty(categoryId)) return false;
            _clock = presentationTime;
            EnqueueAnnouncement(categoryId, presentationTime, highPriority, pan);
            PumpPending(presentationTime);
            return true;
        }

        /// <summary>Explicitly triggers an added-time PA announcement.</summary>
        public bool TriggerAddedTime(double presentationTime) =>
            TriggerAnnouncement(PaCategoryAddedTime, presentationTime, false, 0f);

        /// <summary>Advances active ducking/fade state and dispatches queued announcements when driven explicitly.</summary>
        public void Tick(double presentationTime)
        {
            _lastTickUnityFrame = Time.frameCount;
            _clock = presentationTime;
            TickInternal(presentationTime);
        }

        private void Update()
        {
            if (_lastTickUnityFrame == Time.frameCount) return;
            _clock += PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
            TickInternal(_clock);
        }

        private void TickInternal(double now)
        {
            RefreshVolumesFromPrefsIfChanged();

            if (_activeUntil > 0.0 && now >= _activeUntil)
            {
                _activeUntil = -1.0;
            }

            if (_fade >= 0f && _source != null)
            {
                _fade -= Time.unscaledDeltaTime;
                float k = Mathf.Clamp01(_fade / FadeSeconds);
                _source.volume = ComputeEffectiveSourceVolume() * k;
                if (_fade <= 0f)
                {
                    _source.Stop();
                    _activeUntil = -1.0;
                    _fade = -1f;
                }
            }
            else
            {
                UpdateSourceVolume();
            }

            PumpPending(now);
        }

        private void EnqueueAnnouncement(string categoryId, double earliestPlayTime, bool highPriority, float pan)
        {
            if (string.IsNullOrEmpty(categoryId)) return;
            // Avoid stacking identical category announcements in the pending queue.
            for (int i = 0; i < _pending.Count; i++)
            {
                if (string.Equals(_pending[i].CategoryId, categoryId, StringComparison.Ordinal))
                {
                    var existing = _pending[i];
                    existing.QueuedAt = _clock;
                    existing.EarliestPlayTime = Math.Min(existing.EarliestPlayTime, earliestPlayTime);
                    existing.HighPriority |= highPriority;
                    existing.Pan = pan;
                    _pending[i] = existing;
                    return;
                }
            }

            var item = new PendingAnnouncement
            {
                CategoryId = categoryId,
                EarliestPlayTime = earliestPlayTime,
                QueuedAt = _clock,
                HighPriority = highPriority,
                Pan = pan,
            };

            if (highPriority)
            {
                int insertAt = 0;
                while (insertAt < _pending.Count && _pending[insertAt].HighPriority) insertAt++;
                _pending.Insert(insertAt, item);
            }
            else
            {
                _pending.Add(item);
            }
        }

        private void PumpPending(double now)
        {
            // Drop expired low-priority announcements that sat behind long commentary spells.
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (now - _pending[i].QueuedAt > StaleDropSeconds)
                {
                    _pending.RemoveAt(i);
                }
            }

            if (_pending.Count == 0 || IsSpeaking) return;
            if (now - _lastPlayTime < MinCooldownBetweenAnnouncements) return;

            int readyIdx = -1;
            for (int i = 0; i < _pending.Count; i++)
            {
                if (now >= _pending[i].EarliestPlayTime)
                {
                    readyIdx = i;
                    break;
                }
            }
            if (readyIdx < 0) return;

            var candidate = _pending[readyIdx];
            bool commentarySpeaking = IsCommentaryActive();
            if (commentarySpeaking)
            {
                double waited = now - candidate.EarliestPlayTime;
                if (waited < MaxWaitForCommentaryGapSeconds) return;
            }

            _pending.RemoveAt(readyIdx);
            PlayAnnouncement(candidate, now);
        }

        private void PlayAnnouncement(in PendingAnnouncement item, double now)
        {
            if (!TrySelectClip(item.CategoryId, now, out string clipId, out double durationSeconds)) return;

            _activeUntil = now + Math.Max(0.5, durationSeconds);
            _lastPlayTime = now;
            _fade = -1f;

            if (_enabled && _source != null && _clips.TryGetValue(clipId, out var clip) && clip != null)
            {
                _source.clip = clip;
                _source.panStereo = Mathf.Clamp(item.Pan * 0.25f, -1f, 1f);
                _source.volume = ComputeEffectiveSourceVolume();
                _source.Play();
            }

            // Record raw pan and 1.0 nominal volume for mix_capture.py (which scales pa_bus by 0.65 and pan * 0.25).
            _matchAudio?.RecordPaCue(clipId, 1.0f, item.Pan, now);
        }

        private bool TrySelectClip(string categoryId, double now, out string clipId, out double durationSeconds)
        {
            clipId = null;
            durationSeconds = 0.0;

            if (_engine != null && _engine.TryPickStadiumPa(categoryId, now, out var picked, out double engDur) &&
                picked != null && !string.IsNullOrEmpty(picked.ClipId))
            {
                clipId = picked.ClipId;
                durationSeconds = engDur > 0.0 ? engDur : 2.8;
                return true;
            }

            if (_index == null) return false;
            if (!_categoryClips.TryGetValue(categoryId, out var candidates) || candidates.Count == 0) return false;

            // If audio playback is enabled, prefer clips already decoded; fall back to any indexed clip otherwise.
            int chosen = -1;
            _lastIndexByCategory.TryGetValue(categoryId, out int lastIdx);
            if (!_lastIndexByCategory.ContainsKey(categoryId)) lastIdx = -1;

            if (_enabled && _clips.Count > 0)
            {
                int loadedCount = 0;
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (_clips.ContainsKey(candidates[i])) loadedCount++;
                }
                if (loadedCount > 0)
                {
                    int start = (int)(NextUInt() % (uint)candidates.Count);
                    for (int k = 0; k < candidates.Count; k++)
                    {
                        int idx = (start + k) % candidates.Count;
                        if (!_clips.ContainsKey(candidates[idx])) continue;
                        if (loadedCount > 1 && idx == lastIdx) continue;
                        chosen = idx;
                        break;
                    }
                }
            }

            if (chosen < 0)
            {
                if (candidates.Count == 1)
                {
                    chosen = 0;
                }
                else
                {
                    int guard = 0;
                    do
                    {
                        chosen = (int)(NextUInt() % (uint)candidates.Count);
                    } while (chosen == lastIdx && ++guard < 8);
                }
            }

            _lastIndexByCategory[categoryId] = chosen;
            clipId = candidates[chosen];
            double indexedDuration = _index.Duration(CommentaryVoice.StadiumPA, clipId);
            durationSeconds = indexedDuration > 0.0 ? indexedDuration : 2.8;
            return true;
        }

        private void RebuildCategoryCache()
        {
            _categoryClips.Clear();
            if (_index == null) return;

            foreach (string clipId in _index.ClipIds(CommentaryVoice.StadiumPA))
            {
                if (string.IsNullOrEmpty(clipId) || !clipId.StartsWith("line.", StringComparison.Ordinal)) continue;
                int dotAfterPrefix = clipId.IndexOf('.', 5);
                if (dotAfterPrefix <= 5) continue;
                string categoryId = clipId.Substring(5, dotAfterPrefix - 5);
                if (!_categoryClips.TryGetValue(categoryId, out var list))
                {
                    list = new List<string>(12);
                    _categoryClips[categoryId] = list;
                }
                list.Add(clipId);
            }

            foreach (var list in _categoryClips.Values)
            {
                list.Sort(StringComparer.Ordinal);
            }
        }

        private void PumpLoads()
        {
            while (_inFlight < ParallelLoads && _loadQueue.Count > 0)
            {
                string clipId = _loadQueue.Dequeue();
                _inFlight++;
                StartCoroutine(LoadOne(clipId));
            }
        }

        private IEnumerator LoadOne(string clipId)
        {
            string file = Path.Combine(_folder, CommentaryAudioIndex.RelativePath(CommentaryVoice.StadiumPA, clipId));
            UnityWebRequest req = null;
            try
            {
                req = UnityWebRequestMultimedia.GetAudioClip(new Uri(file).AbsoluteUri, AudioType.OGGVORBIS);
                if (req.downloadHandler is DownloadHandlerAudioClip dh) dh.compressed = true;
            }
            catch (Exception)
            {
                req?.Dispose();
                req = null;
            }

            if (req != null)
            {
                yield return req.SendWebRequest();
                try
                {
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        var clip = DownloadHandlerAudioClip.GetContent(req);
                        if (clip != null)
                        {
                            clip.name = clipId;
                            if (_requested.Contains(clipId)) _clips[clipId] = clip;
                            else Destroy(clip);
                        }
                    }
                }
                catch (Exception)
                {
                    // Gracefully ignore missing/undecodable OGGs when audio device or release clips are absent.
                }
                finally
                {
                    req.Dispose();
                }
            }

            _inFlight--;
            PumpLoads();
        }

        private bool IsCommentaryActive()
        {
            if (_commentaryAudio != null && _commentaryAudio.IsSpeaking) return true;
            if (_matchAudio != null && _matchAudio.IsCommentarySpeaking) return true;
            return false;
        }

        private float ComputeEffectiveSourceVolume()
        {
            float duck = _commentaryAudio != null ? _commentaryAudio.DuckAmount : (_matchAudio != null && _matchAudio.IsCommentarySpeaking ? 1f : 0f);
            return Volume * (1f - 0.45f * Mathf.Clamp01(duck));
        }

        private void UpdateSourceVolume()
        {
            if (_source != null && _source.isPlaying && _fade < 0f)
            {
                _source.volume = ComputeEffectiveSourceVolume();
            }
        }

        private void RefreshVolumesFromPrefsIfChanged()
        {
            float prefMaster = Mathf.Clamp01(PlayerPrefs.GetFloat(MatchAudioController.PrefMaster, MatchAudioController.DefaultMasterVolume));
            float prefCrowd = Mathf.Clamp01(PlayerPrefs.GetFloat(MatchAudioController.PrefCrowd, MatchAudioController.DefaultCrowdVolume));
            bool changed = false;
            if (Mathf.Abs(prefMaster - _lastPrefMaster) > 1e-4f)
            {
                _lastPrefMaster = prefMaster;
                _masterVolume = prefMaster;
                changed = true;
            }
            if (Mathf.Abs(prefCrowd - _lastPrefCrowd) > 1e-4f)
            {
                _lastPrefCrowd = prefCrowd;
                _crowdVolume = prefCrowd;
                changed = true;
            }
            if (changed) UpdateSourceVolume();
        }

        private static float ComputePitchPan(float worldX) =>
            Mathf.Clamp(worldX / MatchAudioPlanner.DefaultPitchHalfWidth, -1f, 1f);

        private uint NextUInt()
        {
            uint x = _rng;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _rng = x == 0u ? 1u : x;
            return _rng;
        }

        private void OnDestroy()
        {
            foreach (var c in _clips.Values)
            {
                if (c != null) Destroy(c);
            }
            _clips.Clear();
        }
    }
}
