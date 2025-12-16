using System.Runtime.InteropServices;

namespace Aisha;

internal static class ConsoleInputWriter
{
    private const int STD_INPUT_HANDLE = -10;
    private const ushort KEY_EVENT = 0x0001;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteConsoleInput(
        IntPtr hConsoleInput,
        INPUT_RECORD[] lpBuffer,
        uint nLength,
        out uint lpNumberOfEventsWritten);

    public static void SendCommand(string command)
    {
        var handle = GetStdHandle(STD_INPUT_HANDLE);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            throw new InvalidOperationException("Failed to get console input handle.");
        }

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

            throw new InvalidOperationException($"Failed to write console input. Error code: {error}");
        }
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

