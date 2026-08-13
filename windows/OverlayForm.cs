using Microsoft.Win32;

namespace QuotaBlocks;

/// <summary>
/// A compact milestone route mark pinned beside the notification area. The
/// outer ring is weekly quota; the three inner nodes are conversation progress.
/// </summary>
public sealed class OverlayForm : LayeredForm
{
    // Logical (96 dpi) metrics; everything is multiplied by the monitor scale.
    private const float IconSize = 30f;
    private const float ScreenMargin = 9f;

    private static readonly Color PillAccent = Color.FromArgb(255, 210, 82, 45);
    private static readonly Color PillMuted = Color.FromArgb(255, 205, 194, 184);
    private static readonly Color RouteOrange = Color.FromArgb(255, 210, 82, 45);
    private static readonly Color DiscSurface = Color.FromArgb(248, 255, 250, 244);
    private static readonly Color DiscBorder = Color.FromArgb(255, 218, 204, 192);

    private readonly System.Windows.Forms.Timer refreshTimer = new();
    private readonly System.Windows.Forms.Timer milestoneTimer = new();
    private readonly System.Windows.Forms.Timer topmostTimer = new();
    // Long enough to absorb a duplicate delivery of one click, short enough that
    // deliberately clicking twice in a row still opens and closes the panel.
    private static readonly TimeSpan ToggleDebounce = TimeSpan.FromMilliseconds(150);

    private DetailsForm? details;
    // Held in a field so the callback is not collected while the hook is live.
    private Native.WinEventProc? foregroundProc;
    private Native.WinEventProc? taskbarProc;
    private IntPtr foregroundHook;
    private IntPtr taskbarHook;
    private Rectangle lastTaskbar = Rectangle.Empty;
    private Rectangle lastNotificationArea = Rectangle.Empty;
    private DateTime lastToggleAt = DateTime.MinValue;
    private DateTime detailsClosedAt = DateTime.MinValue;
    private CancellationTokenSource? inFlight;
    private bool milestoneRefreshRunning;

    private QuotaState codexState = new QuotaState.Loading();
    private MilestoneSnapshot milestoneState = MilestoneSnapshot.Loading;

    public OverlayForm() : base(clickThroughFocus: true)
    {
        TopMost = true;
        Cursor = Cursors.Hand;

        refreshTimer.Interval = 120_000;
        refreshTimer.Tick += (_, _) => _ = RefreshAsync();
        milestoneTimer.Interval = 10_000;
        milestoneTimer.Tick += (_, _) => _ = RefreshMilestonesAsync();

        // Backstop only — the shell hooks below handle the common cases
        // immediately. This catches what raises no event at all, and recovers if
        // explorer restarts and takes the taskbar hook with it.
        topmostTimer.Interval = 1_000;
        topmostTimer.Tick += (_, _) => ApplyVisibility();
    }

    public QuotaState CodexState => codexState;
    public MilestoneSnapshot MilestoneState => milestoneState;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        Log.Write($"OnLoad dpi={DeviceDpi} bounds={screen.Bounds} working={screen.WorkingArea}");
        Reposition();
        Log.Write($"positioned at {Bounds}");
        Redraw();
        refreshTimer.Start();
        milestoneTimer.Start();
        topmostTimer.Start();

