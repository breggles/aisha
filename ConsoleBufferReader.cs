using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Aisha;

public static class ConsoleBufferReader
{
    private const int STD_OUTPUT_HANDLE = -11;

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD
    {
        public short X;
        public short Y;

        public COORD(short x, short y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SMALL_RECT
    {
        public short Left;
        public short Top;
        public short Right;
        public short Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CONSOLE_SCREEN_BUFFER_INFO
    {
        public COORD dwSize;
        public COORD dwCursorPosition;
        public short wAttributes;
        public SMALL_RECT srWindow;
        public COORD dwMaximumWindowSize;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleScreenBufferInfo(
        IntPtr hConsoleOutput,
        out CONSOLE_SCREEN_BUFFER_INFO lpConsoleScreenBufferInfo);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ReadConsoleOutputCharacter(
        IntPtr hConsoleOutput,
        [Out] StringBuilder lpCharacter,
        uint nLength,
        COORD dwReadCoord,
        out uint lpNumberOfCharsRead);

    public static int GetCursorPosition()
    {
        var consoleHandle = GetStdHandle(STD_OUTPUT_HANDLE);

        if (consoleHandle == IntPtr.Zero || consoleHandle == new IntPtr(-1))
        {
            throw new InvalidOperationException("Failed to get console handle. Not running in a console environment.");
        }

        if (!GetConsoleScreenBufferInfo(consoleHandle, out var bufferInfo))
        {
            throw new InvalidOperationException("Failed to get console screen buffer info.");
        }

        return bufferInfo.dwCursorPosition.Y;
    }

    public static ReadOnlyCollection<string> GetBufferLinesSince(int startLine)
    {
        var consoleHandle = GetStdHandle(STD_OUTPUT_HANDLE);

        if (consoleHandle == IntPtr.Zero || consoleHandle == new IntPtr(-1))
        {
            throw new InvalidOperationException("Failed to get console handle. Not running in a console environment.");
        }

        if (!GetConsoleScreenBufferInfo(consoleHandle, out var bufferInfo))
        {
            throw new InvalidOperationException("Failed to get console screen buffer info.");
        }

        short bufferWidth = bufferInfo.dwSize.X;
        short cursorY = bufferInfo.dwCursorPosition.Y;
        int linesToRead = cursorY - startLine;

        if (linesToRead <= 0)
        {
            return new ReadOnlyCollection<string>(Array.Empty<string>());
        }

        var lines = new string[linesToRead];
        int lineIndex = 0;

        for (short line = (short)startLine; line < cursorY; line++)
        {
            var lineBuffer = new StringBuilder(bufferWidth);
            var readCoord = new COORD(0, line);

            if (!ReadConsoleOutputCharacter(consoleHandle, lineBuffer, (uint)bufferWidth, readCoord, out uint charsRead))
            {
                lines[lineIndex++] = string.Empty;

                continue;
            }

            var lineText = lineBuffer.ToString(0, (int)charsRead).TrimEnd();

            lines[lineIndex++] = lineText;
        }

        return lines.AsReadOnly();
    }

    public static ReadOnlyCollection<string> GetBufferLines(int maxLines)
    {
        IntPtr consoleHandle = GetStdHandle(STD_OUTPUT_HANDLE);
        if (consoleHandle == IntPtr.Zero || consoleHandle == new IntPtr(-1))
        {
            throw new InvalidOperationException("Failed to get console handle. Not running in a console environment.");
        }

        if (!GetConsoleScreenBufferInfo(consoleHandle, out CONSOLE_SCREEN_BUFFER_INFO bufferInfo))
        {
            throw new InvalidOperationException("Failed to get console screen buffer info.");
        }

        try
        {
            short bufferWidth = bufferInfo.dwSize.X;
            short bufferHeight = bufferInfo.dwSize.Y;
            short cursorY = bufferInfo.dwCursorPosition.Y;

            short startLine = (short)Math.Max(0, cursorY - maxLines);
            short endLine = cursorY;
            int linesToRead = endLine - startLine;

            if (linesToRead <= 0)
            {
                return new ReadOnlyCollection<string>(Array.Empty<string>());
            }

            var lines = new string[linesToRead];
            int lineIndex = 0;

            for (short line = startLine; line < endLine; line++)
            {
                var lineBuffer = new StringBuilder(bufferWidth);
                COORD readCoord = new COORD(0, line);

                if (!ReadConsoleOutputCharacter(
                    consoleHandle,
                    lineBuffer,
                    (uint)bufferWidth,
                    readCoord,
                    out uint charsRead))
                {
                    lines[lineIndex++] = string.Empty;
                    continue;
                }

                string lineText = lineBuffer.ToString(0, (int)charsRead);
                lineText = lineText.TrimEnd();
                lines[lineIndex++] = lineText;
            }

            return lines.AsReadOnly();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Failed to read console buffer.", ex);
        }
    }
}
