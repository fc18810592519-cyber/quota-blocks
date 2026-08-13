using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace QuotaBlocks;

/// <summary>Light, three-state tray panel: overview, then one conversation.</summary>
public sealed class DetailsForm : LayeredForm
{
    private readonly OverlayForm owner;
    private readonly List<HitTarget> hitTargets = [];
    private Native.HookProc? mouseProc;
    private IntPtr mouseHook;
    private int hoverIndex = -1;
    private string? selectedId;
    private float detailScrollOffset;
    private float detailContentHeight;
    private RectangleF detailViewport = RectangleF.Empty;
    private RectangleF scrollbarTrack = RectangleF.Empty;
    private RectangleF scrollbarThumb = RectangleF.Empty;
    private bool draggingScrollbar;
    private float dragStartY;
    private float dragStartOffset;
    private bool pinned;

    private sealed record HitTarget(RectangleF Rect, System.Action Run);

    private static readonly Color Paper = Color.FromArgb(255, 255, 250, 244);
    private static readonly Color Card = Color.FromArgb(255, 255, 253, 249);
    private static readonly Color Ink = Color.FromArgb(255, 57, 49, 43);
    private static readonly Color Muted = Color.FromArgb(255, 119, 111, 103);
    private static readonly Color Border = Color.FromArgb(255, 226, 213, 202);
    private static readonly Color Blue = Color.FromArgb(255, 210, 82, 45);
    private static readonly Color Green = Color.FromArgb(255, 20, 130, 92);
    private static readonly Color Amber = Color.FromArgb(255, 190, 132, 55);
    private static readonly Color Red = Color.FromArgb(255, 190, 65, 47);
    private static readonly Color SoftBlue = Color.FromArgb(255, 248, 232, 223);

    public DetailsForm(OverlayForm owner) : base(clickThroughFocus: false)
    {
        this.owner = owner;
        TopMost = true;
        KeyPreview = true;
        selectedId = owner.MilestoneState.Conversations.FirstOrDefault()?.Id;
    }

    private float ScaleFactor => DeviceDpi / 96f;
    private float S(float value) => value * ScaleFactor;

    public void Rebuild()
    {
        var oldBottom = Bottom;
        var size = MeasureContent();
        Bounds = new Rectangle(Left, oldBottom - size.Height, size.Width, size.Height);
        Redraw();
    }

    public void SelectFirst()
    {
        selectedId = owner.MilestoneState.Conversations.FirstOrDefault()?.Id;
        detailScrollOffset = 0;
        Rebuild();
    }

    public void SelectSecond()
    {
        selectedId = owner.MilestoneState.Conversations.Skip(1).FirstOrDefault()?.Id
            ?? owner.MilestoneState.Conversations.FirstOrDefault()?.Id;
        detailScrollOffset = 0;
        Rebuild();
    }

    public void ScrollToBottom()
    {
        detailScrollOffset = MaxDetailScroll;
        Redraw();
    }

    public void SetPinnedForQa()
    {
        pinned = true;
        Redraw();
    }