        // The taskbar can move, resize or flip between light and dark without
        // any of it reaching the app through a window message it already sees.
        SystemEvents.DisplaySettingsChanged += OnEnvironmentChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // Clicking the taskbar raises Shell_TrayWnd within the topmost band, and
        // the bar lives inside the taskbar's own rectangle, so it gets covered
        // completely. Waiting for the backstop timer left it hidden for seconds;
        // re-asserting the moment the foreground changes makes it imperceptible.
        foregroundProc = OnShellEvent;
        foregroundHook = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND,
            Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            foregroundProc,
            processId: 0,
            threadId: 0,
            Native.WINEVENT_OUTOFCONTEXT);

        // An auto-hiding taskbar slides away without any foreground change, so
        // watch the taskbar window's own movement too. Scoped to its thread so
        // this is not a firehose of every window move on the system.
        var tray = Native.TaskbarWindow();
        if (tray != IntPtr.Zero)
        {
            var trayThread = Native.GetWindowThreadProcessId(tray, out _);
            taskbarProc = OnShellEvent;
            taskbarHook = Native.SetWinEventHook(
                Native.EVENT_OBJECT_LOCATIONCHANGE,
                Native.EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero,
                taskbarProc,
                processId: 0,
                trayThread,
                Native.WINEVENT_OUTOFCONTEXT);
        }

        // The hooks only report changes, so settle the initial state explicitly:
        // the app may well have started under a fullscreen window.
        ApplyVisibility();

        _ = Program.QaMode is null ? RefreshAsync() : OpenQaStateAsync();
    }

    private async Task OpenQaStateAsync()
    {
        await RefreshAsync();
        if (IsDisposed) return;
        ToggleDetails();
        if (Program.QaMode == "detail") details?.SelectFirst();
        if (Program.QaMode == "second") details?.SelectSecond();
        if (Program.QaMode == "pin") details?.SetPinnedForQa();
        if (Program.QaMode == "scroll")
        {
            details?.SelectSecond();
            details?.ScrollToBottom();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Reposition();
        Redraw();
    }

    private void OnShellEvent(
        IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        // Nothing may escape here. An exception thrown inside a native callback
        // does not reach Application.ThreadException; the kernel terminates the
        // process outright with STATUS_FATAL_USER_CALLBACK_EXCEPTION, with no
        // managed stack trace anywhere. A skipped update is always the better
        // outcome.
        try
        {
            // WINEVENT_OUTOFCONTEXT delivers this on the installing thread's
            // message loop, so it is already the UI thread.
            if (IsDisposed || !IsHandleCreated || hwnd == Handle) return;
            ApplyVisibility();
        }
        catch (Exception e)
        {
            Log.Error($"shell event failed: {e}");
        }
    }

    /// <summary>
    /// The bar exists to look like part of the taskbar, so it is shown exactly
    /// when the taskbar itself is: hidden under fullscreen windows, and hidden
    /// when an auto-hiding taskbar has slid away. Both are read from the taskbar
    /// window's real position rather than inferred, because an auto-hidden
    /// taskbar never gives the working area back.
    /// </summary>
    private void ApplyVisibility()
    {
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        var taskbar = Native.TaskbarBounds();
        var onScreen = Rectangle.Intersect(taskbar, screen.Bounds);

        // A retracted auto-hide taskbar leaves only a sliver behind, which is
        // far too little to sit the bar in.
        var taskbarShowing = onScreen.Height >= Height && onScreen.Width > 0;
        var fullscreen = Program.QaMode is null
            && Native.CoversScreen(Native.GetForegroundWindow(), screen.Bounds);

        if (!taskbarShowing || fullscreen)
        {
            if (!Visible) return;
            Log.Write($"hiding: taskbarShowing={taskbarShowing} fullscreen={fullscreen}");
            details?.Close();
            Visible = false;
            return;
        }

        // The taskbar location hook fires often, and measuring the content
        // allocates, so only re-place the bar when the strip actually moved.
        var notificationArea = Native.NotificationAreaBounds();
        if (onScreen != lastTaskbar || notificationArea != lastNotificationArea)
        {
            lastTaskbar = onScreen;
            lastNotificationArea = notificationArea;
            Reposition(onScreen);
        }

        if (!Visible)
        {
            Log.Write($"showing at {Bounds}");
            Visible = true;
            Redraw();
        }

        BringToFront();
    }

    private void OnEnvironmentChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            Reposition();
            Redraw();
            details?.Redraw();
        });
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            OnEnvironmentChanged(sender, e);
        }
    }

    private float DpiScale => DeviceDpi / 96f;

    private static float S(float value, float scale) => value * scale;

    protected override Size MeasureContent()
    {
        var scale = DpiScale;
        var side = S(IconSize, scale);
        return new Size((int)Math.Ceiling(side), (int)Math.Ceiling(side));
    }

    protected override void Render(Graphics g, Size size)
    {
        var scale = DpiScale;
        var center = new PointF(size.Width / 2f, size.Height / 2f);
        var discRect = new RectangleF(S(2.5f, scale), S(2.5f, scale), size.Width - S(5f, scale), size.Height - S(5f, scale));
        using (var discBrush = new SolidBrush(DiscSurface)) g.FillEllipse(discBrush, discRect);
        using (var discPen = new Pen(DiscBorder, Math.Max(1f, S(1f, scale)))) g.DrawEllipse(discPen, discRect);

        var ringRect = new RectangleF(S(4.5f, scale), S(4.5f, scale), size.Width - S(9f, scale), size.Height - S(9f, scale));
        using var basePen = new Pen(PillMuted, Math.Max(1f, S(1.2f, scale)));
        g.DrawEllipse(basePen, ringRect);
        if (codexState is QuotaState.Available available)
        {
            using var quotaPen = new Pen(PillAccent, Math.Max(1.5f, S(1.8f, scale))) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            g.DrawArc(quotaPen, ringRect, -90, (float)(available.Snapshot.Weekly.RemainingPercent * 3.6));
        }

        var active = milestoneState.Conversations.FirstOrDefault()?.Signal is ConversationSignal.Active or ConversationSignal.Recent;
        var routeColor = active ? RouteOrange : Color.FromArgb(255, 105, 101, 97);
        using var routePen = new Pen(routeColor, Math.Max(1.1f, S(1.25f, scale))) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        var x = center.X;
        var top = center.Y - S(4.5f, scale);
        var gap = S(4.5f, scale);
        g.DrawLine(routePen, x, top, x, top + gap * 2);
        for (var i = 0; i < 3; i++)
        {
            var radiusNode = i == 1 && active ? S(1.75f, scale) : S(1.35f, scale);
            using var brush = new SolidBrush(routeColor);
            g.FillEllipse(brush, x - radiusNode, top + gap * i - radiusNode, radiusNode * 2, radiusNode * 2);
        }
    }

    /// <summary>
    /// Centres the bar in the taskbar strip immediately before the notification
    /// area. Passing the strip in keeps it aligned to where the taskbar really
    /// is; with no usable notification area it falls back to the taskbar's
    /// right edge.
    /// </summary>
    public void Reposition(Rectangle taskbar = default)
    {
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        var size = MeasureContent();
        var scale = DpiScale;

        if (taskbar.IsEmpty)
        {
            taskbar = Rectangle.Intersect(Native.TaskbarBounds(), screen.Bounds);
        }

        int top, left;
        if (taskbar.Height >= size.Height && taskbar.Width > 0)
        {
            top = taskbar.Top + (taskbar.Height - size.Height) / 2;
            var notificationArea = Rectangle.Intersect(Native.NotificationAreaBounds(), taskbar);
            var rightEdge = notificationArea.Width > 0 ? notificationArea.Left : taskbar.Right;
            left = Math.Max(taskbar.Left + (int)S(ScreenMargin, scale),
                rightEdge - size.Width - (int)S(ScreenMargin, scale));
        }
        else
        {
            top = screen.Bounds.Bottom - size.Height - (int)S(6f, scale);
            left = screen.Bounds.Right - size.Width - (int)S(ScreenMargin, scale);
        }

        Bounds = new Rectangle(left, top, size.Width, size.Height);
    }

    public async Task RefreshAsync()
    {
        var previous = inFlight;
        previous?.Cancel();
        var cts = new CancellationTokenSource();
        inFlight = cts;
        previous?.Dispose();

        var quotaTask = ReadSafely(() => CodexQuotaService.FetchAsync(cts.Token));
        var milestoneTask = ReadMilestonesSafely(cts.Token);
        await Task.WhenAll(quotaTask, milestoneTask);
        var result = await quotaTask;

        if (cts.IsCancellationRequested || IsDisposed) return;

        codexState = Next(result, codexState);
        var milestoneResult = await milestoneTask;
        if (milestoneResult is not null) milestoneState = milestoneResult;

        Reposition();
        Redraw();
        details?.Rebuild();
    }

    private static async Task<MilestoneSnapshot?> ReadMilestonesSafely(CancellationToken token)
    {
        try { return await CodexMilestoneService.FetchAsync(token); }
        catch (OperationCanceledException) { return null; }
        catch (Exception e)
        {
            Log.Error($"milestone read failed: {e}");
            return new([], DateTimeOffset.Now, "会话里程碑暂不可用");
        }
    }

    private async Task RefreshMilestonesAsync()
    {
        if (milestoneRefreshRunning || IsDisposed) return;
        milestoneRefreshRunning = true;
        try
        {
            var next = await ReadMilestonesSafely(CancellationToken.None);
            if (next is null || IsDisposed) return;
            milestoneState = next;
            Redraw();
            details?.Rebuild();
        }
        finally { milestoneRefreshRunning = false; }
    }

    private static async Task<(QuotaSnapshot? Snapshot, Exception? Error)> ReadSafely(Func<Task<QuotaSnapshot>> operation)
    {
        try { return (await operation(), null); }
        catch (Exception e) { return (null, e); }
    }

    /// <summary>A transient failure keeps the previous reading rather than blanking the row.</summary>
    private static QuotaState Next((QuotaSnapshot? Snapshot, Exception? Error) result, QuotaState previous)
    {
        if (result.Snapshot is not null) return new QuotaState.Available(result.Snapshot);
        if (previous is QuotaState.Available && result.Error is QuotaException { IsTemporary: true }) return previous;
        return new QuotaState.Unavailable(result.Error?.Message ?? "unavailable");
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        // Opening the panel pumps messages, and this click can be delivered a
        // second time on the way out — which would immediately close what the
        // first delivery opened.
        var now = DateTime.UtcNow;
        if (now - lastToggleAt < ToggleDebounce) return;
        lastToggleAt = now;

        Log.Write($"bar mouse down at {e.Location} button={e.Button}");
        ToggleDetails();
    }

    private void ToggleDetails()
    {
        Log.Write($"toggle details, open={details is { IsDisposed: false, Visible: true }}");
        if (details is { IsDisposed: false, Visible: true })
        {
            details.Close();
            return;
        }

        // Clicking the bar deactivates an open panel, which closes it a moment
        // before this handler runs; without the guard the click would reopen it.
        if (DateTime.UtcNow - detailsClosedAt < TimeSpan.FromMilliseconds(250)) return;

        OpenDetails();
    }

    /// <summary>
    /// Opens (or raises) the details panel without toggling it closed. A second
    /// launch of the desktop shortcut uses this to activate the running instance.
    /// </summary>
    public void OpenDetails()
    {
        if (InvokeRequired)
        {
            BeginInvoke(OpenDetails);
            return;
        }
        if (IsDisposed) return;
        if (details is { IsDisposed: false, Visible: true })
        {
            details.BringToFront(activate: true);
            return;
        }

        details = new DetailsForm(this);
        details.FormClosed += (_, _) =>
        {
            details = null;
            detailsClosedAt = DateTime.UtcNow;
        };
        details.ShowNear(Bounds);
    }

    public void ApplyLanguageChange()
    {
        Reposition();
        Redraw();
        details?.Rebuild();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= OnEnvironmentChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            foreach (var hook in new[] { foregroundHook, taskbarHook })
            {
                if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
            }
            foregroundHook = taskbarHook = IntPtr.Zero;
            foregroundProc = taskbarProc = null;
            refreshTimer.Dispose();
            milestoneTimer.Dispose();
            topmostTimer.Dispose();
            inFlight?.Cancel();
            inFlight?.Dispose();
        }
        base.Dispose(disposing);
    }
}
