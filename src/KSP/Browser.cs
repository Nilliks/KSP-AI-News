using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KerbalNews.Web;
using KSP.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KerbalNews.KSP
{
    /// <summary>
    /// The in-game web browser. Pages come from Sites (HTML + CSS files under GameData/KerbalNews/Sites),
    /// are laid out by the core Layout engine, and are drawn here with uGUI and TextMeshPro, so text stays
    /// sharp at any resolution. Opened from the toolbar in every game scene.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.AllGameScenes, false)]
    public partial class Browser : MonoBehaviour
    {
        // Remembered across scenes.
        static bool visible;
        static Vector2 winPos = new Vector2(120, 70);    // canvas units, from the top-left
        static Vector2 winSize = new Vector2(1000, 680);
        static string url = Sites.Home;
        static readonly List<string> back = new List<string>(), forward = new List<string>();
        static readonly Dictionary<string, float> scrollMemory = new Dictionary<string, float>();

        const float TitleH = 30, BarH = 40, StatusH = 24, BarW = 16, Edge = 5, Corner = 18, TopCorner = 8;
        const float WheelStep = 110;   // canvas units per wheel notch
        float scrollTargetY, scrollTargetX, lastResizeDrag, nextResizeRender;
        bool smoothing;
        Scrollbar vBar, hBar;
        const string HoverLock = "KerbalNewsBrowserHover", TypeLock = "KerbalNewsBrowserTyping";

        ApplicationLauncherButton button;
        GameObject canvasGo;
        Canvas canvas;
        CanvasScaler scaler;
        RectTransform windowRt, viewportRt, contentRt;
        ScrollRect scroll;
        Image pageBg;
        TMP_InputField address;
        TextMeshProUGUI titleText, statusText, measurer, windowTitle;
        DragHandler titleDrag;
        TMP_InputField[] chromeFields = new TMP_InputField[0];

        PageResult page;
        PageLayout layout;
        readonly List<GameObject> pageObjects = new List<GameObject>();
        readonly Dictionary<string, TMP_InputField> fields = new Dictionary<string, TMP_InputField>();
        readonly List<TMP_InputField> unnamedFields = new List<TMP_InputField>();
        readonly Dictionary<int, List<KeyValuePair<Image, RectItem>>> linkRects = new Dictionary<int, List<KeyValuePair<Image, RectItem>>>();
        readonly Dictionary<int, List<KeyValuePair<TextMeshProUGUI, TextItem>>> linkTexts = new Dictionary<int, List<KeyValuePair<TextMeshProUGUI, TextItem>>>();
        int hoverLink = -1;
        bool dirty, wantRender, softRender;
        float nextEngRender;
        float lastWidth, nextStatus;
        string renderedUrl;

        static NewsSystem Sys { get { return NewsSystem.Instance; } }
        static Sites Sites { get { return Sys != null ? Sys.Sites : null; } }

        // ------------------------------------------------------------------ lifecycle

        public static Browser Instance { get; private set; }

        /// <summary>Opens the window on a page (used by the self-test).</summary>
        public void Open(string to)
        {
            Show();
            if (canvasGo == null) return;
            Navigate(to);
        }

        /// <summary>Scrolls to a fraction of the page, 0 = top, 1 = bottom (self-test).</summary>
        public void ScrollTo(float f)
        {
            if (layout == null) return;
            smoothing = false;
            contentRt.anchoredPosition = new Vector2(0, MaxY * Mathf.Clamp(f, 0, 1));
        }

        // Self-test hooks: the same paths the mouse takes.
        float pendingWheel;
        public void Wheel(float notches) { pendingWheel += notches; }
        public float ScrollY { get { return contentRt != null ? contentRt.anchoredPosition.y : 0; } }
        public float ScrollbarValue { get { return vBar != null ? vBar.value : -1; } }
        public float PageWidth { get { return lastWidth; } }
        public Vector2 WindowSize { get { return winSize; } }
        public Vector2 WindowPos { get { return winPos; } }
        public void ResizeForTest(Vector2 d, int dx, int dy) { ResizeBy(d, dx, dy); }
        /// <summary>Self-test: drags the title bar by this many screen pixels, through its real drag handler.</summary>
        public void DragTitleForTest(Vector2 d) { if (titleDrag != null && titleDrag.OnDragged != null) { titleDrag.OnDragged(d); SaveWindow(); } }
        public void SetWindowForTest(Vector2 pos, Vector2 size) { winPos = pos; winSize = size; ClampWindow(); }

        /// <summary>Hides the window for a screenshot. Returns true if it was showing.</summary>
        public bool HideForCapture(bool hide)
        {
            if (canvasGo == null) return false;
            if (hide) { bool was = canvasGo.activeSelf; canvasGo.SetActive(false); return was; }
            canvasGo.SetActive(visible);
            return true;
        }

        public PageLayout CurrentLayout { get { return layout; } }
        public PageResult CurrentPage { get { return page; } }

        /// <summary>Runs a page action the way a click would (self-test).</summary>
        public void Act(string action, Dictionary<string, string> typed)
        {
            if (typed != null) foreach (var kv in typed) { TMP_InputField f; if (fields.TryGetValue(kv.Key, out f)) f.text = kv.Value; }
            RunAction(action);
        }

        void Awake() { Instance = this; }

        void Start()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
            GameEvents.onGUIApplicationLauncherUnreadifying.Add(RemoveButton);
            if (ApplicationLauncher.Ready) AddButton();
            if (Sys != null)
            {
                Sys.Engine.ArticlesPublished += OnPublished;
                Sys.Engine.CommunityChanged += MarkDirty;
                Sys.Engine.StreamChanged += OnStreamChanged;
                Sys.Sites.Changed += MarkDirty;
            }
            if (visible) Show();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
            GameEvents.onGUIApplicationLauncherUnreadifying.Remove(RemoveButton);
            RemoveButton(GameScenes.MAINMENU);
            if (Sys != null)
            {
                Sys.Engine.ArticlesPublished -= OnPublished;
                Sys.Engine.CommunityChanged -= MarkDirty;
                Sys.Engine.StreamChanged -= OnStreamChanged;
                Sys.Sites.Changed -= MarkDirty;
            }
            InputLockManager.RemoveControlLock(HoverLock);
            InputLockManager.RemoveControlLock(TypeLock);
            InputLockManager.RemoveControlLock(SelectLock);
            if (canvasGo != null) Destroy(canvasGo);
        }

        void OnPublished(List<Article> fresh) { MarkDirty(); }

        bool streamDirty;
        float nextStreamRender;
        /// <summary>Chat arrives a line at a time; redraw the live page at most once a second.</summary>
        void OnStreamChanged() { if (url.StartsWith(Sites.LiveHost)) streamDirty = true; }
        /// <summary>The page is on screen: open and not shrunk to the small widget.</summary>
        public bool Showing { get { return visible && !minimized; } }
        public bool Minimized { get { return visible && minimized; } }
        public string Url { get { return url; } }
        void MarkDirty() { dirty = true; arrived = true; }

        void AddButton()
        {
            if (button != null || ApplicationLauncher.Instance == null) return;
            var icon = GameDatabase.Instance.GetTexture("KerbalNews/Icons/button", false);
            button = ApplicationLauncher.Instance.AddModApplication(Show, ButtonOff, null, null, null, null,
                ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW |
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH | ApplicationLauncher.AppScenes.TRACKSTATION,
                icon ?? new Texture2D(38, 38, TextureFormat.ARGB32, false));
            if (visible) button.SetTrue(false);
        }

        /// <summary>The toolbar button was clicked while lit. If the window is shrunk to the small widget, that click
        /// brings it back (the button stays lit) instead of hiding it, so one click always opens the window.</summary>
        void ButtonOff()
        {
            if (visible && minimized) { Restore(); if (button != null) button.SetTrue(false); return; }
            Hide();
        }

        void RemoveButton(GameScenes s)
        {
            if (button != null && ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveModApplication(button);
            button = null;
        }

        void Show()
        {
            if (Sys == null || !Sys.HasGame) return;
            visible = true;
            // Opened some other way (F8, the self-test): light the toolbar button too, or its next click would only
            // switch it on and do nothing, and it would take a second click to close.
            if (button != null) button.SetTrue(false);
            if (canvasGo == null) Build();
            canvasGo.SetActive(true);
            if (minimized) Restore();
            wantRender = true;
        }

        void Hide()
        {
            visible = false;
            CloseSpellMenu();
            if (canvasGo != null) canvasGo.SetActive(false);
            InputLockManager.RemoveControlLock(HoverLock);
            InputLockManager.RemoveControlLock(TypeLock);
            InputLockManager.RemoveControlLock(SelectLock);
        }

        void Close()
        {
            Hide();
            if (button != null) button.SetFalse(false);
        }

        public static float Scale
        {
            get
            {
                var g = NewsSystem.Settings;
                if (g != null && g.UiScale > 0.4f) return g.UiScale;
                // Auto: 1x at 1080p, 2x at 4K, times KSP's own UI scale.
                return Mathf.Max(1f, Screen.height / 1080f) * GameSettings.UI_SCALE;
            }
        }

        void Update()
        {
            if (!visible || canvasGo == null) return;
            if (Sys == null || !Sys.HasGame) { Hide(); return; }
            if (minimized) { UpdateMini(); return; }
            if (Math.Abs(scaler.scaleFactor - Scale) > 0.001f) { scaler.scaleFactor = Scale; ClampWindow(); wantRender = true; }
            if (fullScreen) FitFullScreen();

            float width = viewportRt.rect.width;
            if (Math.Abs(Zoom - zoom) > 0.001f) wantRender = true;
            if (Math.Abs(width - lastWidth) > 1f)
            {
                // While a resize drag is going on, re-flow a few times a second instead of every frame.
                bool dragging = Time.realtimeSinceStartup - lastResizeDrag < 0.3f;
                if (!dragging || Time.realtimeSinceStartup > nextResizeRender) { wantRender = true; nextResizeRender = Time.realtimeSinceStartup + 0.12f; }
            }
            bool typing = fields.Values.Any(f => f != null && f.isFocused) || chromeFields.Any(f => f != null && f.isFocused);
            if (streamDirty && Time.realtimeSinceStartup > nextStreamRender) { streamDirty = false; dirty = true; nextStreamRender = Time.realtimeSinceStartup + 1f; }
            // Live pages refresh when news arrives; never while the player is typing into the page.
            // The engineering page shows live craft data, so it refreshes every few seconds.
            if (url.StartsWith(Sites.EngineeringHost) && Time.realtimeSinceStartup > nextEngRender) { nextEngRender = Time.realtimeSinceStartup + 3f; dirty = true; }
            // Never rebuild the page under a mouse button that's held down: the button being clicked would be destroyed
            // between press and release and the click lost. Live pages redraw every second, so this ate clicks on Hold.
            bool pressing = Input.GetMouseButton(0);
            // A page refreshing itself (news arrived, a live page's clock) is a soft redraw: it is only torn down and rebuilt
            // when its shape changed. Anything the player did (navigate, resize, zoom) is a full one.
            // The caret being in a chat box must not hold an answer back: the box keeps the keyboard after a send. Redraws
            // that are only a page's clock (the stream, live craft data) still wait until the player stops typing.
            LiveRefocus();
            if (dirty && (!typing || arrived && CanRedrawWhileTyping()) && !pressing && !SpellMenuOpen) { dirty = false; arrived = false; softRender = true; }
            if (wantRender && width > 10) { wantRender = false; softRender = false; Render(true); }
            else if (softRender && width > 10) { softRender = false; SoftRenderKeepingCaret(); }
            LoadWaitingImages();

            foreach (var f in fields.Values.Concat(chromeFields)) ResetFieldScroll(f);
            HideOffscreenFields();

            if (Time.realtimeSinceStartup > nextStatus) { nextStatus = Time.realtimeSinceStartup + 0.5f; UpdateStatus(); }

            bool over = RectTransformUtility.RectangleContainsScreenPoint(windowRt, Input.mousePosition, null);
            ScrollInput(over && RectTransformUtility.RectangleContainsScreenPoint(viewportRt, Input.mousePosition, null), over && !typing);
            SelectionInput(over, typing);
            SpellingUpdate();
            if (over) InputLockManager.SetControlLock(ControlTypes.CAMERACONTROLS | ControlTypes.KSC_ALL | ControlTypes.EDITOR_SOFT_LOCK | ControlTypes.TRACKINGSTATION_ALL, HoverLock);
            else InputLockManager.RemoveControlLock(HoverLock);
            // Typing must not stage the rocket or warp time.
            if (typing) InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT | ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.STAGING | ControlTypes.TIMEWARP | ControlTypes.MAP | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.PAUSE | ControlTypes.CAMERACONTROLS | ControlTypes.MISC, TypeLock);
            else InputLockManager.RemoveControlLock(TypeLock);
        }

        /// <summary>
        /// A field laid out while still zero-width scrolls its text as if the box were tiny, showing only the end
        /// ("e/a2"). When nobody is typing in it, put the text back at the start.
        /// </summary>
        static void ResetFieldScroll(TMP_InputField f)
        {
            if (f == null || f.isFocused) return;
            foreach (var g in new Graphic[] { f.textComponent, f.placeholder })
            {
                if (g == null) continue;
                var rt = g.rectTransform;
                if (rt.anchoredPosition.x * rt.anchoredPosition.x + rt.anchoredPosition.y * rt.anchoredPosition.y > 0.01f || rt.offsetMin.x != 0 || rt.offsetMax.x != 0)
                    Stretch(rt, 0, 0, 0, 0);
            }
        }

        /// <summary>
        /// Typing boxes scrolled out of the page view are switched off. TextMeshPro's input field opts its text out of
        /// the scroll area's culling, so a box above or below the view still drew its text over the game, outside the
        /// window (seen with the engineering page's Mission box after scrolling down the chat). A box being typed in stays.
        /// </summary>
        void HideOffscreenFields()
        {
            if (contentRt == null || viewportRt == null || zoom <= 0) return;
            float top = contentRt.anchoredPosition.y / zoom, bottom = top + viewportRt.rect.height / zoom;
            float left = -contentRt.anchoredPosition.x / zoom, right = left + viewportRt.rect.width / zoom;
            foreach (var f in fields.Values.Concat(unnamedFields))
            {
                if (f == null || f.isFocused) continue;
                var rt = (RectTransform)f.transform;
                float fy = -rt.anchoredPosition.y, fx = rt.anchoredPosition.x;
                bool onScreen = fy + rt.sizeDelta.y > top && fy < bottom && fx + rt.sizeDelta.x > left && fx < right;
                if (f.gameObject.activeSelf != onScreen) f.gameObject.SetActive(onScreen);
            }
        }

        void UpdateStatus()
        {
            var e = Sys.Engine;
            var g = NewsSystem.Settings;
            string s = (g.CanCallAi ? g.Preset.Name + " / " + g.WriterModel : "Offline templates") + "  ·  " + e.Status;
            if (e.PendingCount > 0) s += "  ·  " + e.PendingCount + " stories in the works";
            if (e.CommunityStatus != "" && e.State.CommunityJobs.Count > 0) s += "  ·  " + e.CommunityStatus;
            if (e.LastError != "") s += "  ·  <color=#ff8a80>" + TextItem.Escape(e.LastError.Length > 100 ? e.LastError.Substring(0, 100) + "..." : e.LastError) + "</color>";
            statusText.text = s;
            int unread = e.UnreadCount(Sites.Now());
            titleText.text = (unread > 0 ? "(" + unread + ") " : "") + TextItem.Escape(page != null ? page.Title : "Kerbal News Network");
            if (windowTitle != null) windowTitle.text = "Kerbal News Network" + (page != null && page.Title != "" ? "  -  " + TextItem.Escape(page.Title) : "");
        }

        // ------------------------------------------------------------------ chrome

        static GameObject New(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            // TextMeshPro swaps a 100x100 rect for its own default size when it is added; start from nothing instead.
            go.GetComponent<RectTransform>().sizeDelta = Vector2.zero;
            return go;
        }

        static RectTransform Rt(GameObject go) { return go.GetComponent<RectTransform>(); }

        static void Stretch(RectTransform rt, float left, float top, float right, float bottom)
        {
            rt.anchorMin = new Vector2(0, 0);
            rt.anchorMax = new Vector2(1, 1);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        static void TopLeft(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = new Vector2(0, 1);
            rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
        }

        static Color Col(string hex, Color def)
        {
            Color c;
            return hex != null && ColorUtility.TryParseHtmlString(hex, out c) ? c : def;
        }

        void Build()
        {
            canvasGo = new GameObject("KerbalNewsBrowser", typeof(RectTransform));
            DontDestroyOnLoad(canvasGo);
            canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 400;
            scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = Scale;
            canvasGo.AddComponent<GraphicRaycaster>();

            var saved = NewsSystem.Settings != null ? NewsSystem.Settings.BrowserRect : null;
            if (saved != null && saved.Length == 4) { winPos = new Vector2(saved[0], saved[1]); winSize = new Vector2(saved[2], saved[3]); }
            var win = New("Window", canvasGo.transform);
            windowRt = Rt(win);
            TopLeft(windowRt, winPos.x, winPos.y, winSize.x, winSize.y);
            var frame = win.AddComponent<Image>();
            frame.color = Col("#23272e", Color.black);

            // Title bar: grab it anywhere to move the window, like a desktop window. The close button lives here.
            var tb = New("TitleBar", win.transform);
            var tbRt = Rt(tb);
            tbRt.anchorMin = new Vector2(0, 1); tbRt.anchorMax = new Vector2(1, 1); tbRt.pivot = new Vector2(0.5f, 1);
            tbRt.anchoredPosition = Vector2.zero; tbRt.sizeDelta = new Vector2(0, TitleH);
            var tbImg = tb.AddComponent<Image>();
            tbImg.color = Col("#181b20", Color.black);
            var tbHover = tb.AddComponent<ClickHandler>();
            tbHover.Target = tbImg; tbHover.Normal = tbImg.color; tbHover.Hover = Col("#20242b", Color.black);
            tbHover.OnClick = TitleClicked;   // double-click the title bar to go full screen and back
            titleDrag = tb.AddComponent<DragHandler>();
            titleDrag.OnBegin = LeaveFullScreenByDrag;
            titleDrag.OnDragged = d => { winPos += new Vector2(d.x, -d.y) / Scale; ClampWindow(); };
            titleDrag.OnEnded = SaveWindow;
            var grip = New("Grip", tb.transform);
            var gripText = Label(grip, 15, "#6b7480", true);
            gripText.text = "::::";
            gripText.raycastTarget = false;
            Stretch(Rt(grip), 10, 0, 0, 0);
            Rt(grip).anchorMax = new Vector2(0, 1); Rt(grip).sizeDelta = new Vector2(30, 0);
            var wt = New("WindowTitle", tb.transform);
            windowTitle = Label(wt, 15, "#c9d1d9", true);
            windowTitle.text = "Kerbal News Network";
            windowTitle.raycastTarget = false;
            windowTitle.overflowMode = TextOverflowModes.Ellipsis;
            windowTitle.enableWordWrapping = false;
            Stretch(Rt(wt), 40, 0, 126, 0);
            var closeGo = MakeButton(tb.transform, "close", Close);
            var cRt = Rt(closeGo);
            cRt.anchorMin = new Vector2(1, 0.5f); cRt.anchorMax = new Vector2(1, 0.5f); cRt.pivot = new Vector2(1, 0.5f);
            cRt.anchoredPosition = new Vector2(-4, 0); cRt.sizeDelta = new Vector2(36, 24);
            var maxGo = MakeButton(tb.transform, "maximize", ToggleFullScreen);
            var xRt = Rt(maxGo);
            xRt.anchorMin = new Vector2(1, 0.5f); xRt.anchorMax = new Vector2(1, 0.5f); xRt.pivot = new Vector2(1, 0.5f);
            xRt.anchoredPosition = new Vector2(-44, 0); xRt.sizeDelta = new Vector2(36, 24);
            fullIcon = maxGo.GetComponent<Image>().GetComponentInChildren<RawImage>();
            UpdateFullIcon();
            var minGo = MakeButton(tb.transform, "minimize", Minimize);
            var mRt = Rt(minGo);
            mRt.anchorMin = new Vector2(1, 0.5f); mRt.anchorMax = new Vector2(1, 0.5f); mRt.pivot = new Vector2(1, 0.5f);
            mRt.anchoredPosition = new Vector2(-84, 0); mRt.sizeDelta = new Vector2(36, 24);
            BuildMini();

            // Toolbar: back, forward, reload, home, address, text size. Dragging its empty parts moves the window too.
            var bar = New("Toolbar", win.transform);
            var barRt = Rt(bar);
            barRt.anchorMin = new Vector2(0, 1); barRt.anchorMax = new Vector2(1, 1); barRt.pivot = new Vector2(0.5f, 1);
            barRt.anchoredPosition = new Vector2(0, -TitleH); barRt.sizeDelta = new Vector2(0, BarH);
            var barImg = bar.AddComponent<Image>();
            barImg.color = Col("#2f343c", Color.black);
            var barDrag = bar.AddComponent<DragHandler>();
            barDrag.OnBegin = LeaveFullScreenByDrag;
            barDrag.OnDragged = d => { winPos += new Vector2(d.x, -d.y) / Scale; ClampWindow(); };
            barDrag.OnEnded = SaveWindow;

            float x = 6;
            ChromeButton(bar.transform, ref x, "back", GoBack);
            ChromeButton(bar.transform, ref x, "forward", GoForward);
            ChromeButton(bar.transform, ref x, "reload", () => Render(true));
            ChromeButton(bar.transform, ref x, "home", () => Navigate(Sites.Home));
            address = MakeField(bar.transform, false, false, 15, "#e8eaed", "");
            var aRt = Rt(address.gameObject);
            aRt.anchorMin = new Vector2(0, 0.5f); aRt.anchorMax = new Vector2(1, 0.5f); aRt.pivot = new Vector2(0, 0.5f);
            aRt.offsetMin = new Vector2(x + 4, -14); aRt.offsetMax = new Vector2(-95, 14);
            var aBg = address.gameObject.GetComponent<Image>();
            aBg.color = Col("#1b1e23", Color.black);
            address.onSubmit.AddListener(v => Navigate(v));
            chromeFields = new[] { address };
            float rx = -87;
            RightButton(bar.transform, ref rx, "A−", () => Sites.Handle("action:zoom/-", null));
            RightButton(bar.transform, ref rx, "A+", () => Sites.Handle("action:zoom/+", null));

            // Title strip above the status bar would waste space; the title shows in the status bar instead.
            // Scroll area: the ScrollRect owns a viewport child and two scrollbars. The vertical bar is always there (so showing it
            // never changes the page width and re-flows the page); the horizontal one appears only when a page is wider than the window.
            var area = New("ScrollArea", win.transform);
            Stretch(Rt(area), Edge, TitleH + BarH, Edge, StatusH);   // a thin frame on the sides holds the resize edges
            scroll = area.AddComponent<PageScrollRect>();   // dragging on the page selects text instead of moving the page
            var vp = New("Viewport", area.transform);
            viewportRt = Rt(vp);
            Stretch(viewportRt, 0, 0, 0, 0);
            pageBg = vp.AddComponent<Image>();
            pageBg.color = Color.white;
            vp.AddComponent<RectMask2D>();
            scroll.horizontal = true;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 0;   // the wheel is handled in Update, so input boxes under the mouse cannot swallow it
            scroll.inertia = false;
            scroll.viewport = viewportRt;
            var content = New("Content", vp.transform);
            contentRt = Rt(content);
            contentRt.anchorMin = new Vector2(0, 1); contentRt.anchorMax = new Vector2(0, 1); contentRt.pivot = new Vector2(0, 1);
            contentRt.anchoredPosition = Vector2.zero; contentRt.sizeDelta = new Vector2(100, 100);
            scroll.content = contentRt;
            vBar = MakeScrollbar(area.transform, true);
            hBar = MakeScrollbar(area.transform, false);
            scroll.verticalScrollbar = vBar;
            scroll.horizontalScrollbar = hBar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
            scroll.horizontalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            scroll.verticalScrollbarSpacing = 0;
            scroll.horizontalScrollbarSpacing = 0;
            Stretch(viewportRt, 0, 0, BarW, 0);

            var status = New("Status", win.transform);
            var sRt = Rt(status);
            sRt.anchorMin = new Vector2(0, 0); sRt.anchorMax = new Vector2(1, 0); sRt.pivot = new Vector2(0.5f, 0);
            sRt.anchoredPosition = Vector2.zero; sRt.sizeDelta = new Vector2(0, StatusH);
            var titleGo = New("Title", status.transform);
            titleText = Label(titleGo, 12, "#ffd27f", true);
            Stretch(Rt(titleGo), 8, 0, 0, 0);
            Rt(titleGo).anchorMax = new Vector2(0.35f, 1);
            var statusGo = New("Text", status.transform);
            statusText = Label(statusGo, 12, "#aab2bd", false);
            Stretch(Rt(statusGo), 0, 0, 30, 0);
            Rt(statusGo).anchorMin = new Vector2(0.35f, 0);
            statusText.alignment = TextAlignmentOptions.MidlineRight;

            // Resizing: drag any edge or corner (the top edge is the title bar, which moves the window; its corners still resize).
            ResizeHandle(win.transform, "ResizeL", 0, 0, 0, 1, 0, Corner, Edge, -Corner - TopCorner, -1, 0, false);
            ResizeHandle(win.transform, "ResizeR", 1, 0, 1, 1, -Edge, Corner, Edge, -Corner - TopCorner, 1, 0, false);
            ResizeHandle(win.transform, "ResizeB", 0, 0, 1, 0, Corner, 0, -2 * Corner, Edge, 0, -1, false);
            ResizeHandle(win.transform, "ResizeT", 0, 1, 1, 1, TopCorner, -4, -2 * TopCorner, 4, 0, 1, false);
            ResizeHandle(win.transform, "ResizeTL", 0, 1, 0, 1, 0, -TopCorner, TopCorner, TopCorner, -1, 1, false);
            ResizeHandle(win.transform, "ResizeTR", 1, 1, 1, 1, -TopCorner, -TopCorner, TopCorner, TopCorner, 1, 1, false);
            ResizeHandle(win.transform, "ResizeBL", 0, 0, 0, 0, 0, 0, Corner, Corner, -1, -1, true);
            ResizeHandle(win.transform, "ResizeBR", 1, 0, 1, 0, -Corner, 0, Corner, Corner, 1, -1, true);

            var m = New("Measure", canvasGo.transform);
            measurer = m.AddComponent<TextMeshProUGUI>();
            measurer.enableWordWrapping = true;
            measurer.richText = true;
            measurer.color = new Color(0, 0, 0, 0);
            measurer.raycastTarget = false;
            TopLeft(Rt(m), -10000, -10000, 100, 100);

            ClampWindow();
            LogFontsOnce();
            SetupSymbols();
        }

        /// <summary>A drag area on the window's frame. dx/dy say which sides move: -1 left/bottom, 1 right/top. Anchored at
        /// (ax0,ay0)-(ax1,ay1) with offset (x,y) and size (w,h); w or h below zero stretch along that side.</summary>
        void ResizeHandle(Transform parent, string name, float ax0, float ay0, float ax1, float ay1, float x, float y, float w, float h, int dx, int dy, bool visible)
        {
            var go = New(name, parent);
            var rt = Rt(go);
            rt.anchorMin = new Vector2(ax0, ay0); rt.anchorMax = new Vector2(ax1, ay1); rt.pivot = new Vector2(0, 0);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            var img = go.AddComponent<Image>();
            var normal = visible ? Col("#4a515c80", Color.grey) : new Color(0, 0, 0, 0);
            img.color = normal;
            var hover = go.AddComponent<ClickHandler>();
            hover.Target = img; hover.Normal = normal; hover.Hover = Col("#ffd27f99", Color.white);
            var drag = go.AddComponent<DragHandler>();
            drag.OnDragged = d => ResizeBy(d / Scale, dx, dy);
            drag.OnEnded = () => { wantRender = true; SaveWindow(); };
        }

        const float MinW = 520, MinH = 360;

        void ResizeBy(Vector2 d, int dx, int dy)
        {
            lastResizeDrag = Time.realtimeSinceStartup;
            fullScreen = false;
            UpdateFullIcon();
            float sw = Screen.width / Scale, sh = Screen.height / Scale;
            if (dx > 0) winSize.x = Mathf.Clamp(winSize.x + d.x, MinW, sw - winPos.x);
            if (dx < 0) { float w = Mathf.Clamp(winSize.x - d.x, MinW, winPos.x + winSize.x); winPos.x += winSize.x - w; winSize.x = w; }
            if (dy < 0) winSize.y = Mathf.Clamp(winSize.y - d.y, MinH, sh - winPos.y);
            if (dy > 0) { float hh = Mathf.Clamp(winSize.y + d.y, MinH, winPos.y + winSize.y); winPos.y += winSize.y - hh; winSize.y = hh; }
            ClampWindow();
        }

        void SaveWindow()
        {
            var g = NewsSystem.Settings;
            if (g == null || Sys == null) return;
            // Full screen isn't saved: the window comes back at its normal size next time.
            g.BrowserRect = fullScreen ? new[] { normalPos.x, normalPos.y, normalSize.x, normalSize.y } : new[] { winPos.x, winPos.y, winSize.x, winSize.y };
            Sys.SaveSettings();
        }

        Scrollbar MakeScrollbar(Transform parent, bool vertical)
        {
            var go = New(vertical ? "VScroll" : "HScroll", parent);
            var rt = Rt(go);
            if (vertical) { rt.anchorMin = new Vector2(1, 0); rt.anchorMax = new Vector2(1, 1); rt.pivot = new Vector2(1, 1); rt.sizeDelta = new Vector2(BarW, 0); }
            else { rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 0); rt.pivot = new Vector2(0, 0); rt.sizeDelta = new Vector2(-BarW, BarW); }
            rt.anchoredPosition = Vector2.zero;
            var track = go.AddComponent<Image>();
            track.color = Col("#e6e8eb", Color.grey);
            var area = New("Sliding", go.transform);
            Stretch(Rt(area), 2, 2, 2, 2);
            var handle = New("Handle", area.transform);
            var hRt = Rt(handle);
            Stretch(hRt, 0, 0, 0, 0);
            var hImg = handle.AddComponent<Image>();
            hImg.color = Col("#7d8590", Color.grey);
            var bar = go.AddComponent<Scrollbar>();
            bar.handleRect = hRt;
            bar.targetGraphic = hImg;
            bar.direction = vertical ? Scrollbar.Direction.BottomToTop : Scrollbar.Direction.LeftToRight;
            var colors = bar.colors;
            colors.highlightedColor = Col("#5f6670", Color.grey); colors.pressedColor = Col("#454b54", Color.grey);
            bar.colors = colors;
            // Dragging the bar must stop any wheel glide in progress.
            go.AddComponent<DragHandler>().OnBegin = () => smoothing = false;
            return bar;
        }

        // ------------------------------------------------------------------ minimized widget

        bool minimized;
        GameObject miniGo;
        RectTransform miniRt;
        TextMeshProUGUI miniText;
        Vector2 miniPos = new Vector2(-1, -1);
        float nextMini;

        /// <summary>A small bar the browser shrinks to: KNN and the unread count, and during a livestream LIVE with the
        /// countdown (or HOLD, or the mission clock). Click it to open the browser again; drag it to move it.</summary>
        void BuildMini()
        {
            miniGo = New("Mini", canvasGo.transform);
            miniRt = Rt(miniGo);
            var bg = miniGo.AddComponent<Image>();
            bg.color = Col("#181b20", Color.black);
            var h = miniGo.AddComponent<ClickHandler>();
            h.OnClick = Restore;
            h.Target = bg; h.Normal = bg.color; h.Hover = Col("#262b33", Color.black);
            var drag = miniGo.AddComponent<DragHandler>();
            drag.OnDragged = d => { miniPos += new Vector2(d.x, -d.y) / Scale; PlaceMini(); };
            var t = New("Text", miniGo.transform);
            miniText = Label(t, 17, "#e6e8eb", false);
            miniText.overflowMode = TextOverflowModes.Overflow;
            Stretch(Rt(t), 12, 0, 12, 0);
            miniGo.SetActive(false);
        }

        void PlaceMini()
        {
            float sw = Screen.width / Scale, sh = Screen.height / Scale;
            float w = miniRt.sizeDelta.x > 0 ? miniRt.sizeDelta.x : 160;
            miniPos.x = Mathf.Clamp(miniPos.x, 0, Mathf.Max(0, sw - w));
            miniPos.y = Mathf.Clamp(miniPos.y, 0, Mathf.Max(0, sh - 42));
            TopLeft(miniRt, miniPos.x, miniPos.y, w, 42);
        }

        void Minimize()
        {
            if (canvasGo == null) return;
            minimized = true;
            if (miniPos.x < 0) miniPos = winPos;
            windowRt.gameObject.SetActive(false);
            miniGo.SetActive(true);
            InputLockManager.RemoveControlLock(HoverLock);
            InputLockManager.RemoveControlLock(TypeLock);
            InputLockManager.RemoveControlLock(SelectLock);
            nextMini = 0;
            UpdateMini();
        }

        void Restore()
        {
            minimized = false;
            if (miniGo != null) miniGo.SetActive(false);
            if (windowRt != null) windowRt.gameObject.SetActive(true);
            wantRender = true;
            dirty = true;
        }

        void UpdateMini()
        {
            bool over = miniRt != null && RectTransformUtility.RectangleContainsScreenPoint(miniRt, Input.mousePosition, null);
            if (over) InputLockManager.SetControlLock(ControlTypes.CAMERACONTROLS | ControlTypes.KSC_ALL | ControlTypes.TRACKINGSTATION_ALL, HoverLock);
            else InputLockManager.RemoveControlLock(HoverLock);
            if (Time.realtimeSinceStartup < nextMini || miniText == null) return;
            nextMini = Time.realtimeSinceStartup + 0.2f;
            var e = Sys.Engine;
            int unread = e.UnreadCount(Sites.Now());
            string text = "<b><color=#ffd27f>KNN</color></b>" + (unread > 0 ? "  (" + unread + " new)" : "");
            var st = e.Stream;
            if (st != null)
            {
                double left = e.CountdownLeft(StreamDriver.Now);
                string clock;
                if (st.Countdown == "hold") clock = "<color=#f2cc60><b>HOLD</b></color>  " + NewsEngine.CountClock(left);
                else if (st.Countdown == "scrubbed") clock = "<color=#ff7b72><b>SCRUBBED</b></color>";
                else if (!double.IsNaN(left)) clock = NewsEngine.CountClock(left);
                else clock = StreamOverlay.Clock(st, Planetarium.GetUniversalTime(), double.NaN);
                text += "   <color=#ff4d4d><b>LIVE</b></color>  <size=22><b>" + clock + "</b></size>";
                if (st.Caption != "") text += "  <color=#8b929c><size=14>" + TextItem.Escape(st.Caption.Length > 60 ? st.Caption.Substring(0, 60) + "..." : st.Caption) + "</size></color>";
            }
            miniText.text = text;
            float w = Mathf.Clamp(miniText.preferredWidth + 26, 110, 640);
            if (Math.Abs(miniRt.sizeDelta.x - w) > 2 || miniRt.sizeDelta.y < 1) { miniRt.sizeDelta = new Vector2(w, 42); }
            PlaceMini();
        }

        void ClampWindow()
        {
            float sw = Screen.width / Scale, sh = Screen.height / Scale;
            winSize.x = Mathf.Clamp(winSize.x, MinW, Mathf.Max(MinW, sw));
            winSize.y = Mathf.Clamp(winSize.y, MinH, Mathf.Max(MinH, sh));
            winPos.x = Mathf.Clamp(winPos.x, -winSize.x + 120, sw - 120);
            winPos.y = Mathf.Clamp(winPos.y, 0, sh - TitleH);   // the title bar always stays on screen, so the window can be grabbed back
            if (windowRt != null) TopLeft(windowRt, winPos.x, winPos.y, winSize.x, winSize.y);
        }

        TextMeshProUGUI Label(GameObject go, float size, string color, bool bold)
        {
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = Font("sans");
            t.fontSize = size;
            t.color = Col(color, Color.white);
            t.richText = true;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.alignment = TextAlignmentOptions.MidlineLeft;
            t.raycastTarget = false;
            if (bold) t.fontStyle = FontStyles.Bold;
            return t;
        }

        void ChromeButton(Transform parent, ref float x, string label, Action onClick)
        {
            var go = MakeButton(parent, label, onClick);
            var rt = Rt(go);
            rt.anchorMin = new Vector2(0, 0.5f); rt.anchorMax = new Vector2(0, 0.5f); rt.pivot = new Vector2(0, 0.5f);
            rt.anchoredPosition = new Vector2(x, 0); rt.sizeDelta = new Vector2(30, 28);
            x += 33;
        }

        void RightButton(Transform parent, ref float x, string label, Action onClick)
        {
            var go = MakeButton(parent, label, onClick);
            var rt = Rt(go);
            rt.anchorMin = new Vector2(1, 0.5f); rt.anchorMax = new Vector2(1, 0.5f); rt.pivot = new Vector2(0, 0.5f);
            rt.anchoredPosition = new Vector2(x, 0); rt.sizeDelta = new Vector2(38, 28);
            x += 41;
        }

        GameObject MakeButton(Transform parent, string label, Action onClick)
        {
            var go = New("Button", parent);
            var img = go.AddComponent<Image>();
            img.color = Col("#3b414b", Color.grey);
            var h = go.AddComponent<ClickHandler>();
            h.OnClick = () => { onClick(); MarkDirty(); };
            h.Target = img; h.Normal = img.color; h.Hover = Col("#525a66", Color.grey);
            var tex = IconTexture(label);
            if (tex != null)
            {
                var ig = New("Icon", go.transform);
                var raw = ig.AddComponent<RawImage>();
                raw.texture = tex;
                raw.color = Col("#e8eaed", Color.white);
                raw.raycastTarget = false;
                var rt = Rt(ig);
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = new Vector2(18, 18);
                return go;
            }
            var t = New("Label", go.transform);
            var tmp = Label(t, 16, "#e8eaed", true);
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.text = label;
            Stretch(Rt(t), 0, 0, 0, 0);
            return go;
        }

        // ------------------------------------------------------------------ toolbar icons

        static readonly Dictionary<string, Texture2D> icons = new Dictionary<string, Texture2D>();

        /// <summary>Toolbar icons drawn as anti-aliased strokes, since KSP's fonts lack arrow and cross glyphs. Null for plain labels.</summary>
        static Texture2D IconTexture(string name)
        {
            Texture2D tex;
            if (icons.TryGetValue(name, out tex)) return tex;
            var lines = IconStrokes(name);
            if (lines == null) return null;
            const int S = 48;
            tex = new Texture2D(S, S, TextureFormat.ARGB32, false);
            var px = new Color32[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float d = float.MaxValue;
                    // Strokes are written with y pointing down; textures count rows from the bottom.
                    var p = new Vector2(x + 0.5f, S - y - 0.5f);
                    foreach (var l in lines) d = Mathf.Min(d, SegDist(p, l[0], l[1]));
                    float a = Mathf.Clamp(2.6f - d, 0f, 1f);
                    px[y * S + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
            tex.SetPixels32(px);
            tex.Apply();
            icons[name] = tex;
            return tex;
        }

        static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float len2 = ab.x * ab.x + ab.y * ab.y;
            float t = len2 > 0 ? Mathf.Clamp(((p.x - a.x) * ab.x + (p.y - a.y) * ab.y) / len2, 0f, 1f) : 0f;
            float dx = p.x - (a.x + ab.x * t), dy = p.y - (a.y + ab.y * t);
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        static List<Vector2[]> IconStrokes(string name)
        {
            var l = new List<Vector2[]>();
            Action<float, float, float, float> seg = (x1, y1, x2, y2) => l.Add(new[] { new Vector2(x1, y1), new Vector2(x2, y2) });
            switch (name)
            {
                case "back": seg(30, 10, 16, 24); seg(16, 24, 30, 38); return l;
                case "forward": seg(18, 10, 32, 24); seg(32, 24, 18, 38); return l;
                case "close": seg(13, 13, 35, 35); seg(35, 13, 13, 35); return l;
                case "minimize": seg(13, 31, 35, 31); return l;
                case "maximize": seg(14, 14, 34, 14); seg(34, 14, 34, 34); seg(34, 34, 14, 34); seg(14, 34, 14, 14); seg(14, 16, 34, 16); return l;
                case "unmaximize":
                    seg(12, 19, 29, 19); seg(29, 19, 29, 36); seg(29, 36, 12, 36); seg(12, 36, 12, 19);   // the front window
                    seg(18, 19, 18, 12); seg(18, 12, 36, 12); seg(36, 12, 36, 30); seg(36, 30, 29, 30);   // the one behind it
                    return l;
                case "home": seg(9, 24, 24, 10); seg(24, 10, 39, 24); seg(14, 21, 14, 38); seg(14, 38, 34, 38); seg(34, 38, 34, 21); return l;
                case "reload":
                {
                    float r = 13, cx = 24, cy = 25;
                    float prevX = 0, prevY = 0;
                    for (int i = 0; i <= 20; i++)
                    {
                        double ang = (40 + i * 14) * Math.PI / 180;
                        float x = cx + r * (float)Math.Cos(ang), y = cy - r * (float)Math.Sin(ang);
                        if (i > 0) seg(prevX, prevY, x, y);
                        prevX = x; prevY = y;
                    }
                    // Arrowhead at the open end (upper right).
                    float ex = cx + r * (float)Math.Cos(40 * Math.PI / 180), ey = cy - r * (float)Math.Sin(40 * Math.PI / 180);
                    seg(ex, ey, ex - 1, ey - 9); seg(ex, ey, ex - 9, ey + 1);
                    return l;
                }
            }
            return null;
        }

        // ------------------------------------------------------------------ fonts

        static List<TMP_FontAsset> fonts;
        static readonly Dictionary<string, TMP_FontAsset> fontByFamily = new Dictionary<string, TMP_FontAsset>();
        static bool fontsLogged;

        internal static TMP_FontAsset Font(string family)
        {
            family = (family ?? "sans").Trim().Trim('"', '\'').ToLowerInvariant();
            if (family.Contains("serif") && !family.Contains("sans")) family = "serif";
            else if (family.Contains("mono") || family.Contains("courier")) family = "mono";
            else family = "sans";
            TMP_FontAsset f;
            if (fontByFamily.TryGetValue(family, out f) && f != null) return f;
            if (fonts == null) fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().ToList();
            string[] wanted = family == "serif" ? new[] { "serif", "georgia", "times", "noto serif", "liberation serif" }
                : family == "mono" ? new[] { "mono", "consola", "inconsolata", "courier" }
                : new[] { "notosans-regular", "noto sans", "calibri", "arial", "liberationsans", "sans" };
            foreach (var w in wanted)
            {
                f = fonts.FirstOrDefault(x => x != null && x.name.ToLowerInvariant().Contains(w) && !x.name.ToLowerInvariant().Contains("bold"));
                if (f != null) break;
            }
            if (f == null) f = family == "sans" ? (TMP_Settings.defaultFontAsset ?? fonts.FirstOrDefault()) : Font("sans");
            f = WithSymbols(f);
            fontByFamily[family] = f;
            return f;
        }

        /// <summary>Symbols the sites and the toolbar use. Text fonts often lack them.</summary>
        const string Symbols = "\u25C0\u25B6\u21BB\u2302\u2715\u2665\u2661\u2605\u2606\u2713\u2192\u2190\u25B2\u25BC\u2022\u00B7\u2014\u2026\u25CF";
        static readonly Dictionary<TMP_FontAsset, TMP_FontAsset> withSymbols = new Dictionary<TMP_FontAsset, TMP_FontAsset>();

        /// <summary>
        /// A copy of the font that falls back to whichever loaded fonts have the symbols it lacks. KSP's own font
        /// assets are left as they are, so other windows are not affected.
        /// </summary>
        static TMP_FontAsset WithSymbols(TMP_FontAsset f)
        {
            if (f == null) return null;
            TMP_FontAsset copy;
            if (withSymbols.TryGetValue(f, out copy)) return copy;
            if (withSymbols.ContainsValue(f)) return f; // already our copy
            copy = f;
            try
            {
                var extra = new List<TMP_FontAsset>();
                var missing = new List<char>();
                foreach (char c in Symbols)
                {
                    if (f.HasCharacter(c)) continue;
                    var other = fonts.FirstOrDefault(x => x != null && x != f && x.HasCharacter(c));
                    if (other == null) { missing.Add(c); continue; }
                    if (!extra.Contains(other)) extra.Add(other);
                }
                // Chinese for the odd viewer from abroad in the stream chat: a loaded game font if one has it, else a system font.
                var cjk = f.HasCharacter('\u4E2D') ? null : CjkFont();
                if (cjk != null && !extra.Contains(cjk)) extra.Add(cjk);
                foreach (var e in extra) symbolSources.Add(e);
                symbolSources.Add(f);
                if (extra.Count > 0)
                {
                    copy = UnityEngine.Object.Instantiate(f);
                    copy.name = f.name + " (Kerbal News)";
                    var list = FallbackList(copy);
                    if (list != null) { foreach (var e in extra) if (!list.Contains(e)) list.Add(e); }
                    else copy = f;
                }
                Debug.Log("[KerbalNews] Font " + f.name + ": symbol fallbacks " + (extra.Count > 0 ? string.Join(", ", extra.Select(e => e.name).ToArray()) : "none needed")
                    + (missing.Count > 0 ? "; no font has " + new string(missing.ToArray()) : ""));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalNews] Font fallback: " + e.Message); copy = f; }
            withSymbols[f] = copy;
            return copy;
        }

        /// <summary>The fallback list, whose name differs between TextMeshPro versions. A fresh list, so the original's isn't shared.</summary>
        static TMP_FontAsset cjkFont;
        static bool cjkTried;

        static TMP_FontAsset CjkFont()
        {
            if (cjkTried) return cjkFont;
            cjkTried = true;
            cjkFont = fonts.FirstOrDefault(x => x != null && x.HasCharacter('\u4E2D') && x.HasCharacter('\u706B'));
            if (cjkFont != null) { Debug.Log("[KerbalNews] Chinese text uses the game font " + cjkFont.name); return cjkFont; }
            try
            {
                // TextMeshPro 2 can make a dynamic font from a Windows font; older versions lack the method and get no Chinese.
                var os = UnityEngine.Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Microsoft YaHei UI", "DengXian", "SimHei", "SimSun", "Microsoft JhengHei", "Noto Sans CJK SC", "PingFang SC" }, 36);
                var make = typeof(TMP_FontAsset).GetMethod("CreateFontAsset", new[] { typeof(UnityEngine.Font) });
                if (os != null && make != null) cjkFont = make.Invoke(null, new object[] { os }) as TMP_FontAsset;
                if (cjkFont != null)
                {
                    cjkFont.name = "Kerbal News CJK (" + os.name + ")";
                    var add = typeof(TMP_FontAsset).GetMethod("TryAddCharacters", new[] { typeof(string) });
                    if (add != null) add.Invoke(cjkFont, new object[] { StreamChatStyle.ChineseChars });
                    if (!cjkFont.HasCharacter('\u4E2D')) { Debug.Log("[KerbalNews] System font " + os.name + " made a font without Chinese glyphs"); cjkFont = null; }
                }
                Debug.Log("[KerbalNews] Chinese text: " + (cjkFont != null ? "system font " + cjkFont.name : "no font available (" + (make == null ? "TextMeshPro cannot make fonts" : "no Chinese system font") + ")"));
            }
            catch (Exception e) { Debug.Log("[KerbalNews] Chinese text: no font (" + e.Message + ")"); cjkFont = null; }
            return cjkFont;
        }

        static List<TMP_FontAsset> FallbackList(TMP_FontAsset f)
        {
            foreach (var name in new[] { "fallbackFontAssetTable", "fallbackFontAssets", "m_FallbackFontAssetTable" })
            {
                var t = f.GetType();
                var prop = t.GetProperty(name);
                var field = t.GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                object cur = prop != null && prop.CanRead ? prop.GetValue(f, null) : field != null ? field.GetValue(f) : null;
                if (prop == null && field == null) continue;
                var list = cur is List<TMP_FontAsset> ? new List<TMP_FontAsset>((List<TMP_FontAsset>)cur) : new List<TMP_FontAsset>();
                if (prop != null && prop.CanWrite) prop.SetValue(f, list, null);
                else if (field != null) field.SetValue(f, list);
                else continue;
                return list;
            }
            return null;
        }

        static readonly HashSet<TMP_FontAsset> symbolSources = new HashSet<TMP_FontAsset>();

        /// <summary>Stand-ins for symbols no loaded font has, best first. KSP ships no font with hearts or triangles.</summary>
        static readonly Dictionary<char, string[]> SymbolAlternatives = new Dictionary<char, string[]>
        {
            { '\u25C0', new[] { "\u2190", "<" } }, { '\u25B6', new[] { "\u2192", ">" } }, { '\u21BB', new[] { "\u27F3", "\u21BA", "R" } },
            { '\u2302', new[] { "Home" } }, { '\u2715', new[] { "\u00D7", "x" } }, { '\u2665', new[] { "\u2764", "\u2191", "+" } },
            { '\u2661', new[] { "\u2191", "+" } }, { '\u2605', new[] { "*" } }, { '\u2606', new[] { "*" } }, { '\u2713', new[] { "\u221A", "v" } },
            { '\u25B2', new[] { "\u2191", "^" } }, { '\u25BC', new[] { "\u2193", "v" } }, { '\u25CF', new[] { "\u2022", "o" } },
            { '\u2022', new[] { "\u00B7", "-" } }, { '\u2014', new[] { "-" } }, { '\u2026', new[] { "..." } },
        };
        static Dictionary<char, string> symbolMap;

        static bool CanDraw(string s) { return s.All(ch => ch < 128 || symbolSources.Any(f => f != null && f.HasCharacter(ch))); }

        /// <summary>Builds the replacement table once the fonts are known, and hands it to the text builder.</summary>
        static void SetupSymbols()
        {
            if (symbolMap != null) return;
            Font("sans");
            symbolMap = new Dictionary<char, string>();
            foreach (var kv in SymbolAlternatives)
            {
                if (CanDraw(kv.Key.ToString())) continue;
                symbolMap[kv.Key] = kv.Value.FirstOrDefault(CanDraw) ?? kv.Value.Last();
            }
            var map = symbolMap;
            TextItem.SymbolFilter = map.Count == 0 ? (Func<string, string>)null : s =>
            {
                if (s == null || s.All(ch => ch < 128)) return s;
                var sb = new System.Text.StringBuilder(s.Length);
                foreach (char ch in s) { string r; if (map.TryGetValue(ch, out r)) sb.Append(r); else sb.Append(ch); }
                return sb.ToString();
            };
            TextItem.MonoSpacing = Font("mono") != Font("sans");
            StreamChatStyle.CjkOk = CanDraw("\u4E2D\u706B");
            if (map.Count > 0) Debug.Log("[KerbalNews] Symbol stand-ins: " + string.Join(" ", map.Select(kv => kv.Key + "=" + kv.Value).ToArray()));
        }

        static void LogFontsOnce()
        {
            if (fontsLogged) return;
            fontsLogged = true;
            if (fonts == null) fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().ToList();
            Debug.Log("[KerbalNews] TextMeshPro fonts: " + string.Join(", ", fonts.Where(f => f != null).Select(f => f.name).Distinct().ToArray())
                + ". Using sans=" + Name(Font("sans")) + ", serif=" + Name(Font("serif")) + ", mono=" + Name(Font("mono")));
        }

        static string Name(TMP_FontAsset f) { return f != null ? f.name : "none"; }

        // ------------------------------------------------------------------ navigation

        void Navigate(string to)
        {
            to = (to ?? "").Trim();
            if (to == "") return;
            if (to.StartsWith("action:")) { RunAction(to); return; }
            if (url != to)
            {
                RememberScroll();
                back.Add(url);
                if (back.Count > 50) back.RemoveAt(0);
                forward.Clear();
                url = to;
            }
            Render(false);
        }

        void GoBack()
        {
            if (back.Count == 0) return;
            RememberScroll();
            forward.Add(url);
            url = back[back.Count - 1];
            back.RemoveAt(back.Count - 1);
            Render(false, true);
        }

        void GoForward()
        {
            if (forward.Count == 0) return;
            RememberScroll();
            back.Add(url);
            url = forward[forward.Count - 1];
            forward.RemoveAt(forward.Count - 1);
            Render(false, true);
        }

        void RememberScroll() { if (contentRt != null) scrollMemory[url] = contentRt.anchoredPosition.y; }

        void RunAction(string action)
        {
            var form = fields.ToDictionary(kv => kv.Key, kv => kv.Value != null ? kv.Value.text : "");
            ActionResult r;
            try { r = Sites.Handle(action, form); }
            catch (Exception e) { Debug.LogError("[KerbalNews] Action " + action + " failed: " + e); return; }
            if (r.Navigate != null) Navigate(r.Navigate);
            else if (r.Refresh) Render(true, false, false);
        }

        void Click(int link)
        {
            if (layout == null || link < 0 || link >= layout.Links.Count) return;
            var t = layout.Links[link];
            if (t.Action != "") RunAction(t.Action.StartsWith("action:") ? t.Action : "action:" + t.Action);
            else if (t.Href != "") Navigate(t.Href);
        }

        // ------------------------------------------------------------------ rendering

        float MaxY { get { return Mathf.Max(0, contentRt.sizeDelta.y * zoom - viewportRt.rect.height); } }
        float MaxX { get { return Mathf.Max(0, contentRt.sizeDelta.x * zoom - viewportRt.rect.width); } }
        float zoom = 1;
        static float Zoom { get { var g = NewsSystem.Settings; return g != null && g.PageZoom > 0.4f ? g.PageZoom : 1f; } }

        /// <summary>Mouse wheel (shift for sideways) and Page Up/Down, Home, End, arrow keys. The wheel glides to its target
        /// over a few frames rather than jumping.</summary>
        void ScrollInput(bool overPage, bool keys)
        {
            if (contentRt == null || layout == null) return;
            Vector2 pos = contentRt.anchoredPosition;
            float dy = 0, dx = 0;
            float wheel = Input.mouseScrollDelta.y;
            if (pendingWheel != 0) { wheel = pendingWheel; pendingWheel = 0; overPage = true; }
            if (overPage && Math.Abs(wheel) > 0.01f)
            {
                bool sideways = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (sideways) dx = -wheel * WheelStep; else dy = -wheel * WheelStep;
            }
            if (keys)
            {
                float page = Mathf.Max(60, viewportRt.rect.height - 60);
                if (Input.GetKeyDown(KeyCode.PageDown)) dy += page;
                if (Input.GetKeyDown(KeyCode.PageUp)) dy -= page;
                if (Input.GetKeyDown(KeyCode.DownArrow)) dy += 60;
                if (Input.GetKeyDown(KeyCode.UpArrow)) dy -= 60;
                if (Input.GetKeyDown(KeyCode.Home)) dy -= 1e7f;
                if (Input.GetKeyDown(KeyCode.End)) dy += 1e7f;
            }
            if (dx != 0 || dy != 0)
            {
                if (!smoothing) { scrollTargetX = -pos.x; scrollTargetY = pos.y; }
                scrollTargetY = Mathf.Clamp(scrollTargetY + dy, 0, MaxY);
                scrollTargetX = Mathf.Clamp(scrollTargetX + dx, 0, MaxX);
                smoothing = true;
            }
            if (Input.GetMouseButtonDown(0)) smoothing = false;   // grabbing a scrollbar takes over
            if (!smoothing) return;
            float k = 1 - Mathf.Exp(-Time.unscaledDeltaTime * 22f);
            float ny = Mathf.Lerp(pos.y, Mathf.Clamp(scrollTargetY, 0, MaxY), k);
            float nx = Mathf.Lerp(-pos.x, Mathf.Clamp(scrollTargetX, 0, MaxX), k);
            if (Math.Abs(ny - scrollTargetY) < 0.5f && Math.Abs(nx - scrollTargetX) < 0.5f) { ny = scrollTargetY; nx = scrollTargetX; smoothing = false; }
            contentRt.anchoredPosition = new Vector2(-nx, ny);
        }

        /// <summary>Renders the current URL. keepScroll keeps the reader's place (live refresh, actions);
        /// restoreScroll returns to where they were on that page (back/forward). keepForm keeps typed text.</summary>
        string drawnHtml, drawnCss;
        /// <summary>How the last soft redraws went, for the self-test and the log: skipped (nothing changed), patched (only words changed), rebuilt.</summary>
        public int SoftSkipped, SoftPatched, SoftRebuilt;

        void Render(bool keepScroll, bool restoreScroll = false, bool keepForm = true, bool soft = false)
        {
            if (Sites == null || contentRt == null) return;
            if (soft && renderedUrl == url && TrySoftRender()) return;
            if (soft) SoftRebuilt++;
            float y = smoothing ? scrollTargetY : contentRt.anchoredPosition.y, x0 = smoothing ? scrollTargetX : -contentRt.anchoredPosition.x;
            // A reader at the foot of a page that grows (a chat getting its answer) is kept at the foot.
            float oldMax = MaxY; bool atFoot = keepScroll && renderedUrl == url && oldMax > 1 && y >= oldMax - 30;
            var typed = keepForm && renderedUrl == url ? fields.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value.text) : null;
            try
            {
                float r0 = Time.realtimeSinceStartup;
                page = Crumb.Run("page " + url, () => Sites.Render(url));
                float built = Time.realtimeSinceStartup - r0;
                if (built > 0.5f) Debug.LogWarning("[KerbalNews] Slow page: " + url + " took " + built.ToString("0.0") + " s to build (" + Sites.LastPageTiming + "; the rest is gathering the page's data)");
                string crumb = Crumb.Enter("layout " + url);
                var root = Html.Parse(page.Html);
                Css.Apply(root, Css.Parse(page.Css));
                lastWidth = viewportRt.rect.width;
                if (Math.Abs(Zoom - zoom) > 0.001f) Debug.Log("[KerbalNews] Page zoom " + zoom.ToString("0.0") + " -> " + Zoom.ToString("0.0") + " on " + url + ", width " + lastWidth.ToString("0"));
                zoom = Zoom;
                float t0 = Time.realtimeSinceStartup;
                try { layout = Layout.Run(root, lastWidth / zoom, Measure); } finally { Crumb.Exit(crumb); }
                float took = Time.realtimeSinceStartup - t0;
                if (took > 0.5f) Debug.LogWarning("[KerbalNews] Slow page layout: " + url + " took " + took.ToString("0.0") + " s (" + layout.Texts.Count + " texts, zoom " + zoom.ToString("0.0") + ")");
            }
            catch (Exception e)
            {
                Debug.LogError("[KerbalNews] Page " + url + " failed: " + e);
                page = new PageResult { Url = url, Title = "Error", Html = "", Css = "" };
                layout = new PageLayout { Width = lastWidth, Height = 200 };
                layout.Texts.Add(new TextItem { X = 20, Y = 20, W = lastWidth - 40, H = 160, FontSize = 16, Runs = { new Run { Text = "This page could not be drawn: " + e.Message } } });
            }
            drawnHtml = page.Html; drawnCss = page.Css;
            Draw();
            if (typed != null)
                foreach (var kv in typed)
                {
                    TMP_InputField f;
                    if (fields.TryGetValue(kv.Key, out f)) f.text = kv.Value;
                }
            if (!address.isFocused) { address.text = url; address.MoveTextStart(false); }
            float target = keepScroll ? y : restoreScroll && scrollMemory.ContainsKey(url) ? scrollMemory[url] : 0;
            float max = Mathf.Max(0, layout.Height * zoom - viewportRt.rect.height);
            if (atFoot && max > oldMax) target = max;
            float tx = keepScroll ? Mathf.Clamp(x0, 0, MaxX) : 0;
            smoothing = false;
            contentRt.anchoredPosition = new Vector2(-tx, Mathf.Clamp(target, 0, max));
            renderedUrl = url;
            UpdateStatus();
        }

        /// <summary>
        /// A page refreshing itself. If it comes out exactly as it is on screen, nothing is done. If only words changed
        /// (a clock, telemetry numbers) and every box is where it was, the changed words are swapped in place. Returns
        /// false when the page has a new shape and must be rebuilt. Rebuilding destroys and recreates every object on
        /// the page, which on a live page used to happen every second.
        /// </summary>
        bool TrySoftRender()
        {
            if (layout == null || drawnHtml == null) return false;
            float width = viewportRt.rect.width;
            if (Math.Abs(width - lastWidth) > 1f || Math.Abs(Zoom - zoom) > 0.001f) return false;
            PageResult next;
            PageLayout nextLayout;
            try
            {
                next = Crumb.Run("page " + url, () => Sites.Render(url));
                if (next.Html == drawnHtml && next.Css == drawnCss)
                {
                    page = next;
                    SoftSkipped++;
                    UpdateStatus();
                    return true;
                }
                var root = Html.Parse(next.Html);
                Css.Apply(root, Css.Parse(next.Css));
                string crumb = Crumb.Enter("layout " + url);
                try { nextLayout = Layout.Run(root, lastWidth / zoom, Measure); } finally { Crumb.Exit(crumb); }
            }
            catch (Exception) { return false; }   // the full redraw reports it
            if (!layout.SameShape(nextLayout) || drawnTexts.Count != nextLayout.Texts.Count) return false;

            bool changed = false;
            linkTexts.Clear();
            for (int i = 0; i < drawnTexts.Count; i++)
            {
                var tmp = drawnTexts[i].Key;
                var t = nextLayout.Texts[i];
                drawnTexts[i] = new KeyValuePair<TextMeshProUGUI, TextItem>(tmp, t);
                foreach (var id in t.LinkIds) Add(linkTexts, id, new KeyValuePair<TextMeshProUGUI, TextItem>(tmp, t));
                if (tmp == null) continue;
                string rich = t.Build(hoverLink);
                if (tmp.text != rich) { tmp.text = rich; ForgetMesh(tmp); changed = true; }
            }
            page = next;
            layout = nextLayout;
            drawnHtml = next.Html; drawnCss = next.Css;
            if (changed) RedrawSelection();
            SoftPatched++;
            UpdateStatus();
            return true;
        }

        readonly Dictionary<string, Vector2> measureCache = new Dictionary<string, Vector2>();

        void Measure(TextItem t, float maxWidth, out float w, out float h)
        {
            string rich = t.Build(-1);
            string key = rich + "|" + t.FontSize + "|" + t.Family + "|" + t.Bold + t.Italic + "|" + t.LineHeight + "|" + (int)maxWidth;
            Vector2 v;
            if (!measureCache.TryGetValue(key, out v))
            {
                v = MeasureNow(t, rich, maxWidth);
                if (measureCache.Count > 4000) measureCache.Clear();
                measureCache[key] = v;
            }
            w = Mathf.Min(v.x, maxWidth);
            h = v.y + 1;
        }

        /// <summary>
        /// Measures by laying the text out for real in a hidden text object of the given width, so the numbers come from
        /// the same code path as the drawing. TextMeshPro's GetPreferredValues measured some fonts far too narrow in KSP,
        /// which made wrapped lines overlap.
        /// </summary>
        Vector2 MeasureNow(TextItem t, string rich, float maxWidth)
        {
            ApplyStyle(measurer, t);
            measurer.rectTransform.sizeDelta = new Vector2(Mathf.Clamp(maxWidth, t.FontSize * 2f, 20000f), 20000f);   // never narrower than two letters (see Layout.MinTextWidth)
            measurer.text = rich;
            measurer.ForceMeshUpdate();
            var info = measurer.textInfo;
            int n = info != null ? info.lineCount : 0;
            if (n <= 0) return new Vector2(0, t.FontSize * t.LineHeight);
            float w = 0;
            for (int i = 0; i < n; i++) w = Mathf.Max(w, info.lineInfo[i].maxAdvance);
            var b = measurer.textBounds;
            if (b.size.x > 0) w = Mathf.Max(w, b.max.x);
            float h = info.lineInfo[0].ascender - info.lineInfo[n - 1].descender;
            return new Vector2(Mathf.Ceil(w + 1), Mathf.Max(h, t.FontSize));
        }

        /// <summary>Texts whose drawn lines don't fit the box the layout gave them. The self-test counts these.</summary>
        public int CountOverflows(List<string> examples)
        {
            int bad = 0;
            foreach (var kv in drawnTexts)
            {
                var tmp = kv.Key;
                if (tmp == null) continue;
                tmp.ForceMeshUpdate();
                var info = tmp.textInfo;
                int n = info != null ? info.lineCount : 0;
                if (n == 0) continue;
                float h = info.lineInfo[0].ascender - info.lineInfo[n - 1].descender;
                if (h > kv.Value.H + 6 || n > Mathf.Max(1, Mathf.RoundToInt(kv.Value.H / (kv.Value.FontSize * 1.05f))) + 1)
                {
                    bad++;
                    if (examples != null && examples.Count < 5) examples.Add("\"" + ResponseParser.Clip(tmp.text, 40) + "\" " + n + " lines in " + kv.Value.W.ToString("0") + "x" + kv.Value.H.ToString("0"));
                }
            }
            return bad;
        }

        readonly List<KeyValuePair<TextMeshProUGUI, TextItem>> drawnTexts = new List<KeyValuePair<TextMeshProUGUI, TextItem>>();

        static void ApplyStyle(TextMeshProUGUI tmp, TextItem t)
        {
            tmp.font = Font(t.Family);
            tmp.fontSize = t.FontSize;
            tmp.fontStyle = (t.Bold ? FontStyles.Bold : FontStyles.Normal) | (t.Italic ? FontStyles.Italic : FontStyles.Normal);
            tmp.enableWordWrapping = true;
            tmp.richText = true;
            // TextMeshPro's default line height is about 1.2em; CSS line-height is the whole line.
            tmp.lineSpacing = Mathf.Clamp((t.LineHeight - 1.2f) * 100f, -30f, 120f);
            tmp.alignment = t.Align == "center" ? TextAlignmentOptions.Top : t.Align == "right" ? TextAlignmentOptions.TopRight : t.Align == "justify" ? TextAlignmentOptions.TopJustified : TextAlignmentOptions.TopLeft;
        }

        void Clear()
        {
            CloseSpellMenu();
            foreach (var go in pageObjects) if (go != null) Destroy(go);
            waitingImages.Clear();
            onPage.Clear();
            pageObjects.Clear();
            drawnTexts.Clear();
            fields.Clear();
            unnamedFields.Clear();
            linkRects.Clear();
            linkTexts.Clear();
            hoverLink = -1;
            ClearSelectionObjects();
        }

        GameObject Item(string name, float x, float y, float w, float h)
        {
            var go = New(name, contentRt);
            TopLeft(Rt(go), x, y, Mathf.Max(0, w), Mathf.Max(0, h));
            pageObjects.Add(go);
            return go;
        }

        void Draw()
        {
            RememberSelection();
            Clear();
            imageClock.Reset(); imageClock.Start();
            pageBg.color = Col(layout.Background, Color.white);
            float right = layout.Width;
            foreach (var r in layout.Rects) right = Mathf.Max(right, r.X + r.W);
            foreach (var t in layout.Texts) right = Mathf.Max(right, t.X + t.W);
            foreach (var im in layout.Images) right = Mathf.Max(right, im.X + im.W);
            float vw = viewportRt.rect.width;
            float vwz = vw / zoom;
            contentRt.sizeDelta = new Vector2(right > vwz + 2 ? right : vwz, Mathf.Max(layout.Height, viewportRt.rect.height / zoom));
            contentRt.localScale = new Vector3(zoom, zoom, 1);

            foreach (var r in layout.Rects)
            {
                if (r.Color == null && r.HoverColor == null) continue;
                var img = Item("box", r.X, r.Y, r.W, r.H).AddComponent<Image>();
                img.color = Col(r.Color, new Color(0, 0, 0, 0));
                img.raycastTarget = false;
                if (r.Link >= 0 && r.HoverColor != null) Add(linkRects, r.Link, new KeyValuePair<Image, RectItem>(img, r));
            }
            foreach (var im in layout.Images)
            {
                var go = Item("img", im.X, im.Y, im.W, im.H);
                var raw = go.AddComponent<RawImage>();
                raw.raycastTarget = false;
                if (im.Src == "kblive:frame")
                {
                    // The stream's video: a render texture the stream driver keeps drawing into.
                    if (StreamDriver.Frame != null) raw.texture = StreamDriver.Frame;
                    else raw.color = Color.black;
                    StreamOverlayUi.Attach(go, im.W, im.H);   // the broadcast's on-screen stats
                    continue;
                }
                if (im.Src == "kbreplay:frame")
                {
                    // A stream replay: one texture the replay player reloads in place as it plays, with the same overlay as live.
                    ReplayStore.EnsureTexture();
                    raw.texture = ReplayStore.Texture;
                    StreamOverlayUi.Attach(go, im.W, im.H, true);
                    raw.raycastTarget = true;
                    VideoClick.Attach(go, im.W, im.H);   // click the picture to play or pause, with a play button in the middle
                    continue;
                }
                if (im.Src == "kbstream:volume")
                {
                    raw.color = new Color(0, 0, 0, 0);
                    raw.raycastTarget = true;
                    VolumeSlider.Attach(go, im.W, im.H);
                    continue;
                }
                if (im.Src == "kbreplay:seek")
                {
                    raw.color = new Color(0, 0, 0, 0);
                    raw.raycastTarget = true;
                    SeekBar.Attach(go, im.W, im.H);
                    continue;
                }
                var tex = CachedImageFor(im.Src);
                if (tex == null && imageClock.ElapsedMilliseconds < DrawImageMs) tex = LoadImage(im.Src);
                if (tex != null) raw.texture = tex;
                else
                {
                    raw.color = Col("#d9d2c1", Color.grey);
                    if (ImageExists(im.Src)) waitingImages.Add(new KeyValuePair<RawImage, string>(raw, im.Src));
                }
            }
            selectionLayer = Item("selection", 0, 0, 0, 0).transform;   // highlights sit behind the text, above the boxes
            foreach (var t in layout.Texts)
            {
                var go = Item("text", t.X, t.Y, Mathf.Max(t.W, t.FontSize * 2f) + 2, t.H + 2);
                var tmp = go.AddComponent<TextMeshProUGUI>();
                TopLeft(Rt(go), t.X, t.Y, t.W + 2, t.H + 2); // adding TextMeshPro can reset the rect to its default size
                ApplyStyle(tmp, t);
                drawnTexts.Add(new KeyValuePair<TextMeshProUGUI, TextItem>(tmp, t));
                tmp.color = Col(t.Color, Color.black);
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.text = t.Build(-1);
                var ids = t.LinkIds.ToList();
                tmp.raycastTarget = ids.Count > 0;
                foreach (var id in ids) Add(linkTexts, id, new KeyValuePair<TextMeshProUGUI, TextItem>(tmp, t));
                if (ids.Count > 0)
                {
                    var tl = go.AddComponent<TextLinks>();
                    tl.Owner = this;
                    tl.Text = tmp;
                }
            }
            foreach (var reg in layout.Regions)
            {
                var go = Item("link", reg.X, reg.Y, reg.W, reg.H);
                var img = go.AddComponent<Image>();
                img.color = new Color(0, 0, 0, 0);
                var h = go.AddComponent<ClickHandler>();
                int link = reg.Link;
                h.OnClick = () => Click(link);
                h.OnEnter = () => SetHover(link);
                h.OnExit = () => { if (hoverLink == link) SetHover(-1); };
            }
            foreach (var inp in layout.Inputs)
            {
                var f = MakeField(contentRt, inp.Multiline, inp.Password, inp.FontSize, inp.Color, inp.Placeholder);
                var go = f.gameObject;
                pageObjects.Add(go);
                TopLeft(Rt(go), inp.X, inp.Y, Mathf.Max(inp.W, inp.FontSize * 2 + inp.PadX * 2), inp.H);   // never a zero-width text box: TextMeshPro can hang wrapping into one
                go.GetComponent<Image>().color = new Color(0, 0, 0, 0);
                f.textComponent.font = Font(inp.Family);
                f.text = inp.Value ?? "";
                f.MoveTextStart(false);
                if (inp.Name != "") fields[inp.Name] = f; else unnamedFields.Add(f);
                AttachSpelling(f, inp);
                if (!inp.Multiline)
                {
                    var me = inp;
                    f.onSubmit.AddListener(v => SubmitFrom(me));
                }
            }
            RestoreSelection();
        }

        /// <summary>Enter in a one-line field presses the nearest button after it, like a form submit.</summary>
        void SubmitFrom(InputItem inp)
        {
            var next = layout.Regions.Where(r => layout.Links[r.Link].Action != "" && (r.Y > inp.Y - 2 || (Math.Abs(r.Y - inp.Y) < 30 && r.X > inp.X)))
                .OrderBy(r => Math.Abs(r.Y - inp.Y) * 3 + Math.Abs(r.X - inp.X)).FirstOrDefault();
            if (next != null) Click(next.Link);
        }

        static void Add<T>(Dictionary<int, List<T>> d, int k, T v)
        {
            List<T> l;
            if (!d.TryGetValue(k, out l)) d[k] = l = new List<T>();
            l.Add(v);
        }

        public void SetHover(int link)
        {
            if (link == hoverLink) return;
            int old = hoverLink;
            hoverLink = link;
            foreach (var id in new[] { old, link })
            {
                if (id < 0) continue;
                List<KeyValuePair<Image, RectItem>> rects;
                if (linkRects.TryGetValue(id, out rects))
                    foreach (var kv in rects) if (kv.Key != null) kv.Key.color = Col(id == link ? kv.Value.HoverColor ?? kv.Value.Color : kv.Value.Color, new Color(0, 0, 0, 0));
                List<KeyValuePair<TextMeshProUGUI, TextItem>> texts;
                if (linkTexts.TryGetValue(id, out texts))
                    foreach (var kv in texts) if (kv.Key != null) kv.Key.text = kv.Value.Build(link);
            }
        }

        public void ClickLink(int link) { Click(link); }

        TMP_InputField MakeField(Transform parent, bool multi, bool password, float size, string color, string placeholder)
        {
            var go = New("field", parent);
            var bg = go.AddComponent<Image>();
            bg.color = new Color(0, 0, 0, 0);
            var area = New("area", go.transform);
            Stretch(Rt(area), 6, 2, 6, 2);
            area.AddComponent<RectMask2D>();
            var phGo = New("placeholder", area.transform);
            Stretch(Rt(phGo), 0, 0, 0, 0);
            var ph = phGo.AddComponent<TextMeshProUGUI>();
            ph.font = Font("sans"); ph.fontSize = size; ph.fontStyle = FontStyles.Italic;
            ph.color = Col("#8a8478", Color.grey);
            ph.text = placeholder ?? "";
            ph.enableWordWrapping = multi;
            ph.raycastTarget = false;
            var txGo = New("text", area.transform);
            Stretch(Rt(txGo), 0, 0, 0, 0);
            var tx = txGo.AddComponent<TextMeshProUGUI>();
            tx.font = Font("sans"); tx.fontSize = size;
            tx.color = Col(color, Color.black);
            tx.enableWordWrapping = multi;
            tx.richText = false;
            if (!multi) { ph.alignment = TextAlignmentOptions.MidlineLeft; tx.alignment = TextAlignmentOptions.MidlineLeft; }
            var f = go.AddComponent<TMP_InputField>();
            f.textViewport = Rt(area);
            f.textComponent = tx;
            f.placeholder = ph;
            f.fontAsset = Font("sans");
            f.pointSize = size;
            f.richText = false;
            f.lineType = multi ? TMP_InputField.LineType.MultiLineNewline : TMP_InputField.LineType.SingleLine;
            if (password) f.contentType = TMP_InputField.ContentType.Password;
            f.caretColor = Col(color, Color.black);
            f.customCaretColor = true;
            f.caretWidth = 2;
            f.caretBlinkRate = 0.85f;
            // TMP builds the caret when the field is enabled, and only if it already has its text component. AddComponent
            // enabled it before the text was attached, so there was no caret at all: switch it off and on to build one.
            f.enabled = false;
            f.enabled = true;
            return f;
        }

        // ------------------------------------------------------------------ images


        /// <summary>Where an image src lives on disk: kbimg: (AI images), kbshot: (the gallery) or a path under GameData/KerbalNews.</summary>
        public static string ImagePath(string src)
        {
            string root = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalNews");
            return src.StartsWith("kbimg:") ? Path.Combine(root, "PluginData/Images/" + Path.GetFileName(src.Substring(6)))
                : src.StartsWith("kbshot:") ? Path.Combine(GalleryStore.Dir, Path.GetFileName(src.Substring(7)))
                : Path.Combine(root, src.TrimStart('/'));
        }

        public static bool ImageExists(string src)
        {
            if (string.IsNullOrEmpty(src) || src == "kblive:frame" || src == "kbreplay:frame" || src == "kbreplay:seek" || src == "kbstream:volume") return !string.IsNullOrEmpty(src);
            try { return File.Exists(ImagePath(src)); } catch (Exception) { return false; }
        }

        // Decoded pictures are kept so a page that is redrawn doesn't read them from disk again. They are native memory the
        // game never frees by itself, so the ones used longest ago are destroyed once the cache passes its budget (a
        // 1600x900 press photo is nearly 6 MB decoded). Pictures on the page being shown are never dropped.
        class CachedImage { public Texture2D Tex; public long Bytes; public int Used; }
        static readonly Dictionary<string, CachedImage> textures = new Dictionary<string, CachedImage>();
        static readonly HashSet<string> onPage = new HashSet<string>();
        static int useClock;
        static long cachedBytes;
        const long ImageBudgetBytes = 96L * 1024 * 1024;
        /// <summary>What the picture cache holds, for the memory line in the log.</summary>
        public static string PictureCacheState { get { return textures.Count + " pictures, " + (cachedBytes / (1024 * 1024)) + " MB"; } }
        const int ImageBudgetCount = 120;
        /// <summary>Decoded pictures held right now, and how many have been freed since the game started (for the self-test and the log).</summary>
        public static int ImagesCached { get { return textures.Count; } }
        public static long ImageBytesCached { get { return cachedBytes; } }
        public static int ImagesFreed { get; private set; }

        static Texture2D CachedImageFor(string src)
        {
            CachedImage c;
            if (string.IsNullOrEmpty(src) || !textures.TryGetValue(src, out c)) return null;
            if (c.Tex == null) { cachedBytes -= c.Bytes; textures.Remove(src); return null; }   // destroyed by a scene change
            c.Used = ++useClock;
            onPage.Add(src);
            return c.Tex;
        }

        static Texture2D LoadImage(string src)
        {
            if (string.IsNullOrEmpty(src)) return null;
            var tex = CachedImageFor(src);
            if (tex != null) return tex;
            string path = ImagePath(src);
            try
            {
                if (File.Exists(path))
                {
                    tex = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                    if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(path))) { Destroy(tex); tex = null; }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[KerbalNews] Could not load image " + path + ": " + e.Message);
                if (tex != null) Destroy(tex);
                tex = null;
            }
            if (tex == null) return null;   // a picture that isn't there yet is looked for again next time
            var c = new CachedImage { Tex = tex, Bytes = (long)tex.width * tex.height * 4, Used = ++useClock };
            textures[src] = c;
            cachedBytes += c.Bytes;
            onPage.Add(src);
            TrimImages();
            return tex;
        }

        static void TrimImages()
        {
            while (cachedBytes > ImageBudgetBytes || textures.Count > ImageBudgetCount)
            {
                string oldest = null; int used = int.MaxValue;
                foreach (var kv in textures)
                    if (kv.Value.Used < used && !onPage.Contains(kv.Key)) { used = kv.Value.Used; oldest = kv.Key; }
                if (oldest == null) return;   // everything left is on the page being shown
                var c = textures[oldest];
                textures.Remove(oldest);
                cachedBytes -= c.Bytes;
                if (c.Tex != null) Destroy(c.Tex);
                ImagesFreed++;
            }
        }

        // Decoding a picture takes a few milliseconds and can only be done on the game's own thread. A page full of new
        // pictures used to decode them all in one frame; now a page gets a short allowance while it is drawn and the
        // rest arrive over the next frames, each one filling its grey box as it lands.
        readonly List<KeyValuePair<RawImage, string>> waitingImages = new List<KeyValuePair<RawImage, string>>();
        readonly System.Diagnostics.Stopwatch imageClock = new System.Diagnostics.Stopwatch();
        const long DrawImageMs = 12, FrameImageMs = 6;
        public int ImagesWaiting { get { return waitingImages.Count; } }

        void LoadWaitingImages()
        {
            if (waitingImages.Count == 0) return;
            imageClock.Reset(); imageClock.Start();
            int done = 0;
            while (done < waitingImages.Count && (done == 0 || imageClock.ElapsedMilliseconds < FrameImageMs))
            {
                var w = waitingImages[done++];
                if (w.Key == null) continue;   // its page was redrawn meanwhile
                var tex = LoadImage(w.Value);
                if (tex != null) { w.Key.texture = tex; w.Key.color = Color.white; }
            }
            waitingImages.RemoveRange(0, done);
        }
    }

    /// <summary>Clicks and hover for a block link, a button, or a chrome button.</summary>
    public class ClickHandler : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public Action OnClick, OnEnter, OnExit;
        public Image Target;
        public Color Normal, Hover;

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || e.dragging) return;
            if (OnClick != null) OnClick();
        }

        public void OnPointerEnter(PointerEventData e) { if (Target != null) Target.color = Hover; if (OnEnter != null) OnEnter(); }
        public void OnPointerExit(PointerEventData e) { if (Target != null) Target.color = Normal; if (OnExit != null) OnExit(); }
    }

    /// <summary>Inline links inside a paragraph: finds the link under the mouse with TextMeshPro's link info.</summary>
    public class TextLinks : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public Browser Owner;
        public TextMeshProUGUI Text;
        bool over;
        int hover = -1;

        int LinkAt(Vector3 screen)
        {
            int i = TMP_TextUtilities.FindIntersectingLink(Text, screen, null);
            if (i < 0 || i >= Text.textInfo.linkCount) return -1;
            int id;
            return int.TryParse(Text.textInfo.linkInfo[i].GetLinkID(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ? id : -1;
        }

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || e.dragging) return;
            int id = LinkAt(e.position);
            if (id >= 0) Owner.ClickLink(id);
        }

        public void OnPointerEnter(PointerEventData e) { over = true; }
        public void OnPointerExit(PointerEventData e) { over = false; if (hover >= 0) { Owner.SetHover(-1); hover = -1; } }

        void Update()
        {
            if (!over) return;
            int id = LinkAt(Input.mousePosition);
            if (id == hover) return;
            hover = id;
            Owner.SetHover(id);
        }
    }

    /// <summary>Moving and resizing the window.</summary>
    public class DragHandler : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public Action<Vector2> OnDragged;
        public Action OnBegin, OnEnded;
        public void OnBeginDrag(PointerEventData e) { if (OnBegin != null) OnBegin(); }
        public void OnDrag(PointerEventData e) { if (OnDragged != null) OnDragged(e.delta); }
        public void OnEndDrag(PointerEventData e) { if (OnEnded != null) OnEnded(); }
    }
}
