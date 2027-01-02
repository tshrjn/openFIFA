// SPDX-License-Identifier: AGPL-3.0-or-later
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// Enlarges the interactive menu canvas on small handheld screens (iPhone) and lets the menus scroll vertically.
    /// It sits between the canvas's <see cref="SafeAreaRoot"/> and the screens: the screens are built under
    /// <see cref="Content"/>. On a screen where <see cref="MenuScale.ForScreen"/> returns 1 (iPad, Mac, desktop, external
    /// display) the content stretches over the safe area exactly as before and the scroll view and mask are disabled,
    /// so nothing changes there. When the factor is above 1, the canvas reference height shrinks by that factor and, on
    /// scrollable screens (menus, pause, half/full time), the content keeps its full 720-unit design layout and scrolls.
    /// Controller/keyboard focus scrolls the selected control into view.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public sealed class MenuScrollRoot : MonoBehaviour
    {
        private const float RevealMargin = 12f;

        private CanvasScaler _scaler;
        private Canvas _canvas;
        private RectTransform _viewport;
        private ScrollRect _scroll;
        private RectMask2D _mask;
        private Vector2Int _scaledFor = new Vector2Int(-1, -1);
        private Rect _safeFor;
        private int _scaledDisplay = -1;
        private bool _scrollable = true;
        private float _appliedViewportHeight = -1f;
        private GameObject _lastSelected;

        public RectTransform Content { get; private set; }

        /// <summary>Current menu canvas factor (1 = design size).</summary>
        public float Scale { get; private set; } = 1f;

        /// <summary>True when the current screen is taller than the viewport and can be scrolled.</summary>
        public bool IsScrolling => _scroll != null && _scroll.enabled;

        public static MenuScrollRoot Create(RectTransform safeRoot, Canvas canvas)
        {
            var viewport = EaFcTheme.MakeStretch(safeRoot, "MenuViewport");
            var root = viewport.gameObject.AddComponent<MenuScrollRoot>();
            root.Init(canvas);
            return root;
        }

        private void Init(Canvas canvas)
        {
            _canvas = canvas;
            _scaler = canvas != null ? canvas.GetComponent<CanvasScaler>() : null;
            _viewport = (RectTransform)transform;

            Content = EaFcTheme.MakeStretch(_viewport, "MenuContent");

            _mask = gameObject.AddComponent<RectMask2D>();
            _scroll = gameObject.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.inertia = true;
            _scroll.scrollSensitivity = 24f;
            _scroll.viewport = _viewport;
            _scroll.content = Content;

            Refresh(force: true);
        }

        /// <summary>
        /// Called on every screen change. Scrollable screens keep the design height (and start at the top); others
        /// (in-match, replay) stretch over the safe area so bottom-anchored bars stay on screen.
        /// </summary>
        public void SetScrollable(bool scrollable)
        {
            _scrollable = scrollable;
            _lastSelected = null;
            ApplyLayout(force: true);
            ScrollToTop();
        }

        public void ScrollToTop()
        {
            if (Content == null) return;
            if (_scroll != null) _scroll.velocity = Vector2.zero;
            if (IsScrolling) Content.anchoredPosition = new Vector2(0f, 0f);
        }

        private void LateUpdate()
        {
            Refresh(force: false);
            RevealSelection();
        }

        private void Refresh(bool force)
        {
            if (_canvas == null) return;
            // UnityEngine.Device.* equals Screen/Application in players and follows the Device Simulator in the editor.
            var screen = new Vector2Int(UnityEngine.Device.Screen.width, UnityEngine.Device.Screen.height);
            var safe = UnityEngine.Device.Screen.safeArea;
            int display = _canvas.targetDisplay;
            if (force || screen != _scaledFor || safe != _safeFor || display != _scaledDisplay)
            {
                _scaledFor = screen;
                _safeFor = safe;
                _scaledDisplay = display;
                var sim = HandheldSimulation.Current; // review-only: -simHandheldDpi / -simSafeInsetX
                float dpi = sim.Active ? sim.Dpi : UnityEngine.Device.Screen.dpi;
                bool handheld = sim.Active || UnityEngine.Device.Application.isMobilePlatform;
                float safeWidth = safe.width;
                if (sim.Active) HandheldSimulation.SafeX(screen.x, sim.SafeInsetX, out _, out safeWidth);
                Scale = display == 0
                    ? MenuScale.ForScreen(screen.x, screen.y, dpi, handheld, safeWidth)
                    : 1f;
                if (_scaler != null)
                {
                    float refH = HudScale.ReferenceHeight(MenuScale.DesignHeight, Scale);
                    _scaler.referenceResolution = new Vector2(1280f * refH / MenuScale.DesignHeight, refH);
                }
                force = true;
            }
            ApplyLayout(force);
        }

        private void ApplyLayout(bool force)
        {
            if (Content == null) return;
            float viewportHeight = _viewport.rect.height;
            if (!force && Mathf.Approximately(viewportHeight, _appliedViewportHeight)) return;
            _appliedViewportHeight = viewportHeight;

            float contentHeight = _scrollable ? MenuScale.ContentHeight(viewportHeight, Scale) : viewportHeight;
            bool scroll = _scrollable && contentHeight > viewportHeight + 0.5f;
            if (scroll)
            {
                Content.anchorMin = new Vector2(0f, 1f);
                Content.anchorMax = new Vector2(1f, 1f);
                Content.pivot = new Vector2(0.5f, 1f);
                Content.sizeDelta = new Vector2(0f, contentHeight);
                float maxOffset = contentHeight - viewportHeight;
                Content.anchoredPosition = new Vector2(0f, Mathf.Clamp(Content.anchoredPosition.y, 0f, maxOffset));
            }
            else
            {
                // Identical to the screens being parented straight to the safe-area root.
                Content.anchorMin = Vector2.zero;
                Content.anchorMax = Vector2.one;
                Content.pivot = new Vector2(0.5f, 0.5f);
                Content.anchoredPosition = Vector2.zero;
                Content.offsetMin = Content.offsetMax = Vector2.zero;
            }
            _scroll.enabled = scroll;
            _mask.enabled = scroll;
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        private void RevealSelection()
        {
            var es = EventSystem.current;
            var selected = es != null ? es.currentSelectedGameObject : null;
            if (selected == _lastSelected) return;
            _lastSelected = selected;
            if (!IsScrolling || selected == null || !selected.transform.IsChildOf(Content)) return;
            if (!(selected.transform is RectTransform item)) return;

            item.GetWorldCorners(Corners);
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                float y = Content.InverseTransformPoint(Corners[i]).y;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
            // Content's pivot is its top edge, so local y is 0 at the top and negative below it.
            float offset = MenuScale.RevealOffset(Content.anchoredPosition.y, _viewport.rect.height, Content.rect.height,
                -maxY, -minY, RevealMargin);
            _scroll.velocity = Vector2.zero;
            Content.anchoredPosition = new Vector2(0f, offset);
        }
    }
}
