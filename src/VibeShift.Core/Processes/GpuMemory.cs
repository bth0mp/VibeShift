using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VibeShift.Core.Processes;

/// <summary>
/// Graphics memory in use by each process (Task Manager's "Dedicated GPU memory"), from Windows' own counters.
/// A local AI model holds gigabytes of it, and a game wants it even more than it wants RAM.
/// </summary>
public static partial class GpuMemory
{
    [GeneratedRegex(@"^pid_(\d+)_")]
    private static partial Regex ProcessId();

    /// <summary>Empty when Windows has no such counters: no graphics driver that reports them, or a remote session.</summary>
    public static IReadOnlyDictionary<int, long> ByProcess()
    {
        try
        {
            return ByProcess(Read());
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or OutOfMemoryException)
        {
            return new Dictionary<int, long>(); // an extra number on screen: never a reason for a refresh or a switch to fail
        }
    }

    /// <summary>
    /// Windows counts per process and per graphics card ("pid_1234_luid_0x00000000_0x00016221_phys_0"): a process's
    /// cards are added up. Anything that isn't a process with memory in use is left out.
    /// </summary>
    public static IReadOnlyDictionary<int, long> ByProcess(IEnumerable<(string Instance, long Bytes)> counters)
    {
        var total = new Dictionary<int, long>();
        foreach (var (instance, bytes) in counters)
        {
            if (bytes <= 0 || !int.TryParse(ProcessId().Match(instance).Groups[1].Value, out int pid) || pid <= 0) continue;
            total[pid] = total.GetValueOrDefault(pid) + bytes;
        }
        return total;
    }

    /// <summary>One reading of "GPU Process Memory(*)\Dedicated Usage". Any failure reads as no counters.</summary>
    private static List<(string, long)> Read()
    {
        var found = new List<(string, long)>();
        if (PdhOpenQuery(null, IntPtr.Zero, out IntPtr query) != 0) return found;
        try
        {
            // The English name, so it is found on a Windows in any language.
            if (PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out IntPtr counter) != 0) return found;
            if (PdhCollectQueryData(query) != 0) return found;
            // Ask for the size, then for the data. Twice at most: a process starting in between makes the list longer.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                int size = 0;
                if (PdhGetFormattedCounterArray(counter, FormatLarge, ref size, out _, IntPtr.Zero) != MoreData || size <= 0) return found;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int status = PdhGetFormattedCounterArray(counter, FormatLarge, ref size, out int count, buffer);
                    if (status == MoreData) continue;
                    if (status != 0) return found;
                    int itemSize = Marshal.SizeOf<CounterItem>();
                    for (int i = 0; i < count && (i + 1) * itemSize <= size; i++)
                    {
                        var item = Marshal.PtrToStructure<CounterItem>(buffer + i * itemSize);
                        if (item.Status is ValidData or NewData && Marshal.PtrToStringUni(item.Name) is { } name) found.Add((name, item.Value));
                    }
                    return found;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return found;
        }
        finally { PdhCloseQuery(query); }
    }

    private const uint FormatLarge = 0x00000400; // PDH_FMT_LARGE: 64-bit whole numbers
    private const int MoreData = unchecked((int)0x800007D2); // PDH_MORE_DATA
    private const uint ValidData = 0, NewData = 1;

    /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W: the instance's name, then its status and value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public long Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? source, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int bufferSize, out int itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);
}
