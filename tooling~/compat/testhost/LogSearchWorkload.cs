namespace WallstopStudios.DxCommandTerminal.TestHost
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using Backend;
    using UI;

    internal static class LogSearchWorkload
    {
        private const int LogCount = 10_000;
        private const int SampleCount = 1_000;

        internal static int Run(string mode)
        {
            bool clock = string.Equals(mode, "ticks", StringComparison.Ordinal);
            bool allocations = string.Equals(mode, "bytes", StringComparison.Ordinal);
            if (!clock && !allocations && !string.Equals(mode, "instructions", StringComparison.Ordinal))
            {
                return 2;
            }

            LogItem[] logs = new LogItem[LogCount];
            LogItem[] matches = new LogItem[LogCount];
            LogFilter filter = new();
            filter.SetQuery("timeout");
            for (int index = 0; index < LogCount; ++index)
            {
                string status = index % 10 == 0 ? "Timeout" : "Completed";
                string message = status + " while loading chunk " + index.ToString(CultureInfo.InvariantCulture);
                logs[index] = new LogItem(TerminalLogType.Message, message, string.Empty);
            }

            for (int i = 0; i < 32; ++i)
            {
                filter.Apply(logs, logs.Length, matches);
            }

            if (allocations)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                byte[] control = new byte[4096];
                long measured = GC.GetAllocatedBytesForCurrentThread() - before;
                GC.KeepAlive(control);
                if (measured < control.Length)
                {
                    throw new InvalidOperationException("The allocation counter missed the 4096-byte control.");
                }
            }

            long[] samples = new long[SampleCount];
            for (int index = 0; index < SampleCount; ++index)
            {
                long start =
                    clock ? Stopwatch.GetTimestamp()
                    : allocations ? GC.GetAllocatedBytesForCurrentThread()
                    : 0;
                int count = filter.Apply(logs, logs.Length, matches);
                long stop =
                    clock ? Stopwatch.GetTimestamp()
                    : allocations ? GC.GetAllocatedBytesForCurrentThread()
                    : 0;
                samples[index] = stop - start;
                if (count != LogCount / 10 || filter.TotalCount != LogCount || matches[count - 1].Sequence != logs[LogCount - 10].Sequence)
                {
                    throw new InvalidOperationException("The log search returned an unexpected count or last result.");
                }
            }

            Console.WriteLine(Stopwatch.Frequency);
            Console.WriteLine(string.Join(",", samples));
            return 0;
        }
    }
}
