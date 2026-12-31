namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Model-wide audit trail settings configured via <c>SpoModelBuilder.UseAudit</c> (D-92, card P1.F15.1).</summary>
/// <remarks>Experimental (D-64). Every option has a safe default: blocking read audits, 1 000 read keys per query, 30 s seal lag, and client info off.</remarks>
public sealed class SpoAuditOptions
{
    /// <summary>Default maximum number of row keys recorded per read audit entry.</summary>
    public const int DefaultReadKeyCap = 1000;

    /// <summary>Default seal lag (30 seconds); must exceed the model's lock wait.</summary>
    public static readonly TimeSpan DefaultSealLag = TimeSpan.FromSeconds(30);

    /// <summary>Default background sealer polling interval (1 second).</summary>
    public static readonly TimeSpan DefaultSealInterval = TimeSpan.FromSeconds(1);

    /// <summary>Default maximum number of entries sealed in one background sealer batch (500).</summary>
    public const int DefaultSealBatchSize = 500;

    internal SpoAuditOptions()
    {
    }

    /// <summary>What happens when a read audit row cannot be written. Default: <see cref="SpoAuditFailure.Block"/>.</summary>
    public SpoAuditFailure FailureMode { get; private set; } = SpoAuditFailure.Block;

    /// <summary>Maximum number of row keys recorded in <c>spo_audit_read_key</c> per read. Default: 1 000.</summary>
    public int ReadKeyCapValue { get; private set; } = DefaultReadKeyCap;

    /// <summary>Minimum age of an entry before the sealer assigns its sequence number and seals it. Default: 30 seconds.</summary>
    public TimeSpan SealLagValue { get; private set; } = DefaultSealLag;

    /// <summary>Whether client address/agent metadata is captured on audit entries. Default: false (an IP address is personal data).</summary>
    public bool CapturesClientInfo { get; private set; }

    /// <summary>Whether tamper-evident sealing is explicitly disabled (allowed only by calling <see cref="NoSeals"/>). Default: false.</summary>
    public bool SealsDisabled { get; private set; }

    /// <summary>How often the background sealer checks for entries past <see cref="SealLagValue"/>. Default: 1 second.</summary>
    public TimeSpan SealIntervalValue { get; private set; } = DefaultSealInterval;

    /// <summary>Maximum number of entries sealed per batch. Default: 500.</summary>
    public int SealBatchSizeValue { get; private set; } = DefaultSealBatchSize;

    /// <summary>Sets what happens when a read audit row cannot be written.</summary>
    /// <param name="mode">The behavior when writing an audit entry for a read fails.</param>
    public SpoAuditOptions ReadAuditFailure(SpoAuditFailure mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        FailureMode = mode;
        return this;
    }

    /// <summary>Sets the maximum number of row keys recorded per read audit entry (0 disables key recording).</summary>
    /// <param name="cap">The maximum number of recorded keys per entry, or zero to omit keys.</param>
    public SpoAuditOptions ReadKeyCap(int cap)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cap);
        ReadKeyCapValue = cap;
        return this;
    }

    /// <summary>Sets the seal lag; must be positive and longer than the model's lock wait (checked at activation, <c>SPO1380</c>).</summary>
    /// <param name="lag">The minimum age of an audit entry before the background process seals it.</param>
    public SpoAuditOptions SealLag(TimeSpan lag)
    {
        if (lag <= TimeSpan.Zero || lag == Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(lag));
        SealLagValue = lag;
        return this;
    }

    /// <summary>Turns capture of client address/agent metadata on or off (off by default).</summary>
    /// <param name="capture">Whether to record client address and agent metadata.</param>
    public SpoAuditOptions CaptureClientInfo(bool capture = true)
    {
        CapturesClientInfo = capture;
        return this;
    }

    /// <summary>
    /// Explicitly disables tamper-evident audit sealing when no tenant key provider is configured (D-92, card P1.F15.13).
    /// Without a key provider and without calling <see cref="NoSeals"/>, activation fails closed with <c>SPO1387</c>.
    /// </summary>
    /// <param name="disabled">Whether to disable audit sealing.</param>
    public SpoAuditOptions NoSeals(bool disabled = true)
    {
        SealsDisabled = disabled;
        return this;
    }

    /// <summary>Sets how often the background sealer runs.</summary>
    /// <param name="interval">The positive time between scheduled seal checks.</param>
    public SpoAuditOptions SealInterval(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero || interval == Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(interval));
        SealIntervalValue = interval;
        return this;
    }

    /// <summary>Sets the maximum number of entries sealed in one batch.</summary>
    /// <param name="batchSize">The maximum entries per seal batch.</param>
    public SpoAuditOptions SealBatchSize(int batchSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        SealBatchSizeValue = batchSize;
        return this;
    }

    internal SpoAuditOptions Clone() => new()
    {
        FailureMode = FailureMode,
        ReadKeyCapValue = ReadKeyCapValue,
        SealLagValue = SealLagValue,
        CapturesClientInfo = CapturesClientInfo,
        SealsDisabled = SealsDisabled,
        SealIntervalValue = SealIntervalValue,
        SealBatchSizeValue = SealBatchSizeValue,
    };
}
