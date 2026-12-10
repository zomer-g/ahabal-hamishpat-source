namespace Ahabal.Core.Soap;

/// <summary>
/// Produces RequestId values.
///
/// The field must be a 32-bit integer. The 2018 spec calls it "a unique identifier" and
/// shows a numeric example, which reads like it would accept a GUID — it does not, and
/// sending one returns the unhelpful error 1849.
///
/// Seconds-since-2020 plus a counter gives values that are unique, increasing, and small
/// enough to stay inside Int32 well past the useful life of this software.
/// </summary>
public sealed class RequestIdGenerator(DateTimeOffset? epoch = null)
{
    private static readonly DateTimeOffset DefaultEpoch = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly DateTimeOffset _epoch = epoch ?? DefaultEpoch;
    private int _counter;

    public int Next()
    {
        var seconds = (int)(DateTimeOffset.UtcNow - _epoch).TotalSeconds;
        return seconds + Interlocked.Increment(ref _counter);
    }
}
