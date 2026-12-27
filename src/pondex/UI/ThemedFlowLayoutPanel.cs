using System.Runtime.InteropServices;

namespace pondex.UI;

internal sealed class ThemedFlowLayoutPanel : FlowLayoutPanel
{
    private bool? _darkMode;
    private readonly SmoothScrollMotion _scrollMotion = new();
    private readonly System.Windows.Forms.Timer _scrollTimer = new() { Interval = 15 };
    private long _lastScrollTick;
    private bool _applyingScroll;
    internal const int EagerCardCount = 16;
    private bool _viewportQueued;
    private int _layoutScrollY;
    private bool _betweenBatches;

    internal async Task WaitForNextBatchAsync()
    {
        _betweenBatches = true;
        try { await YieldToTimersAsync(); }
        finally { _betweenBatches = false; }
    }

    internal static async Task YieldToTimersAsync()
    {
        QueueDueTimer();
        // Posted continuations can starve WM_TIMER. Schedule the next batch
        // at timer priority so paint, input and the safety clock get a turn.
        using var timer = new System.Windows.Forms.Timer { Interval = 1 };
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            tick.TrySetResult();
        };
        timer.Start();
        await tick.Task;
    }

    internal void QueueViewportUpdate()
    {
        if (_viewportQueued || !IsHandleCreated || Disposing || IsDisposed) { return; }
        _viewportQueued = true;
        BeginInvoke(() =>
        {
            if (Disposing || IsDisposed || !Visible) { _viewportQueued = false; return; }
            // Reposition clipped native rows before they can enter the viewport.
            // Small wheel steps can reuse the existing layout and scroll animation.
            if (DisplayRectangle.Height > short.MaxValue && Math.Abs(_layoutScrollY - AutoScrollPosition.Y) >= 8192)
            {
                _applyingScroll = true;
                try { PerformLayout(); }
                finally { _applyingScroll = false; }
            }
            _viewportQueued = false;
            var viewport = ClientRectangle;
            viewport.Inflate(0, Math.Max(Height, 300));
            // Keep a small, fixed number of controls ready at both navigation
            // boundaries so a jump to either end need not rebuild the entire view.
            var edge = EagerCardCount / 2;
            for (var index = 0; index < Controls.Count; index++)
            {
                if (Controls[index] is SoundCard card)
                {
                    // A partial batch's tail is about to move off screen.
                    card.UpdateViewport(viewport, index < edge || (!_betweenBatches && index >= Controls.Count - edge));
                }
            }

            if (Controls.Count > EagerCardCount) { QueueDueTimer(); }
        });
    }

    private static void QueueDueTimer()
    {
        // Ask Windows to queue an already-due WM_TIMER ahead of further paint.
        // Leave it on the UI queue for normal dispatch, without pumping here.
        const uint wmTimer = 0x0113;
        const uint pmNoRemove = 0;
        _ = PeekMessage(out _, IntPtr.Zero, wmTimer, wmTimer, pmNoRemove);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public uint Id;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Position;
        public uint Private;
    }

    [DllImport("user32.dll", EntryPoint = "PeekMessageW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint first, uint last, uint flags);

    public ThemedFlowLayoutPanel()
    {
        // Opt our composed sound list into WinForms' native scrollbar theming.
        SetStyle(ControlStyles.ApplyThemingImplicitly, true);
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        _scrollTimer.Tick += (_, _) =>
        {
            var now = TimeProvider.System.GetTimestamp();
            AdvanceScrolling(TimeProvider.System.GetElapsedTime(_lastScrollTick, now));
            _lastScrollTick = now;
        };
    }

    public void ApplyTheme(bool darkMode)
    {
        if (_darkMode == darkMode)
        {
            return;
        }

        _darkMode = darkMode;
        if (IsHandleCreated && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            CancelScrolling();
            // Use the same theme as WinForms, without recreating the list and reparenting its cards.
            var theme = darkMode && !SystemInformation.HighContrast ? "DarkMode_Explorer" : null;
            _ = SetWindowTheme(Handle, theme, null);
        }
    }

    internal void ResumeCardLayout(SoundCard[] cards)
    {
        const uint setRedraw = 0x000B;
        // Applying the final flow layout moves many native windows at once.
        var handle = IsHandleCreated && Visible ? Handle : IntPtr.Zero;
        if (handle != IntPtr.Zero) { SendMessage(handle, setRedraw, IntPtr.Zero, IntPtr.Zero); }
        foreach (var card in cards)
        {
            if (!card.IsDisposed) { card.SuspendLayout(); }
        }
        try
        {
            ResumeLayout(performLayout: true);
        }
        finally
        {
            foreach (var card in cards)
            {
                if (!card.IsDisposed) { card.ResumeLayout(performLayout: false); }
            }
            if (handle != IntPtr.Zero && IsHandleCreated && Handle == handle)
            {
                SendMessage(handle, setRedraw, (IntPtr)1, IntPtr.Zero);
                Invalidate(ClientRectangle, invalidateChildren: true);
            }
        }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr window, string? subAppName, string? subIdList);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    internal bool IsSmoothScrolling => _scrollMotion.IsAnimating;

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs { Handled: true })
        {
            return;
        }

        if (!VerticalScroll.Visible)
        {
            base.OnMouseWheel(e);
            return;
        }

        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }

        var lines = SystemInformation.MouseWheelScrollLines;
        if (lines == 0 || e.Delta == 0)
        {
            return;
        }

        var distance = lines < 0 ? ClientSize.Height : lines * (double)Math.Max(Font.Height + 2, 16 * DeviceDpi / 96);
        var offset = -e.Delta / (double)SystemInformation.MouseWheelScrollDelta * distance;
        _scrollMotion.AddOffset(offset, -AutoScrollPosition.Y, MaximumScrollPosition);
        if (_scrollMotion.IsAnimating && !_scrollTimer.Enabled)
        {
            _lastScrollTick = TimeProvider.System.GetTimestamp();
            _scrollTimer.Start();
        }
    }

    internal void AdvanceScrolling(TimeSpan elapsed)
    {
        // Explicit scrolling or focus navigation always takes precedence over animation.
        if (-AutoScrollPosition.Y != _scrollMotion.Position)
        {
            CancelScrolling();
            return;
        }

        var next = _scrollMotion.Advance(elapsed, MaximumScrollPosition);
        _applyingScroll = true;
        try
        {
            if (-AutoScrollPosition.Y != next)
            {
                AutoScrollPosition = new Point(-AutoScrollPosition.X, next);
            }
        }
        finally
        {
            _applyingScroll = false;
        }

        if (!_scrollMotion.IsAnimating)
        {
            _scrollTimer.Stop();
        }
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        if (!_applyingScroll)
        {
            CancelScrolling();
        }

        base.OnScroll(se);
        QueueViewportUpdate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        _layoutScrollY = AutoScrollPosition.Y;
        QueueViewportUpdate();
        if (!_applyingScroll)
        {
            CancelScrolling();
        }
    }

    protected override Point ScrollToControl(Control activeControl)
    {
        CancelScrolling();
        var point = base.ScrollToControl(activeControl);
        if (activeControl is SoundCard card && DisplayRectangle.Height > short.MaxValue)
        {
            var top = card.FlowTop + AutoScrollPosition.Y;
            point.Y = top < 0 ? -card.FlowTop : top + card.Height > ClientSize.Height
                ? ClientSize.Height - card.FlowTop - card.Height : AutoScrollPosition.Y;
        }
        return point;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible)
        {
            CancelScrolling();
        }

        base.OnVisibleChanged(e);
        if (Visible) { QueueViewportUpdate(); }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        CancelScrolling();
        _viewportQueued = false;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00A1 /* WM_NCLBUTTONDOWN */ && m.WParam.ToInt64() is 6 or 7 /* HTHSCROLL / HTVSCROLL */)
        {
            CancelScrolling();
        }

        if (m.Msg == 0x0115 /* WM_VSCROLL */)
        {
            // Update the contents continuously while the native scrollbar thumb is dragged.
            SetScrollState(ScrollStateFullDrag, true);
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _scrollTimer.Stop();
            _scrollTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private int MaximumScrollPosition => VerticalScroll.Visible
        ? Math.Max(0, VerticalScroll.Maximum - VerticalScroll.LargeChange + 1) : 0;

    private void CancelScrolling()
    {
        // Layout and handle callbacks can run while the base control is being constructed.
        if (_scrollTimer is null || _scrollMotion is null)
        {
            return;
        }

        _scrollTimer.Stop();
        _scrollMotion.Reset(-AutoScrollPosition.Y, MaximumScrollPosition);
    }
}
