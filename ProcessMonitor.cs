using System.Runtime.InteropServices;

namespace Aisha;

internal sealed class ProcessMonitor
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const int PROCESS_BASIC_INFORMATION_CLASS = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref PROCESS_BASIC_INFORMATION processInformation,
        int processInformationLength,
        out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly int _shellPid;
    private readonly int _ownPid;

    public ProcessMonitor(int shellPid)
    {
        _ownPid = Environment.ProcessId;
        _shellPid = shellPid;
    }

    public static int GetParentShellPid()
    {
        var ownPid = Environment.ProcessId;

        return GetParentProcessId(ownPid);
    }

    public async Task WaitForCommandCompletionAsync(int pollingIntervalMs = 50, int initialDelayMs = 50)
    {
        await Task.Delay(initialDelayMs);

        while (true)
        {
            var childProcesses = GetChildProcesses(_shellPid);
            var relevantChildren = childProcesses.Where(pid => pid != _ownPid).ToList();

            if (relevantChildren.Count == 0)
            {
                return;
            }

            await Task.Delay(pollingIntervalMs);
        }
    }

    private static int GetParentProcessId(int processId)
    {
        var handle = System.Diagnostics.Process.GetProcessById(processId).Handle;
        var info = new PROCESS_BASIC_INFORMATION();
        var infoSize = Marshal.SizeOf(info);

        var status = NtQueryInformationProcess(handle, PROCESS_BASIC_INFORMATION_CLASS, ref info, infoSize, out _);

        if (status != 0)
        {
            throw new InvalidOperationException($"NtQueryInformationProcess failed with status: {status}");
        }

        return info.InheritedFromUniqueProcessId.ToInt32();
    }

    private static List<int> GetChildProcesses(int parentPid)
    {
        var children = new List<int>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);

        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return children;
        }

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };

            if (!Process32First(snapshot, ref entry))
            {
                return children;
            }

            do
            {
                if (entry.th32ParentProcessID == parentPid)
                {
                    children.Add((int)entry.th32ProcessID);
                }
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return children;
    }
}

