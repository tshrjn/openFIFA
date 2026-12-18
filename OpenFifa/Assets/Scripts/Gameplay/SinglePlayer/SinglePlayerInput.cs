using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.EnhancedTouch;
using ETouch = UnityEngine.InputSystem.EnhancedTouch.Touch;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Reads the Input System devices once per sim tick and runs them through the pure control resolvers:
    /// gamepad (FC Classic preset) when one is connected, otherwise touch (iPad), with a keyboard fallback mapped onto
    /// the gamepad frame for desktop testing. Implements <see cref="IHumanInputSource"/> for the session.
    ///
    /// Touch is edge-based, so it is sampled every rendered frame (<see cref="PollFrame"/>, called by the controller
    /// before it advances the session) into a <see cref="TouchEventQueue"/>, and each sim tick drains the queue. That
    /// keeps every press and release exactly once at 120, 60 or 30 Hz frame rates against the 60 Hz sim.
    /// Gamepad and keyboard buttons work the same way: each frame's held state plus wasPressedThisFrame /
    /// wasReleasedThisFrame go into a <see cref="GamepadEdgeQueue"/>, drained per tick, so a tap that starts and ends
    /// between two ticks is not lost.
    /// </summary>
    public sealed class SinglePlayerInput : IHumanInputSource
    {
        public const string PresetPrefKey = "controls.preset";

        public readonly ControlSettings Settings;
        public readonly GamepadControlResolver Gamepad;
        public readonly TouchControlScheme Touch;

        private readonly List<TouchPoint> _touches = new List<TouchPoint>(16);
        private readonly List<TouchPoint> _frameTouches = new List<TouchPoint>(10);
        private readonly TouchEventQueue _touchQueue = new TouchEventQueue();
        private readonly GamepadEdgeQueue _padQueue = new GamepadEdgeQueue();
        private InputDevice _padDevice;
        private int _padFrame = -1;
        private string _lastPrefsPreset = "Classic";
        private ControlVec2 _pendingKeyboardFlick;

        /// <summary>Current gamepad/keyboard control preset (Classic or Alternate).</summary>
        public ControlPreset Preset
        {
            get => Gamepad.Preset;
            set => Gamepad.Preset = value ?? ControlPreset.Classic();
        }

        /// <summary>Edge queue used to preserve fast button taps (such as Timed Finishing) between render and sim ticks.</summary>
        public GamepadEdgeQueue EdgeQueue => _padQueue;

        /// <summary>True when the last read used touch (no gamepad connected).</summary>
        public bool UsingTouch { get; private set; }
        /// <summary>Last resolved intent (for the HUD power bar and touch overlay).</summary>
        public ControlIntent Last { get; private set; }
        public ControlContext LastContext { get; private set; }

        public SinglePlayerInput(float assistLevel)
        {
            Settings = new ControlSettings { AssistLevel = assistLevel };
            Gamepad = new GamepadControlResolver(ControlPreset.Classic(), Settings);
            ReloadPresetFromPrefs();
            Touch = new TouchControlScheme(LayoutForScreen(false), Settings);
        }

        /// <summary>The touch layout for the current screen and its safe area (notch / Dynamic Island, home indicator).</summary>
        public static TouchLayout LayoutForScreen(bool leftHanded)
        {
            var safe = Screen.safeArea;
            return TouchLayout.ForScreen(Screen.width, Screen.height, safe.x, safe.y, safe.width, safe.height, leftHanded);
        }

        private int _layoutW, _layoutH;
        private Rect _layoutSafe;

        /// <summary>Rebuilds the touch layout only when the screen size or safe area changed, keeping handedness.</summary>
        private void RefreshTouchLayout()
        {
            if (Screen.height <= 0) return;
            var safe = Screen.safeArea;
            if (Touch.Layout != null && _layoutW == Screen.width && _layoutH == Screen.height && _layoutSafe == safe) return;
            _layoutW = Screen.width;
            _layoutH = Screen.height;
            _layoutSafe = safe;
            Touch.Layout = LayoutForScreen(Touch.Layout != null && Touch.Layout.LeftHanded);
        }

        /// <summary>Switches between Classic and Alternate presets and persists to PlayerPrefs ("controls.preset").</summary>
        public void SetPreset(string presetName)
        {
            bool alternate = string.Equals(presetName, "Alternate", System.StringComparison.OrdinalIgnoreCase);
            Gamepad.Preset = alternate ? ControlPreset.Alternate() : ControlPreset.Classic();
            _lastPrefsPreset = Gamepad.Preset.Name;
            try
            {
                PlayerPrefs.SetString(PresetPrefKey, _lastPrefsPreset);
            }
            catch (System.Exception) { }
        }

        /// <summary>Loads the preset from PlayerPrefs ("controls.preset") and applies it.</summary>
        public void ReloadPresetFromPrefs()
        {
            try
            {
                string saved = PlayerPrefs.GetString(PresetPrefKey, "Classic");
                _lastPrefsPreset = string.IsNullOrEmpty(saved) ? "Classic" : saved;
                bool alternate = string.Equals(_lastPrefsPreset, "Alternate", System.StringComparison.OrdinalIgnoreCase);
                Gamepad.Preset = alternate ? ControlPreset.Alternate() : ControlPreset.Classic();
            }
            catch (System.Exception)
            {
                _lastPrefsPreset = "Classic";
                Gamepad.Preset = ControlPreset.Classic();
            }
        }

        private void SyncPresetIfPrefsChanged()
        {
            try
            {
                string saved = PlayerPrefs.GetString(PresetPrefKey, "Classic");
                if (string.IsNullOrEmpty(saved)) saved = "Classic";
                if (!string.Equals(saved, _lastPrefsPreset, System.StringComparison.OrdinalIgnoreCase))
                {
                    _lastPrefsPreset = saved;
                    bool alternate = string.Equals(saved, "Alternate", System.StringComparison.OrdinalIgnoreCase);
                    Gamepad.Preset = alternate ? ControlPreset.Alternate() : ControlPreset.Classic();
                }
            }
            catch (System.Exception) { }
        }

        /// <summary>True when a gamepad is connected; the touch overlay is hidden then.</summary>
        public static bool GamepadConnected => UnityEngine.InputSystem.Gamepad.current != null;

        /// <summary>True when this frame's input comes from the touchscreen (no pad, mobile player).</summary>
        private static bool TouchPath =>
            UnityEngine.InputSystem.Gamepad.current == null && Touchscreen.current != null && Application.isMobilePlatform;

        /// <summary>
        /// Samples the touchscreen for this rendered frame. Call once per frame, before the session advances.
        /// <paramref name="simAdvancing"/> false (paused, frozen, half/full time) cancels touches in progress and
        /// ignores fingers on the glass until they lift, so menu taps never reach the match.
        /// </summary>
        public void PollFrame(bool simAdvancing)
        {
            SyncPresetIfPrefsChanged();
            PollButtons(simAdvancing);
            if (!TouchPath)
            {
                _touchQueue.Reset();
                return;
            }
            if (!EnhancedTouchSupport.enabled) EnhancedTouchSupport.Enable();
            ReadTouches(_frameTouches);
            _touchQueue.PushFrame(_frameTouches);
            if (!simAdvancing) _touchQueue.CancelAll();
        }

        public ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx)
        {
            SyncPresetIfPrefsChanged();
            LastContext = ctx;
            ControlIntent intent;
            var pad = UnityEngine.InputSystem.Gamepad.current;
            if (pad != null)
            {
                UsingTouch = false;
                if (_padFrame != Time.frameCount) PollButtons(true); // PollFrame not called this frame
                intent = Gamepad.Tick(_padQueue.Drain(), ctx); // every press/release since the last tick, once
            }
            else if (TouchPath)
            {
                UsingTouch = true;
                RefreshTouchLayout();
                _touchQueue.Drain(_touches); // every edge since the last tick, exactly once
                intent = Touch.Tick(_touches, ctx);
            }
            else
            {
                // Desktop without a pad: keyboard mapped to a virtual gamepad. Touch overlay is still shown for mouse testing.
                UsingTouch = Touchscreen.current != null;
                if (_padFrame != Time.frameCount) PollButtons(true);
                GamepadFrame drained = _padQueue.Drain();
                if (drained.RightStick.SqrMagnitude < 0.01f && _pendingKeyboardFlick.SqrMagnitude > 0.01f)
                    drained.RightStick = _pendingKeyboardFlick;
                _pendingKeyboardFlick = default;
                intent = Gamepad.Tick(drained, ctx);
            }
            Last = intent;
            return intent;
        }

        /// <summary>
        /// Samples the gamepad (or the keyboard when no pad is connected) for this rendered frame into the edge queue.
        /// Not advancing: edges are discarded so menu presses never reach the match.
        /// </summary>
        private void PollButtons(bool simAdvancing)
        {
            // Once per frame: pushing the same wasPressedThisFrame twice would deliver the press twice.
            if (_padFrame == Time.frameCount)
            {
                if (!simAdvancing)
                {
                    _padQueue.DiscardEdges();
                    _pendingKeyboardFlick = default;
                }
                return;
            }
            _padFrame = Time.frameCount;
            var pad = UnityEngine.InputSystem.Gamepad.current;
            InputDevice device = pad != null ? pad : (TouchPath ? null : (InputDevice)Keyboard.current);
            if (!ReferenceEquals(device, _padDevice))
            {
                _padQueue.Reset();
                _pendingKeyboardFlick = default;
                _padDevice = device;
            }
            if (device == null) return;
            GamepadButton pressed, released;
            GamepadFrame state = pad != null
                ? ReadGamepad(pad, out pressed, out released)
                : ReadKeyboard(Keyboard.current, out pressed, out released);
            _padQueue.PushFrame(state, pressed, released);
            if (pad == null && state.RightStick.SqrMagnitude > 0.01f)
                _pendingKeyboardFlick = state.RightStick;
            if (!simAdvancing)
            {
                _padQueue.DiscardEdges();
                _pendingKeyboardFlick = default;
            }
        }

        private static void Edge(ButtonControl c, GamepadButton bit, ref GamepadButton pressed, ref GamepadButton released)
        {
            if (c == null) return;
            if (c.wasPressedThisFrame) pressed |= bit;
            if (c.wasReleasedThisFrame) released |= bit;
        }

        /// <summary>Held state plus this frame's press/release edges.</summary>
        public static GamepadFrame ReadGamepad(UnityEngine.InputSystem.Gamepad pad, out GamepadButton pressed, out GamepadButton released)
        {
            pressed = released = GamepadButton.None;
            Edge(pad.buttonSouth, GamepadButton.South, ref pressed, ref released);
            Edge(pad.buttonEast, GamepadButton.East, ref pressed, ref released);
            Edge(pad.buttonWest, GamepadButton.West, ref pressed, ref released);
            Edge(pad.buttonNorth, GamepadButton.North, ref pressed, ref released);
            Edge(pad.leftShoulder, GamepadButton.LeftShoulder, ref pressed, ref released);
            Edge(pad.rightShoulder, GamepadButton.RightShoulder, ref pressed, ref released);
            // Analog triggers: no Input System edges (its press point is 0.5); the edge queue infers them from the
            // sampled values with the resolver's 0.55 / 0.35 hysteresis, so both agree on held.
            Edge(pad.dpad.up, GamepadButton.DpadUp, ref pressed, ref released);
            Edge(pad.dpad.down, GamepadButton.DpadDown, ref pressed, ref released);
            Edge(pad.dpad.left, GamepadButton.DpadLeft, ref pressed, ref released);
            Edge(pad.dpad.right, GamepadButton.DpadRight, ref pressed, ref released);
            Edge(pad.leftStickButton, GamepadButton.LeftStickPress, ref pressed, ref released);
            Edge(pad.rightStickButton, GamepadButton.RightStickPress, ref pressed, ref released);
            Edge(pad.startButton, GamepadButton.Start, ref pressed, ref released);
            Edge(pad.selectButton, GamepadButton.Select, ref pressed, ref released);
            return ReadGamepad(pad);
        }

        /// <summary>Keyboard held state plus this frame's press/release edges (same mapping as <see cref="ReadKeyboard(Keyboard)"/>).</summary>
        public static GamepadFrame ReadKeyboard(Keyboard kb, out GamepadButton pressed, out GamepadButton released)
        {
            pressed = released = GamepadButton.None;
            if (kb == null) return default;
            Edge(kb.spaceKey, GamepadButton.South, ref pressed, ref released);
            Edge(kb.fKey, GamepadButton.East, ref pressed, ref released);
            Edge(kb.eKey, GamepadButton.West, ref pressed, ref released);
            Edge(kb.rKey, GamepadButton.North, ref pressed, ref released);
            Edge(kb.qKey, GamepadButton.LeftShoulder, ref pressed, ref released);
            Edge(kb.zKey, GamepadButton.RightShoulder, ref pressed, ref released);
            Edge(kb.escapeKey, GamepadButton.Start, ref pressed, ref released);
            Edge(kb.tabKey, GamepadButton.Select, ref pressed, ref released);
            Edge(kb.upArrowKey, GamepadButton.DpadUp, ref pressed, ref released);
            Edge(kb.downArrowKey, GamepadButton.DpadDown, ref pressed, ref released);
            Edge(kb.leftArrowKey, GamepadButton.DpadLeft, ref pressed, ref released);
            Edge(kb.rightArrowKey, GamepadButton.DpadRight, ref pressed, ref released);
            Edge(kb.cKey, GamepadButton.LeftTrigger, ref pressed, ref released);
            Edge(kb.leftShiftKey, GamepadButton.RightTrigger, ref pressed, ref released);
            GamepadFrame frame = ReadKeyboard(kb);
            // If I/J/K/L was tapped and released within a single render frame, still emit the flick vector.
            if (frame.RightStick.SqrMagnitude < 0.01f)
            {
                float frx = (kb.lKey.wasPressedThisFrame ? 1f : 0f) - (kb.jKey.wasPressedThisFrame ? 1f : 0f);
                float fry = (kb.iKey.wasPressedThisFrame ? 1f : 0f) - (kb.kKey.wasPressedThisFrame ? 1f : 0f);
                var flick = new ControlVec2(frx, fry);
                if (flick.SqrMagnitude > 1f) flick = flick.Normalized;
                frame.RightStick = flick;
            }
            return frame;
        }

        public static GamepadFrame ReadGamepad(UnityEngine.InputSystem.Gamepad pad)
        {
            GamepadButton b = GamepadButton.None;
            if (pad.buttonSouth.isPressed) b |= GamepadButton.South;
            if (pad.buttonEast.isPressed) b |= GamepadButton.East;
            if (pad.buttonWest.isPressed) b |= GamepadButton.West;
            if (pad.buttonNorth.isPressed) b |= GamepadButton.North;
            if (pad.leftShoulder.isPressed) b |= GamepadButton.LeftShoulder;
            if (pad.rightShoulder.isPressed) b |= GamepadButton.RightShoulder;
            if (pad.dpad.up.isPressed) b |= GamepadButton.DpadUp;
            if (pad.dpad.down.isPressed) b |= GamepadButton.DpadDown;
            if (pad.dpad.left.isPressed) b |= GamepadButton.DpadLeft;
            if (pad.dpad.right.isPressed) b |= GamepadButton.DpadRight;
            if (pad.leftStickButton.isPressed) b |= GamepadButton.LeftStickPress;
            if (pad.rightStickButton.isPressed) b |= GamepadButton.RightStickPress;
            if (pad.startButton.isPressed) b |= GamepadButton.Start;
            if (pad.selectButton.isPressed) b |= GamepadButton.Select;
            Vector2 l = pad.leftStick.ReadValue();
            Vector2 r = pad.rightStick.ReadValue();
            return new GamepadFrame(b, new ControlVec2(l.x, l.y), new ControlVec2(r.x, r.y))
            {
                LeftTrigger = pad.leftTrigger.ReadValue(),
                RightTrigger = pad.rightTrigger.ReadValue(),
            };
        }

        /// <summary>WASD move, IJKL right-stick skills, Arrows tactics, Shift sprint, Space pass, F shoot, R through/GK rush, E lob/cross, Q/Z shoulders, C jockey/shield.</summary>
        public static GamepadFrame ReadKeyboard(Keyboard kb)
        {
            if (kb == null) return default;
            float x = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
            float y = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
            var stick = new ControlVec2(x, y);
            if (stick.SqrMagnitude > 1f) stick = stick.Normalized;
            float rx = (kb.lKey.isPressed ? 1f : 0f) - (kb.jKey.isPressed ? 1f : 0f);
            float ry = (kb.iKey.isPressed ? 1f : 0f) - (kb.kKey.isPressed ? 1f : 0f);
            var rightStick = new ControlVec2(rx, ry);
            if (rightStick.SqrMagnitude > 1f) rightStick = rightStick.Normalized;
            GamepadButton b = GamepadButton.None;
            if (kb.spaceKey.isPressed) b |= GamepadButton.South;
            if (kb.fKey.isPressed) b |= GamepadButton.East;
            if (kb.eKey.isPressed) b |= GamepadButton.West;
            if (kb.rKey.isPressed) b |= GamepadButton.North;
            if (kb.qKey.isPressed) b |= GamepadButton.LeftShoulder;
            if (kb.zKey.isPressed) b |= GamepadButton.RightShoulder;
            if (kb.escapeKey.isPressed) b |= GamepadButton.Start;
            if (kb.tabKey.isPressed) b |= GamepadButton.Select;
            if (kb.upArrowKey.isPressed) b |= GamepadButton.DpadUp;
            if (kb.downArrowKey.isPressed) b |= GamepadButton.DpadDown;
            if (kb.leftArrowKey.isPressed) b |= GamepadButton.DpadLeft;
            if (kb.rightArrowKey.isPressed) b |= GamepadButton.DpadRight;
            return new GamepadFrame(b, stick, rightStick)
            {
                LeftTrigger = kb.cKey.isPressed ? 1f : 0f,
                RightTrigger = kb.leftShiftKey.isPressed ? 1f : 0f,
            };
        }

        /// <summary>
        /// This frame's touches from EnhancedTouch, which reports a touch that began (and even ended) within one
        /// frame as Began this frame and its end on the next, so no edge is lost between frames.
        /// </summary>
        public static void ReadTouches(List<TouchPoint> into)
        {
            into.Clear();
            float w = Mathf.Max(1, Screen.width), h = Mathf.Max(1, Screen.height);
            var active = ETouch.activeTouches;
            for (int i = 0; i < active.Count; i++)
            {
                var t = active[i];
                var phase = t.phase;
                if (phase == UnityEngine.InputSystem.TouchPhase.None) continue;
                Vector2 p = t.screenPosition;
                into.Add(new TouchPoint(t.touchId, new ControlVec2(p.x / w, p.y / h), MapPhase(phase)));
            }
        }

        private static ControlTouchPhase MapPhase(UnityEngine.InputSystem.TouchPhase p)
        {
            switch (p)
            {
                case UnityEngine.InputSystem.TouchPhase.Began: return ControlTouchPhase.Began;
                case UnityEngine.InputSystem.TouchPhase.Moved: return ControlTouchPhase.Moved;
                case UnityEngine.InputSystem.TouchPhase.Ended: return ControlTouchPhase.Ended;
                case UnityEngine.InputSystem.TouchPhase.Canceled: return ControlTouchPhase.Canceled;
                default: return ControlTouchPhase.Stationary;
            }
        }
    }
}
