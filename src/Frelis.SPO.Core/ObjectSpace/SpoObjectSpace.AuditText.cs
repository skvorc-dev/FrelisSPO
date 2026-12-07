using System.Runtime.CompilerServices;
using System.Text;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// The audit reason and correlation id an application gives its next commit (card P1.F26.47). Cleared when that commit succeeds, so they
// never label a later, unrelated one; kept when it fails, so a retry carries them. A remote ObjectSpace sends them with the change set and
// the server ObjectSpace takes them through these same members, so both sides have one rule.
internal sealed partial class SpoObjectSpace
{
    private sealed class AuditTexts
    {
        public string? Reason;
        public string? Correlation;
    }

    // Kept beside the ObjectSpace, so one that never sets them is not larger.
    private static readonly ConditionalWeakTable<SpoObjectSpace, AuditTexts> TextsBySpace = new();

    public string? AuditReason
    {
        get => TextsBySpace.TryGetValue(this, out var texts) ? texts.Reason : null;
        set => TextsFor(CheckAuditText(value, AuditTables.ReasonLength, nameof(AuditReason))).Reason = value;
    }

    public string? AuditCorrelationId
    {
        get => TextsBySpace.TryGetValue(this, out var texts) ? texts.Correlation : null;
        set => TextsFor(CheckAuditText(value, AuditTables.CorrelationLength, nameof(AuditCorrelationId))).Correlation = value;
    }

    // After a commit that stands (inside a transaction block: the block's) and after a rollback.
    internal void ClearAuditTexts()
    {
        if (TextsBySpace.TryGetValue(this, out var texts))
            (texts.Reason, texts.Correlation) = (null, null);
    }

    private AuditTexts TextsFor(string? checkedValue)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return TextsBySpace.GetOrCreateValue(this);
    }

    // Refused, never cleaned or cut: a value that is not stored as given must not look as if it were.
    private static string? CheckAuditText(string? value, int maxLength, string member)
    {
        if (value is null || (value.Length <= maxLength && !string.IsNullOrWhiteSpace(value) && IsPlainText(value)))
            return value;
        throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditTextInvalid, CoreMessages.AuditTextInvalid(member, maxLength));
    }

    // Well-formed UTF-16 without a control character.
    private static bool IsPlainText(string value)
    {
        var rest = value.AsSpan();
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out var rune, out var used) != System.Buffers.OperationStatus.Done || Rune.IsControl(rune))
                return false;
            rest = rest[used..];
        }
        return true;
    }
}
