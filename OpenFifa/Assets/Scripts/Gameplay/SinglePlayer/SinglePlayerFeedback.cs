using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// "Send feedback" from the pause and full-time screens: collects technical facts about this session and opens a
    /// prefilled gameplay-feedback issue in the browser (<see cref="FeedbackUrl"/>). Nothing is sent by the game;
    /// the player sees everything on GitHub and decides whether to submit.
    /// </summary>
    public static class SinglePlayerFeedback
    {
        public const string ButtonLabel = "Send feedback";

        public static FeedbackContext Context(SinglePlayerMatchController c)
        {
            float elapsed = Time.realtimeSinceStartup;
            string league = null;
            if (c != null && c.LeagueIndex >= 0 && c.LeagueIndex < c.Leagues.Count) league = c.Leagues[c.LeagueIndex].Id;
            return new FeedbackContext
            {
                BuildVersion = Application.version,
                GitSha = null, // no sha is baked into player builds yet
                Platform = FeedbackPlatform.Name(Application.platform.ToString(), SystemInfo.deviceModel, Application.isEditor),
                DeviceModel = SystemInfo.deviceModel,
                OsVersion = SystemInfo.operatingSystem,
                // Average since launch (includes loading); good enough to tell 30 from 60.
                MeanFps = elapsed > 1f ? Time.frameCount / elapsed : 0f,
                InputScheme = SinglePlayerInput.GamepadConnected ? "Gamepad"
                    : UnityEngine.InputSystem.Touchscreen.current != null ? "Touch" : "Keyboard and mouse",
                League = league,
                Difficulty = c != null ? TeamAIDifficultyLadder.DisplayName(c.Level) : null,
                MatchMinutes = c != null ? Mathf.RoundToInt(c.HalfSeconds * 2f / 60f) : 0,
            };
        }

        public static void Open(SinglePlayerMatchController c)
        {
            Application.OpenURL(FeedbackUrl.Build(Context(c)));
        }
    }
}
