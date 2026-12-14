namespace ClashSmartWatchdog;

internal readonly record struct SpeedProbeReading(double Mbps, string Endpoint, bool Reliable, long Bytes, double BodySeconds)
{
    internal bool Measured => double.IsFinite(Mbps) && Mbps > 0;
    internal static SpeedProbeReading Fixture(double value) => new(value, "fixture", true, 1048576, .1);
}

/// <summary>
/// Strictly bounded and cancellation-aware throughput body reader. A misbehaving
/// speed endpoint cannot keep the Watchdog engine stuck in a streaming read.
/// </summary>
internal static class SpeedProbeTransfer
{
    internal static async Task<long> CountBytesAsync(Stream stream, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read <= 0) return total;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("Mihomo speed test response exceeds the configured download limit.");
        }
    }

    internal static async Task<(long Bytes, long TimedBytes, double Seconds)> ReadMeasurementAsync(
        Stream stream, int expectedBytes, Action<int> consume, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        int warmup = Math.Min(buffer.Length, expectedBytes / 4);
        long total = 0, timedStart = 0;
        while (total < expectedBytes)
        {
            ct.ThrowIfCancellationRequested();
            int limit = (int)Math.Min(buffer.Length, (total < warmup ? warmup : expectedBytes) - total);
            int read = await stream.ReadAsync(buffer.AsMemory(0, limit), ct).ConfigureAwait(false);
            if (read <= 0) throw new InvalidDataException("Тестовый файл получен не полностью");
            consume(read);
            total += read;
            if (total == warmup) timedStart = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        return (total, total - warmup, System.Diagnostics.Stopwatch.GetElapsedTime(timedStart).TotalSeconds);
    }

    // A full 1 MiB transfer has 960 KiB left after the warmup. At
    // 300 Mbps that takes about 26 ms. Do not exclude such a node solely
    // because of the old 50 ms threshold; smaller retries remain stricter.
    internal static bool IsRankingSample(long timedBytes, double seconds) =>
        timedBytes >= 131072 && double.IsFinite(seconds) &&
        seconds >= (timedBytes >= 983040 ? .020 : .050);

    internal static bool RunSelfTest()
    {
        try
        {
            if (!IsRankingSample(983040, 983040 * 8.0 / 300_000_000) ||
                !IsRankingSample(196608, .05) ||
                IsRankingSample(983040, .001) || IsRankingSample(196608, .02) ||
                IsRankingSample(983040, double.NaN) || IsRankingSample(983040, double.PositiveInfinity) ||
                IsRankingSample(65536, 1)) return false;

            using var normal = new MemoryStream(new byte[8192]);
            if (CountBytesAsync(normal, 8192, CancellationToken.None).GetAwaiter().GetResult() != 8192)
                return false;

            using var oversized = new MemoryStream(new byte[8193]);
            try
            {
                _ = CountBytesAsync(oversized, 8192, CancellationToken.None).GetAwaiter().GetResult();
                return false;
            }
            catch (InvalidDataException) { }

            // Mimic a server that has sent HTTP 200 headers but never delivers
            // another body byte. The exact same body-read path MUST cancel.
            using var stalled = new NeverEndingStream();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            try
            {
                _ = CountBytesAsync(stalled, 8192, cts.Token)
                    .WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                return false;
            }
            catch (OperationCanceledException) { }
            return true;
        }
        catch { return false; }
    }

    private sealed class NeverEndingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => new(WaitForCancel(ct));
        private static async Task<int> WaitForCancel(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return 0;
        }
    }
}
