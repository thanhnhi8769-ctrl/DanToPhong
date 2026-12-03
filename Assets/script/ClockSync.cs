using System;
using System.Threading;

public static class ClockSync
{
    private const int SampleCapacity = 5;
    private static readonly object Gate = new object();
    private static readonly (long Rtt, long Offset)[] Samples = new (long, long)[SampleCapacity];
    private static int nextSample;
    private static int sampleCount;
    private static long offsetMilliseconds;

    public static long ServerNow() =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + Interlocked.Read(ref offsetMilliseconds);

    public static double NowSeconds => ServerNow() / 1000.0;

    public static long OffsetMilliseconds => Interlocked.Read(ref offsetMilliseconds);

    public static void AddSample(long sentAtMs, long receivedAtMs, long serverAtMs)
    {
        if (sentAtMs <= 0 || receivedAtMs < sentAtMs || serverAtMs <= 0)
            return;

        long rtt = receivedAtMs - sentAtMs;
        long offset = serverAtMs - (sentAtMs + rtt / 2);
        lock (Gate)
        {
            Samples[nextSample] = (rtt, offset);
            nextSample = (nextSample + 1) % SampleCapacity;
            sampleCount = Math.Min(sampleCount + 1, SampleCapacity);

            long minimumRtt = long.MaxValue;
            long bestOffset = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                if (Samples[i].Rtt < minimumRtt)
                {
                    minimumRtt = Samples[i].Rtt;
                    bestOffset = Samples[i].Offset;
                }
            }
            Interlocked.Exchange(ref offsetMilliseconds, bestOffset);
        }
    }
}