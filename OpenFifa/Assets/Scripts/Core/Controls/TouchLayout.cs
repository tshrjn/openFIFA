using System;

namespace OpenFifa.Core
{
    /// <summary>One on-screen context button.</summary>
    public struct TouchButtonSpec
    {
        public TouchSlot Slot;
        /// <summary>Centre in normalised screen space (0..1 of width / height, origin bottom-left).</summary>
        public ControlVec2 Center;
        /// <summary>Visual radius as a fraction of screen height.</summary>
        public float Radius;

        public TouchButtonSpec(TouchSlot slot, ControlVec2 center, float radius)
        {
            Slot = slot;
            Center = center;
            Radius = radius;
        }
    }

    /// <summary>
    /// Touch layout for iPad and iPhone. Sizes are fractions of screen height so a button is the same physical size on
    /// 4:3 and 3:2 screens; button positions are defined as offsets from the bottom-right corner of the safe area in
    /// height units and converted to normalised coordinates for the given aspect (width / height, landscape).
    /// On iPhones (about 2.17:1) the safe area keeps buttons clear of the Dynamic Island / notch and the home indicator.
    /// </summary>
    public sealed class TouchLayout
    {
        // Offsets from the bottom-right corner in screen-height units: (from right, from bottom, radius).
        private static readonly float[,] Cluster =
        {
            // Slot order: Primary, Strike, Through, Sprint
            { 0.32f, 0.12f, 0.070f },
            { 0.16f, 0.22f, 0.085f },
            { 0.13f, 0.43f, 0.065f },
            { 0.37f, 0.31f, 0.065f },
        };

        private static readonly TouchSlot[] ClusterSlots =
        {
            TouchSlot.Primary, TouchSlot.Strike, TouchSlot.Through, TouchSlot.Sprint,
        };

        /// <summary>Screen width / height.</summary>
        public float Aspect { get; private set; }
        public bool LeftHanded { get; private set; }
        /// <summary>Area where a touch spawns the floating stick (normalised).</summary>
        public ControlRect StickZone { get; private set; }
        /// <summary>Stick travel radius as a fraction of screen height.</summary>
        public float StickRadius { get; private set; } = 0.11f;
        /// <summary>Stick dead zone as a fraction of the stick radius.</summary>
        public float StickDeadZone { get; private set; } = 0.12f;
        /// <summary>Finger travel (fraction of height) on a button that counts as a swipe rather than a tap.</summary>
        public float SwipeMinDistance { get; private set; } = 0.05f;
        /// <summary>Hit area multiplier over the visual radius.</summary>
        public float HitSlop { get; private set; } = 1.15f;
        public TouchButtonSpec[] Buttons { get; private set; }
        /// <summary>The safe area the layout was built for (normalised). Full screen unless built with <see cref="ForScreen"/>.</summary>
        public ControlRect SafeArea { get; private set; } = new ControlRect(0f, 0f, 1f, 1f);

        public static TouchLayout IPad4x3(bool leftHanded = false) => ForAspect(4f / 3f, leftHanded);
        public static TouchLayout IPad3x2(bool leftHanded = false) => ForAspect(1.5f, leftHanded);

        /// <summary>Builds the layout for any landscape aspect with no safe-area insets (iPads range from 4:3 = 1.33 to about 1.52).</summary>
        public static TouchLayout ForAspect(float aspect, bool leftHanded = false)
        {
            if (aspect < 1f) aspect = 1f;
            return Build(aspect, new ControlRect(0f, 0f, 1f, 1f), leftHanded);
        }

        /// <summary>
        /// Builds the layout for a screen in pixels and its safe area in pixels (origin bottom-left, as Unity's
        /// <c>Screen.safeArea</c>). Buttons stay inside the safe area; the stick zone still reaches the screen edges.
        /// An empty or invalid safe area falls back to the full screen.
        /// </summary>
        public static TouchLayout ForScreen(float width, float height, float safeX, float safeY, float safeWidth, float safeHeight, bool leftHanded = false)
        {
            if (height <= 0f || width <= 0f) return ForAspect(4f / 3f, leftHanded);
            float aspect = width / height;
            if (aspect < 1f) return ForAspect(aspect, leftHanded);
            var safe = new ControlRect(
                Clamp01(safeX / width), Clamp01(safeY / height),
                Clamp01((safeX + safeWidth) / width), Clamp01((safeY + safeHeight) / height));
            // Ignore a safe area that is empty, NaN or would leave less than half the screen (bad data, not a real device).
            if (!(safe.XMax - safe.XMin >= 0.5f && safe.YMax - safe.YMin >= 0.5f)) safe = new ControlRect(0f, 0f, 1f, 1f);
            return Build(aspect, safe, leftHanded);
        }

