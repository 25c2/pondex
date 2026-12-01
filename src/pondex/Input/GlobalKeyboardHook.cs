using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace pondex.Input;

public sealed class GlobalKeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int EventQueueCapacity = 4_096;
    private readonly HookProcedure _procedure;
    private readonly Func<long>? _getInputGeneration;
    private readonly Channel<GlobalKeyEventArgs> _events;
    private readonly Task _dispatchTask;
    private IntPtr _hook;
    private int _disposeStarted;
    private uint _hookThread;
    private readonly HashSet<uint> _heldKeys = [];
    private long _inputEpoch;
    private volatile bool _recoveringInput;

    public GlobalKeyboardHook() : this(null) { }

    internal GlobalKeyboardHook(Func<long>? getInputGeneration)
    {
        _getInputGeneration = getInputGeneration;
        _procedure = HookCallback;
        _events = Channel.CreateBounded<GlobalKeyEventArgs>(new BoundedChannelOptions(EventQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        }, _ => InvalidateInput());
        _dispatchTask = Task.Run(DispatchEventsAsync);
    }

    public event EventHandler<GlobalKeyEventArgs>? KeyChanged;

    public bool IsEnabled => _hook != IntPtr.Zero;
    internal long InputEpoch => Interlocked.Read(ref _inputEpoch);

    private void InvalidateInput()
    {
        _recoveringInput = true;
        Interlocked.Increment(ref _inputEpoch);
    }

    public void Enable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);
        if (IsEnabled)
        {
            return;
        }

        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule;
        var moduleHandle = GetModuleHandle(module?.ModuleName);
        _hookThread = GetCurrentThreadId();
        _heldKeys.Clear();
        for (var key = 8; key <= 0xFE; key++)
        {
            if (key is not (0x10 or 0x11 or 0x12) && (GetAsyncKeyState(key) & 0x8000) != 0)
            {
                _heldKeys.Add((uint)key);
            }
        }
        if (_heldKeys.Count > 0) { InvalidateInput(); }
        _hook = SetWindowsHookEx(WhKeyboardLl, _procedure, moduleHandle, 0);
        if (_hook == IntPtr.Zero)
        {
            throw new InvalidOperationException("バックグラウンド入力用キーボードフックを開始できません。",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    public void Disable()
    {
        if (_hook == IntPtr.Zero)
        {
            return;
        }

        var hook = _hook;
        if (!UnhookWindowsHookEx(hook))
        {
            throw new InvalidOperationException("バックグラウンド入力用キーボードフックを解除できません。",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        }

        _hook = IntPtr.Zero;
        _heldKeys.Clear();
        InvalidateInput();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        try
        {
            Disable();
        }
        catch
        {
            // Application shutdown must continue even if Windows rejects unhooking.
        }

        _events.Writer.TryComplete();
        try
        {
            _dispatchTask.GetAwaiter().GetResult();
        }
        catch
        {
            // Event subscribers must not turn input cleanup into an application crash.
        }
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var message = wParam.ToInt32();
            var isDown = message is WmKeyDown or WmSysKeyDown;
            var isUp = message is WmKeyUp or WmSysKeyUp;
            if (isDown || isUp)
            {
                var data = Marshal.PtrToStructure<KeyboardData>(lParam);
                var key = (Keys)data.VirtualKey | Control.ModifierKeys;
                // Capture ownership before the queued event can outlive a focus change.
                var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
                var recovering = _recoveringInput && _heldKeys.Count > 0;
                if (!recovering) { _recoveringInput = false; }
                var isRepeat = isDown && !_heldKeys.Add(data.VirtualKey);
                if (isUp) { _heldKeys.Remove(data.VirtualKey); }
                if (!recovering || !isDown)
                {
                    _events.Writer.TryWrite(new GlobalKeyEventArgs(key, isDown, foregroundThread == _hookThread, isRepeat)
                    { Generation = _getInputGeneration?.Invoke(), InputEpoch = InputEpoch });
                }
            }
        }

        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private async Task DispatchEventsAsync()
    {
        await foreach (var eventArgs in _events.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (eventArgs.InputEpoch != InputEpoch) { continue; }
            try
            {
                KeyChanged?.Invoke(this, eventArgs);
            }
            catch
            {
                InvalidateInput();
            }
        }
    }

    private delegate IntPtr HookProcedure(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct KeyboardData
    {
        public readonly uint VirtualKey;
        public readonly uint ScanCode;
        public readonly uint Flags;
        public readonly uint Time;
        public readonly IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(
        int hookId,
        HookProcedure procedure,
        IntPtr moduleHandle,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hookHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(
        IntPtr hookHandle,
        int code,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}

public sealed class GlobalKeyEventArgs : EventArgs
{
    public GlobalKeyEventArgs(Keys keyData, bool isDown, bool handledByWindowThread = false, bool isRepeat = false)
    {
        KeyData = keyData;
        IsDown = isDown;
        HandledByWindowThread = handledByWindowThread;
        IsRepeat = isRepeat;
    }

    public Keys KeyData { get; }

    public bool IsDown { get; }

    public bool HandledByWindowThread { get; }

    internal bool IsRepeat { get; }

    internal long? Generation { get; init; }
    internal long? InputEpoch { get; init; }
}
