using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aisha;

internal static class ConsoleInputWriter
{
    private const ushort KEY_EVENT = 0x0001;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_RECORD
    {
        [FieldOffset(0)]
        public ushort EventType;

        [FieldOffset(4)]
        public KEY_EVENT_RECORD KeyEvent;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    private struct KEY_EVENT_RECORD
    {
        [FieldOffset(0)]
        public bool bKeyDown;

        [FieldOffset(4)]
        public ushort wRepeatCount;

        [FieldOffset(6)]
        public ushort wVirtualKeyCode;

        [FieldOffset(8)]
        public ushort wVirtualScanCode;

        [FieldOffset(10)]
        public char UnicodeChar;

        [FieldOffset(12)]
        public uint dwControlKeyState;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteConsoleInput(
        IntPtr hConsoleInput,
        INPUT_RECORD[] lpBuffer,
        uint nLength,
        out uint lpNumberOfEventsWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushConsoleInputBuffer(IntPtr hConsoleInput);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern bool GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    private static IntPtr _hookId = IntPtr.Zero;
    private static LowLevelKeyboardProc? _hookProc;
    private static Thread? _hookThread;
    private static uint _hookThreadId;
    private static bool _blockingEnabled = false;
    private static readonly HashSet<string> _terminalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal",
        "conhost",
        "pwsh",
        "powershell",
        "cmd"
    };
    private const uint WM_QUIT = 0x0012;

    public static void DisableInput()
    {
        _blockingEnabled = true;

        var handle = GetConsoleInputHandle();

        if (handle != IntPtr.Zero && handle != new IntPtr(-1))
        {
            FlushConsoleInputBuffer(handle);
            CloseHandle(handle);
        }

        _hookThread = new Thread(HookThreadProc) { IsBackground = true };
        _hookThread.Start();

        Thread.Sleep(100);
    }

    public static void EnableInput()
    {
        _blockingEnabled = false;

        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }

        if (_hookThreadId != 0)
        {
            PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            _hookThread?.Join(1000);
        }

        _hookThread = null;
        _hookThreadId = 0;

        var handle = GetConsoleInputHandle();

        if (handle != IntPtr.Zero && handle != new IntPtr(-1))
        {
            FlushConsoleInputBuffer(handle);
            CloseHandle(handle);
        }
    }

    private static void HookThreadProc()
    {
        _hookThreadId = GetCurrentThreadId();
        _hookProc = HookCallback;

        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);

        if (_hookId == IntPtr.Zero)
        {
            return;
        }

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0))
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        UnhookWindowsHookEx(_hookId);
        _hookId = IntPtr.Zero;
    }

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _blockingEnabled)
        {
            var foregroundWindow = GetForegroundWindow();

            if (IsTerminalWindow(foregroundWindow))
            {
                var msgType = wParam.ToInt32();

                if (msgType == WM_KEYDOWN || msgType == WM_KEYUP || msgType == WM_SYSKEYDOWN || msgType == WM_SYSKEYUP)
                {
                    return new IntPtr(1);
                }
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static bool IsTerminalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var processId);

        if (processId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);

            return _terminalProcessNames.Contains(process.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr GetConsoleInputHandle()
    {
        return CreateFile(
            "CONIN$",
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);
    }

    public static void SendCommand(string command)
    {
        var handle = GetConsoleInputHandle();

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            throw new InvalidOperationException("Failed to get console input handle.");
        }

        FlushConsoleInputBuffer(handle);

        var records = new List<INPUT_RECORD>();

        foreach (var character in command)
        {
            records.Add(CreateKeyEvent(character, keyDown: true));
            records.Add(CreateKeyEvent(character, keyDown: false));
        }

        records.Add(CreateKeyEvent('\r', keyDown: true, virtualKeyCode: 0x0D));
        records.Add(CreateKeyEvent('\r', keyDown: false, virtualKeyCode: 0x0D));

        var inputArray = records.ToArray();

        if (!WriteConsoleInput(handle, inputArray, (uint)inputArray.Length, out _))
        {
            var error = Marshal.GetLastWin32Error();

            CloseHandle(handle);

            throw new InvalidOperationException($"Failed to write console input. Error code: {error}");
        }

        CloseHandle(handle);
    }

    private static INPUT_RECORD CreateKeyEvent(char character, bool keyDown, ushort virtualKeyCode = 0)
    {
        return new INPUT_RECORD
        {
            EventType = KEY_EVENT,
            KeyEvent = new KEY_EVENT_RECORD
            {
                bKeyDown = keyDown,
                wRepeatCount = 1,
                wVirtualKeyCode = virtualKeyCode,
                wVirtualScanCode = 0,
                UnicodeChar = character,
                dwControlKeyState = 0
            }
        };
    }
}

