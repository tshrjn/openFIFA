using OpenFifa.Core;
using OpenFifa.Gameplay.SinglePlayer.UI;
using UnityEngine;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Touch HUD overlay & UI bootstrapper for single player. Menus, pause, half-time, full-time,
    /// squad/tactics, settings, and broadcast HUD are driven by <see cref="EaFcUiDirector"/> and
    /// <see cref="SinglePlayerHudCanvas"/>. Keeps the floating iPad touch stick, 4 context buttons,
    /// <see cref="ForceTouchOverlay"/> capture support, and a top-right Touch Pause button ("II").
    /// </summary>
    [RequireComponent(typeof(SinglePlayerMatchController))]
    public sealed class SinglePlayerHud : MonoBehaviour
    {
        private SinglePlayerMatchController _c;
        private SinglePlayerHudCanvas _canvas;
        private EaFcUiDirector _director;
        private GUIStyle _title, _label, _small, _button;
        private Texture2D _white, _disc, _ring;
        private GUIStyle _buttonLabel, _buttonShadow;
        private TeamAIDifficultyLevel _pick = TeamAIDifficultyLevel.Professional;

        /// <summary>Force the touch overlay on (screenshots, desktop testing).</summary>
        public bool ForceTouchOverlay;

        /// <summary>Bottom inset kept clear for the iPad home indicator (HUD units).</summary>
        public const float BottomSafeInset = 20f;

        private void Awake()
        {
            _c = GetComponent<SinglePlayerMatchController>();
            _pick = _c.Level;
            if (GetComponent<SinglePlayerHudCanvas>() == null) gameObject.AddComponent<SinglePlayerHudCanvas>();
            if (GetComponent<EaFcUiDirector>() == null) gameObject.AddComponent<EaFcUiDirector>();
            _canvas = GetComponent<SinglePlayerHudCanvas>();
            _director = GetComponent<EaFcUiDirector>();
        }

        private float Scale => Mathf.Max(0.6f, Screen.height / 720f);

        private void EnsureStyles()
        {
            if (_title != null) return;
            _white = Texture2D.whiteTexture;
            _title = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _title.normal.textColor = Color.white;
            _label = new GUIStyle(GUI.skin.label) { fontSize = 18, alignment = TextAnchor.MiddleCenter };
            _label.normal.textColor = Color.white;
            _small = new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
            _small.normal.textColor = new Color(0.85f, 0.88f, 0.95f);
            _button = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            _buttonLabel = new GUIStyle(GUI.skin.label) { fontSize = 19, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _buttonLabel.normal.textColor = Color.white;
            _buttonShadow = new GUIStyle(_buttonLabel);
            _buttonShadow.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
            _disc = CircleTexture(128, 0f);
            _ring = CircleTexture(128, 0.82f);
        }

        private void OnGUI()
        {
            EnsureStyles();
            float s = Scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            float w = Screen.width / s, h = Screen.height / s;

            if (_director == null) _director = GetComponent<EaFcUiDirector>();
            if (_canvas == null) _canvas = GetComponent<SinglePlayerHudCanvas>();

            if (!_c.Started)
            {
                if (_director == null) DrawMinimalFallbackPicker(w, h);
                return;
            }

            if (_canvas == null) DrawFallbackPowerBar(w, h);

            if (ShowTouchOverlay && (_director == null || _director.State == EaFcScreenState.InMatch))
            {
                DrawTouchOverlay(w, h);
                DrawTouchPauseButton(w, h);
            }

            if (_director == null)
            {
                if (_c.Session.Paused) DrawMinimalFallbackPause(w, h);
                else if (_c.Session.IsFinished) DrawMinimalFallbackFullTime(w, h);
            }
        }

        /// <summary>True while the touch overlay is drawn (the HUD canvas lifts the name panels above it).</summary>
        public bool TouchOverlayVisible =>
            _c != null && _c.Started && ShowTouchOverlay && (_director == null || _director.State == EaFcScreenState.InMatch);

        private bool ShowTouchOverlay =>
            ForceTouchOverlay || (!SinglePlayerInput.GamepadConnected && UnityEngine.InputSystem.Touchscreen.current != null && !_c.AiVsAi);

        private void Panel(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _white);
            GUI.color = old;
        }

        private void DrawTouchPauseButton(float w, float h)
        {
            if (_c.Session == null || _c.Session.Paused || _c.Session.IsFinished) return;
            const float size = TouchLayout.PauseButtonSize, inset = TouchLayout.PauseButtonInset;
            // Inset from the safe area's top-right corner (clear of the iPhone notch / rounded corner); full screen on iPad.
            var safe = _c.Input != null && _c.Input.Touch.Layout != null ? _c.Input.Touch.Layout.SafeArea : new ControlRect(0f, 0f, 1f, 1f);
            var center = new Vector2(safe.XMax * w - inset, (1f - safe.YMax) * h + inset);
            // The drawn button is under 44 pt on an iPhone, so the (invisible) hit area is larger there.
            var hit = TouchLayout.PauseHitArea(safe, w, h, Screen.dpi, Scale);
            var hitRect = Rect.MinMaxRect(hit.XMin, hit.YMin, hit.XMax, hit.YMax);

            Circle(_disc, center, size * 0.5f, new Color(0.05f, 0.07f, 0.10f, 0.78f));
            Circle(_ring, center, size * 0.5f, new Color(0.22f, 0.96f, 0.48f, 0.90f));

            // Crisp pause glyph ("II")
            Panel(new Rect(center.x - 6f, center.y - 8f, 4f, 16f), Color.white);
            Panel(new Rect(center.x + 2f, center.y - 8f, 4f, 16f), Color.white);

            if (GUI.Button(hitRect, GUIContent.none, GUIStyle.none))
            {
                EaFcTheme.EmitSound("confirm");
                _c.Session.Pause();
            }
        }

        private void DrawTouchOverlay(float w, float h)
        {
            var input = _c.Input;
            bool leftHanded = _director != null && _director.Settings.LeftHandedTouch;
            var layout = input != null ? input.Touch.Layout : TouchLayout.ForAspect(w / h, leftHanded);
            bool attack = _c.Session != null ? _c.Session.CurrentContext().InPossession : input != null && input.LastContext.InPossession;

            var zone = layout.StickZone;
            float srad = layout.StickRadius * h;
            bool touching = input != null && input.Touch.StickActive;
            bool active = touching || ForceTouchOverlay;
            float restLerp = layout.LeftHanded ? 0.65f : 0.35f;
            Vector2 baseC = touching
                ? new Vector2(input.Touch.StickOrigin.X * w, (1f - input.Touch.StickOrigin.Y) * h)
                : new Vector2(Mathf.Lerp(zone.XMin, zone.XMax, restLerp) * w, h - BottomSafeInset - srad * 1.6f);
            Circle(_disc, baseC, srad, new Color(0.02f, 0.04f, 0.08f, active ? 0.45f : 0.3f));
            Circle(_ring, baseC, srad, new Color(1f, 1f, 1f, active ? 0.85f : 0.45f));
            Vector2 knob = baseC;
            if (active)
            {
                var mv = _c.Session != null ? _c.Session.LastControlIntent.Move : (input != null ? input.Last.Move : default);
                float mag = Mathf.Sqrt(mv.X * mv.X + mv.Y * mv.Y);
                if (mag > 1f) mv = new ControlVec2(mv.X / mag, mv.Y / mag);
                knob += new Vector2(mv.X, -mv.Y) * srad;
            }
            Circle(_disc, knob, srad * 0.45f, new Color(1f, 1f, 1f, active ? 0.9f : 0.5f));
            if (!active) Shadowed(new Rect(baseC.x - srad, baseC.y + srad + 2f, srad * 2f, 24f), "Move", _small.fontSize);

            foreach (var b in layout.Buttons)
            {
                float rad = b.Radius * h;
                var c = new Vector2(b.Center.X * w, (1f - b.Center.Y) * h);
                var r = new Rect(c.x - rad, c.y - rad, rad * 2, rad * 2);
                Circle(_disc, c, rad, ButtonColour(b.Slot, attack));
                Circle(_ring, c, rad, new Color(1f, 1f, 1f, 0.9f));
                Shadowed(r, TouchControlScheme.LabelFor(b.Slot, attack), _buttonLabel.fontSize);
            }
        }

        private static Color ButtonColour(TouchSlot slot, bool attack)
        {
            switch (slot)
            {
                case TouchSlot.Primary: return attack ? new Color(0.1f, 0.5f, 0.25f, 0.88f) : new Color(0.15f, 0.35f, 0.65f, 0.88f);
                case TouchSlot.Strike: return new Color(0.7f, 0.15f, 0.15f, 0.88f);
                case TouchSlot.Through: return attack ? new Color(0.45f, 0.2f, 0.65f, 0.88f) : new Color(0.75f, 0.42f, 0.05f, 0.88f);
                default: return new Color(0.2f, 0.24f, 0.32f, 0.88f);
            }
        }

        private static void Circle(Texture2D tex, Vector2 centre, float radius, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(new Rect(centre.x - radius, centre.y - radius, radius * 2f, radius * 2f), tex);
            GUI.color = old;
        }

        private void Shadowed(Rect r, string text, int size)
        {
            _buttonShadow.fontSize = size;
            _buttonLabel.fontSize = size;
            GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, _buttonShadow);
            GUI.Label(r, text, _buttonLabel);
        }

        private static Texture2D CircleTexture(int size, float inner)
        {
            var px = new Color32[size * size];
            float c = (size - 1) * 0.5f, ro = size * 0.5f - 1f, ri = ro * inner;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    float a = Mathf.Clamp01(ro - d + 0.5f);
                    if (inner > 0f) a *= Mathf.Clamp01(d - ri + 0.5f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        // Minimal fallbacks only when EaFcUiDirector / SinglePlayerHudCanvas are absent in bare unit tests.

        private void DrawFallbackPowerBar(float w, float h)
        {
            var input = _c.Input;
            if (input == null || _c.AiVsAi) return;
            float charge = input.Last.Charge;
            if (charge <= 0f) return;
            var r = new Rect(w * 0.5f - 100, h - 130, 200, 14);
            Panel(r, new Color(0f, 0f, 0f, 0.6f));
            Panel(new Rect(r.x + 2, r.y + 2, (r.width - 4) * Mathf.Clamp01(charge), r.height - 4), Color.Lerp(Color.green, Color.red, charge));
        }

        private void DrawMinimalFallbackPicker(float w, float h)
        {
            Panel(new Rect(0, 0, w, h), new Color(0.03f, 0.05f, 0.09f, 0.82f));
            GUI.Label(new Rect(0, h * 0.25f, w, 50), SinglePlayerMatchController.ProductName, _title);
            if (GUI.Button(new Rect(w * 0.5f - 120, h * 0.5f, 240, 56), "Kick Off", _button)) _c.StartMatch(_pick);
        }

        private void DrawMinimalFallbackPause(float w, float h)
        {
            Panel(new Rect(0, 0, w, h), new Color(0f, 0f, 0f, 0.6f));
            GUI.Label(new Rect(0, h * 0.3f, w, 50), "Paused", _title);
            if (GUI.Button(new Rect(w * 0.5f - 110, h * 0.45f, 220, 50), "Resume", _button)) _c.Session.Resume();
        }

        private void DrawMinimalFallbackFullTime(float w, float h)
        {
            Panel(new Rect(0, 0, w, h), new Color(0.03f, 0.05f, 0.09f, 0.9f));
            GUI.Label(new Rect(0, h * 0.3f, w, 50), "Full Time", _title);
            if (GUI.Button(new Rect(w * 0.5f - 110, h * 0.5f, 220, 50), "Rematch", _button)) _c.Rematch();
        }
    }
}