        private static TouchLayout Build(float aspect, ControlRect safe, bool leftHanded)
        {
            // Handedness mirrors the whole layout, so mirror the safe area into right-handed space first.
            var s = leftHanded ? safe.MirroredX() : safe;
            var buttons = new TouchButtonSpec[ClusterSlots.Length];
            for (int i = 0; i < ClusterSlots.Length; i++)
            {
                float x = s.XMax - Cluster[i, 0] / aspect;
                float y = s.YMin + Cluster[i, 1];
                if (leftHanded) x = 1f - x;
                buttons[i] = new TouchButtonSpec(ClusterSlots[i], new ControlVec2(x, y), Cluster[i, 2]);
            }
            // The stick zone is an invisible spawn area, so it still reaches the outer and bottom screen edges; only its
            // inner edges follow the safe area. (IosBuild defers the bottom-edge home gesture on iPhone + iPad exports.)
            var zone = new ControlRect(0f, 0f, s.XMin + 0.40f, s.YMin + 0.80f);
            return new TouchLayout
            {
                Aspect = aspect,
                LeftHanded = leftHanded,
                StickZone = leftHanded ? zone.MirroredX() : zone,
                Buttons = buttons,
                SafeArea = safe,
            };
        }

        /// <summary>Touch pause button: drawn diameter and centre inset from the safe area's top-right corner (720-line HUD units).</summary>
        public const float PauseButtonSize = 44f, PauseButtonInset = 38f;

        /// <summary>Apple's minimum touch target (44 pt) in inches; an iPhone point is 1/153 inch.</summary>
        public const float MinTargetInches = 44f / 153f;

        /// <summary>
        /// Hit area of the touch pause button in HUD units, origin top-left (as IMGUI). It covers the drawn button and grows
        /// to <see cref="MinTargetInches"/> on iPhones, where the drawn button is only about 24 pt, staying inside the safe
        /// area's top and right edges. An unknown <paramref name="dpi"/> (0) keeps the drawn size.
        /// </summary>
        public static ControlRect PauseHitArea(ControlRect safe, float width, float height, float dpi, float pixelsPerUnit)
        {
            float size = PauseButtonSize;
            if (dpi > 0f && pixelsPerUnit > 0f)
            {
                float min = MinTargetInches * dpi / pixelsPerUnit;
                if (min > size) size = min;
            }
            float inset = size * 0.5f > PauseButtonInset ? size * 0.5f : PauseButtonInset;
            float x = safe.XMax * width - inset, y = (1f - safe.YMax) * height + inset;
            return new ControlRect(x - size * 0.5f, y - size * 0.5f, x + size * 0.5f, y + size * 0.5f);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        public TouchButtonSpec GetButton(TouchSlot slot)
        {
            for (int i = 0; i < Buttons.Length; i++)
                if (Buttons[i].Slot == slot) return Buttons[i];
            return default;
        }

        /// <summary>Converts a normalised screen delta to height units (so X and Y are the same physical scale).</summary>
        public ControlVec2 ToHeightUnits(ControlVec2 normalisedDelta) => new ControlVec2(normalisedDelta.X * Aspect, normalisedDelta.Y);

        /// <summary>Distance in height units between two normalised points.</summary>
        public float Distance(ControlVec2 a, ControlVec2 b) => ToHeightUnits(a - b).Magnitude;

        /// <summary>The button under a touch (nearest within its hit radius), or <see cref="TouchSlot.None"/>.</summary>
        public TouchSlot HitTest(ControlVec2 pos)
        {
            TouchSlot best = TouchSlot.None;
            float bestRatio = float.MaxValue;
            for (int i = 0; i < Buttons.Length; i++)
            {
                float d = Distance(pos, Buttons[i].Center);
                float ratio = d / (Buttons[i].Radius * HitSlop);
                if (ratio <= 1f && ratio < bestRatio)
                {
                    bestRatio = ratio;
                    best = Buttons[i].Slot;
                }
            }
            return best;
        }

        /// <summary>Classifies finger travel on a button. Travel is in normalised screen units.</summary>
        public TouchGesture Classify(ControlVec2 normalisedTravel)
        {
            ControlVec2 d = ToHeightUnits(normalisedTravel);
            if (d.Magnitude < SwipeMinDistance) return TouchGesture.Tap;
            if (Math.Abs(d.Y) >= Math.Abs(d.X)) return d.Y > 0f ? TouchGesture.SwipeUp : TouchGesture.SwipeDown;
            return d.X > 0f ? TouchGesture.SwipeRight : TouchGesture.SwipeLeft;
        }
    }
}
