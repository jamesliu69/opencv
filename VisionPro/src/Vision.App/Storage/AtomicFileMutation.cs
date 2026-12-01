using System.Diagnostics;

namespace VisionPro
{
    /// <summary>Only retry an individual atomic filesystem operation, never the surrounding transaction.</summary>
    internal static class AtomicFileMutation
    {
        private static readonly TimeSpan FileRetryLimit = TimeSpan.FromSeconds(3);

        internal static bool IsTransientWindowsLock(Exception error) => OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException && error.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020) or unchecked((int)0x80070021);

        internal static void RetryFileMutation(Action operation)
        {
            var timer = Stopwatch.StartNew();
            int delay = 20;

            while(true)
            {
                try
                {
                    operation();
                    return;
                }
                catch(Exception error) when(IsTransientWindowsLock(error) && timer.Elapsed < FileRetryLimit)
                {
                    int remaining = (int)(FileRetryLimit - timer.Elapsed).TotalMilliseconds;

                    if(remaining <= 0)
                    {
                        throw;
                    }
                    Thread.Sleep(Math.Min(delay, remaining));
                    delay = Math.Min(delay * 2, 200);
                }
            }
        }
    }
}