    public void ShowNear(Rectangle bar)
    {
        var size = MeasureContent();
        var screen = Screen.FromRectangle(bar);
        var left = Math.Min(bar.Right - size.Width, screen.WorkingArea.Right - size.Width - (int)S(8));
        left = Math.Max(screen.WorkingArea.Left + (int)S(8), left);
        var top = Math.Max(screen.WorkingArea.Top + (int)S(8), bar.Top - size.Height - (int)S(8));
        Bounds = new(left, top, size.Width, size.Height);
        Show();
        Redraw();
        BringToFront(activate: true);
        TakeForeground();
        Activate();
        mouseProc = OnGlobalMouse;
        mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, Native.GetModuleHandle(null), 0);
        Log.Write($"milestone panel shown at {Bounds}");
    }

    protected override Size MeasureContent()
    {
        return new((int)Math.Ceiling(S(800)), (int)Math.Ceiling(S(570)));
    }

    protected override void Render(Graphics g, Size size)
    {
        hitTargets.Clear();
        var panel = new RectangleF(.5f, .5f, size.Width - 1f, size.Height - 1f);
        g.FillRounded(panel, S(14), Paper);
        g.DrawRounded(panel, S(14), Border, Math.Max(1, S(1)));
        RenderSplit(g, size);
    }

    private void RenderSplit(Graphics g, Size size)
    {
        var conversations = owner.MilestoneState.Conversations.Take(6).ToList();
        if (selectedId is null || conversations.All(c => c.Id != selectedId))
            selectedId = conversations.FirstOrDefault()?.Id;

        var leftWidth = S(310);
        g.FillRounded(new RectangleF(S(1), S(1), leftWidth, size.Height - S(2)), S(13), Color.FromArgb(255, 239, 243, 244));
        using (var divider = new Pen(Border, Math.Max(1, S(1))))
            g.DrawLine(divider, leftWidth, S(1), leftWidth, size.Height - S(1));

        using var leftTitleFont = Fonts.Ui(S(16), FontStyle.Bold);
        using var titleFont = Fonts.Ui(S(18), FontStyle.Bold);
        using var bodyFont = Fonts.Ui(S(14));
        using var smallFont = Fonts.Ui(S(12.5f));

        var lx = S(18);
        DrawText(g, "任务列表", leftTitleFont, Ink, new(lx, S(16), S(150), S(25)));
        DrawText(g, $"{conversations.Count} 个任务", smallFont, Muted,
            new(leftWidth - S(100), S(20), S(80), S(20)), alignRight: true);

        var quotaRect = new RectangleF(lx, S(55), leftWidth - lx - S(16), S(50));
        g.FillRounded(quotaRect, S(9), Card);
        g.DrawRounded(quotaRect, S(9), Border, Math.Max(1, S(1)));
        DrawQuota(g, quotaRect, bodyFont, smallFont);

        var y = S(116);
        foreach (var conversation in conversations)
        {
            var rect = new RectangleF(S(10), y, leftWidth - S(20), S(58));
            var hitIndex = hitTargets.Count;
            var selected = conversation.Id == selectedId;
            DrawConversationCard(g, rect, conversation, bodyFont, smallFont, hitIndex == hoverIndex, selected);
            var id = conversation.Id;
            hitTargets.Add(new(rect, () => { selectedId = id; detailScrollOffset = 0; hoverIndex = -1; Redraw(); }));
            y += S(64);
        }

        var item = conversations.FirstOrDefault(c => c.Id == selectedId);
        var actionHeight = item is null ? 0 : S(64);
        detailViewport = new RectangleF(leftWidth + S(1), S(1),
            size.Width - leftWidth - S(2), size.Height - S(2) - actionHeight);
        detailContentHeight = detailViewport.Height;
        detailScrollOffset = Math.Clamp(detailScrollOffset, 0, MaxDetailScroll);
        var state = g.Save();
        g.SetClip(detailViewport);
        g.TranslateTransform(0, -detailScrollOffset);
        RenderSplitDetail(g, size, leftWidth, item, titleFont, bodyFont, smallFont);
        g.Restore(state);
        detailScrollOffset = Math.Clamp(detailScrollOffset, 0, MaxDetailScroll);
        DrawConversationAction(g, size, leftWidth, item, bodyFont);
        DrawPinButton(g, size);
        DrawDetailScrollbar(g, size);
    }

    private void RenderSplitDetail(Graphics g, Size size, float leftWidth, ConversationMilestone? item,
        Font titleFont, Font bodyFont, Font smallFont)
    {
        var x = leftWidth + S(24);
        var width = size.Width - x - S(22);
        if (item is null)
        {
            DrawText(g, owner.MilestoneState.Warning ?? "暂时没有可显示的任务", bodyFont, Muted,
                new(x, S(36), width, S(30)));
            return;
        }

        DrawText(g, item.Title, titleFont, Ink, new(x, S(20), width - S(90), S(28)));
        var signalColor = SignalColor(item.Signal);
        DrawText(g, $"● {item.SignalText}", bodyFont, signalColor, new(x, S(55), width, S(22)));
        DrawText(g, $"开始 {item.StartedAt.LocalDateTime:HH:mm}  ·  已用 {Duration(item.Elapsed)}  ·  {Relative(item.UpdatedAt)}更新",
            smallFont, Muted, new(x, S(83), width, S(20)));

        var currentTextHeight = MeasureWrapped(g, item.CurrentMilestone, bodyFont, width - S(30));
        var currentHeight = Math.Max(S(94), currentTextHeight + S(57));
        var current = new RectangleF(x, S(112), width, currentHeight);
        g.FillRounded(current, S(10), SoftBlue);
        using (var accent = new SolidBrush(Blue)) g.FillRectangle(accent, current.X, current.Y, S(4), current.Height);
        DrawText(g, "当前里程碑", smallFont, Blue, new(current.X + S(16), current.Y + S(12), width - S(30), S(20)));
        DrawWrapped(g, item.CurrentMilestone, bodyFont, Ink,
            new(current.X + S(16), current.Y + S(39), width - S(30), currentTextHeight + S(4)));

        var headingY = current.Bottom + S(20);
        DrawText(g, "里程碑", bodyFont, Ink, new(x, headingY, S(100), S(22)));
        var milestones = item.Milestones.Count == 0
            ? new[] { new MilestoneEntry("尚未捕捉到阶段说明", item.UpdatedAt, false) }
            : item.Milestones.ToArray();
        var y = headingY + S(32);
        for (var i = 0; i < milestones.Length; i++)
        {
            var m = milestones[i];
            var lineX = x + S(5);
            var milestoneTextWidth = width - S(92);
            var milestoneTextHeight = MeasureWrapped(g, m.Text, bodyFont, milestoneTextWidth);
            var rowHeight = Math.Max(S(58), milestoneTextHeight + S(28));
            if (i < milestones.Length - 1)
            {
                using var pen = new Pen(Color.FromArgb(255, 205, 211, 214), Math.Max(1, S(1)));
                g.DrawLine(pen, lineX, y + S(8), lineX, y + rowHeight);
            }
            using (var brush = new SolidBrush(m.Completed ? Green : Blue))
                g.FillEllipse(brush, lineX - S(4), y + S(4), S(8), S(8));
            DrawWrapped(g, m.Text, bodyFont, Ink, new(x + S(20), y, milestoneTextWidth, milestoneTextHeight + S(3)));
            DrawText(g, m.At.LocalDateTime.ToString("HH:mm"), smallFont, Muted,
                new(x + width - S(54), y + S(2), S(54), S(20)), alignRight: true);
            y += rowHeight;
        }

        detailContentHeight = y + S(18);
    }

    private float MaxDetailScroll => Math.Max(0, detailContentHeight - detailViewport.Height);

    private void DrawConversationAction(Graphics g, Size size, float leftWidth,
        ConversationMilestone? item, Font bodyFont)
    {
        if (item is null) return;

        var footerTop = detailViewport.Bottom;
        var footer = new RectangleF(leftWidth + S(1), footerTop,
            size.Width - leftWidth - S(2), size.Height - footerTop - S(1));
        using (var surface = new SolidBrush(Paper)) g.FillRectangle(surface, footer);
        using (var divider = new Pen(Border, Math.Max(1, S(1))))
            g.DrawLine(divider, footer.Left, footer.Top, footer.Right, footer.Top);

        var button = new RectangleF(leftWidth + S(24), footerTop + S(12),
            size.Width - leftWidth - S(48), S(40));
        var hitIndex = hitTargets.Count;
        var hover = hitIndex == hoverIndex;
        g.FillRounded(button, S(9), hover ? Color.FromArgb(255, 191, 67, 34) : Blue);
        DrawText(g, "回到这个 Codex 对话  ↗", bodyFont, Color.White, button, centered: true);
        hitTargets.Add(new(button, () => OpenConversation(item.Id)));
    }

    private void DrawPinButton(Graphics g, Size size)
    {
        using var font = Fonts.Ui(S(12.5f), pinned ? FontStyle.Bold : FontStyle.Regular);
        var rect = new RectangleF(size.Width - S(92), S(12), S(72), S(30));
        var hover = hitTargets.Count == hoverIndex;
        var surface = pinned ? Color.FromArgb(255, 248, 232, 223)
            : hover ? Color.FromArgb(255, 250, 242, 235) : Card;
        g.FillRounded(rect, S(8), surface);
        g.DrawRounded(rect, S(8), pinned ? Color.FromArgb(255, 225, 151, 122) : Border, Math.Max(1, S(1)));
        DrawText(g, pinned ? "已固定" : "固定", font, pinned ? Blue : Ink, rect, centered: true);
        hitTargets.Add(new(rect, () => { pinned = !pinned; hoverIndex = -1; Redraw(); }));
    }

    private void DrawDetailScrollbar(Graphics g, Size size)
    {
        scrollbarTrack = RectangleF.Empty;
        scrollbarThumb = RectangleF.Empty;
        if (MaxDetailScroll <= S(1)) return;

        scrollbarTrack = new RectangleF(size.Width - S(9), detailViewport.Top + S(10), S(4),
            detailViewport.Height - S(20));
        g.FillRounded(scrollbarTrack, S(2), Color.FromArgb(255, 231, 223, 216));
        var thumbHeight = Math.Max(S(42), scrollbarTrack.Height * detailViewport.Height / detailContentHeight);
        var travel = scrollbarTrack.Height - thumbHeight;
        var thumbY = scrollbarTrack.Y + travel * detailScrollOffset / MaxDetailScroll;
        scrollbarThumb = new RectangleF(scrollbarTrack.X, thumbY, scrollbarTrack.Width, thumbHeight);
        g.FillRounded(scrollbarThumb, S(2), Blue);
    }

    private void DrawQuota(Graphics g, RectangleF rect, Font bodyFont, Font smallFont)
    {
        DrawText(g, "本周额度", bodyFont, Ink, new(rect.X + S(12), rect.Y + S(8), S(100), S(18)));
        var pct = owner.CodexState is QuotaState.Available available
            ? available.Snapshot.Weekly.RemainingPercent : (int?)null;
        DrawText(g, pct is null ? "读取中" : $"剩余 {pct}%", bodyFont, pct is null ? Muted : Green,
            new(rect.Right - S(90), rect.Y + S(8), S(76), S(18)), alignRight: true);
        var track = new RectangleF(rect.X + S(12), rect.Bottom - S(13), rect.Width - S(24), S(4));
        g.FillRounded(track, S(2), Color.FromArgb(255, 230, 229, 224));
        if (pct is not null)
            g.FillRounded(new(track.X, track.Y, track.Width * pct.Value / 100f, track.Height), S(2), Green);
    }

    private void DrawConversationCard(Graphics g, RectangleF rect, ConversationMilestone item, Font bodyFont, Font smallFont, bool hover, bool selected = false)
    {
        g.FillRounded(rect, S(9), hover || selected ? SoftBlue : Card);
        g.DrawRounded(rect, S(9), selected ? Color.FromArgb(255, 232, 176, 155) : Border, Math.Max(1, S(1)));
        if (selected)
        {
            g.FillRounded(new RectangleF(rect.X, rect.Y + S(7), S(3), rect.Height - S(14)), S(1.5f), Blue);
        }
        var dotColor = SignalColor(item.Signal);
        using (var brush = new SolidBrush(dotColor)) g.FillEllipse(brush, rect.X + S(12), rect.Y + S(13), S(7), S(7));
        DrawText(g, item.Title, bodyFont, Ink, new(rect.X + S(26), rect.Y + S(7), rect.Width - S(128), S(20)));
        DrawText(g, item.SignalText, smallFont, dotColor, new(rect.Right - S(96), rect.Y + S(8), S(82), S(18)), alignRight: true);
        DrawText(g, item.CurrentMilestone, smallFont, Muted,
            new(rect.X + S(26), rect.Y + S(30), rect.Width - S(116), S(18)));
        DrawText(g, Relative(item.UpdatedAt), smallFont, Muted,
            new(rect.Right - S(90), rect.Y + S(30), S(76), S(18)), alignRight: true);
        var track = new RectangleF(rect.X + S(26), rect.Bottom - S(8), rect.Width - S(40), S(3));
        g.FillRounded(track, S(1.5f), Color.FromArgb(255, 232, 231, 227));
        g.FillRounded(new(track.X, track.Y, (float)(track.Width * item.Progress), track.Height), S(1.5f), dotColor);
    }

    private static Color SignalColor(ConversationSignal signal) => signal switch
    {
        ConversationSignal.Active => Blue,
        ConversationSignal.Recent => Green,
        ConversationSignal.Completed => Green,
        ConversationSignal.Stalled => Amber,
        ConversationSignal.Failed => Red,
        _ => Muted,
    };

    private static string Relative(DateTimeOffset at)
    {
        var age = DateTimeOffset.Now - at;
        if (age.TotalMinutes < 1) return "刚刚";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} 分钟前";
        if (age.TotalHours < 24) return $"{(int)age.TotalHours} 小时前";
        return at.LocalDateTime.ToString("MM-dd");
    }

    private static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return "<1 分钟";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} 分钟";
        return $"{(int)span.TotalHours} 小时 {span.Minutes} 分";
    }

    private static void DrawText(Graphics g, string text, Font font, Color color, RectangleF rect,
        bool alignRight = false, bool centered = false)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
            Alignment = centered ? StringAlignment.Center : alignRight ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = centered ? StringAlignment.Center : StringAlignment.Near,
        };
        g.DrawString(text, font, brush, rect, format);
    }

    private static void DrawWrapped(Graphics g, string text, Font font, Color color, RectangleF rect)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormat.GenericDefault)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Near,
        };
        g.DrawString(text, font, brush, rect, format);
    }

    private static float MeasureWrapped(Graphics g, string text, Font font, float width)
    {
        using var format = new StringFormat(StringFormat.GenericDefault)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Near,
        };
        return (float)Math.Ceiling(g.MeasureString(text, font, new SizeF(width, 100_000), format).Height);
    }

    private int HitTest(Point point)
    {
        for (var i = 0; i < hitTargets.Count; i++) if (hitTargets[i].Rect.Contains(point)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (draggingScrollbar)
        {
            var travel = scrollbarTrack.Height - scrollbarThumb.Height;
            if (travel > 0)
                detailScrollOffset = Math.Clamp(dragStartOffset + (e.Y - dragStartY) * MaxDetailScroll / travel, 0, MaxDetailScroll);
            Cursor = Cursors.SizeNS;
            Redraw();
            return;
        }
        var index = HitTest(e.Location);
        var overScrollbar = scrollbarThumb.Contains(e.Location);
        if (index == hoverIndex && Cursor == (overScrollbar ? Cursors.SizeNS : index >= 0 ? Cursors.Hand : Cursors.Default)) return;
        hoverIndex = index;
        Cursor = overScrollbar ? Cursors.SizeNS : index >= 0 ? Cursors.Hand : Cursors.Default;
        Redraw();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (scrollbarThumb.Contains(e.Location))
        {
            draggingScrollbar = true;
            dragStartY = e.Y;
            dragStartOffset = detailScrollOffset;
            Capture = true;
            return;
        }
        if (scrollbarTrack.Contains(e.Location) && MaxDetailScroll > 0)
        {
            var ratio = Math.Clamp((e.Y - scrollbarTrack.Top) / scrollbarTrack.Height, 0, 1);
            detailScrollOffset = ratio * MaxDetailScroll;
            Redraw();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!draggingScrollbar) return;
        draggingScrollbar = false;
        Capture = false;
        Cursor = scrollbarThumb.Contains(e.Location) ? Cursors.SizeNS : Cursors.Default;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!detailViewport.Contains(e.Location) || MaxDetailScroll <= 0) return;
        var steps = e.Delta / 120f;
        detailScrollOffset = Math.Clamp(detailScrollOffset - steps * S(58), 0, MaxDetailScroll);
        Redraw();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (draggingScrollbar) return;
        if (hoverIndex < 0) return;
        hoverIndex = -1;
        Redraw();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var index = HitTest(e.Location);
        if (index >= 0) hitTargets[index].Run();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
            Close();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (Program.QaMode is null && !pinned) Close();
    }

    private IntPtr OnGlobalMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0 && (int)wParam is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN
                && !IsDisposed && IsHandleCreated)
            {
                var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                if (!pinned && !Bounds.Contains(data.Point.X, data.Point.Y)) BeginInvoke(Close);
            }
        }
        catch (Exception e) { Log.Error($"mouse hook failed: {e}"); }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void ReleaseMouseHook()
    {
        if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
        mouseHook = IntPtr.Zero;
        mouseProc = null;
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { ReleaseMouseHook(); base.OnFormClosed(e); }
    protected override void Dispose(bool disposing) { if (disposing) ReleaseMouseHook(); base.Dispose(disposing); }
    private static void OpenConversation(string id)
    {
        var uri = $"codex://threads/{Uri.EscapeDataString(id)}";
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            try { Clipboard.SetText(uri); } catch { }
            MessageBox.Show("没有找到可处理 Codex 链接的程序。链接已复制到剪贴板。",
                "无法打开 Codex 对话", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
