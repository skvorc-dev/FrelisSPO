using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>References whose physical types match three existing primary key columns.</summary>
[SpoEntity("184b7591-1265-4dd5-99db-2b2cee6c6a03")]
public sealed partial class ExistingParityReference : SPOLiteObject<int>
{
    /// <summary>The GUID target.</summary>
    [SpoField(1), SpoAssociation("ExistingParityReference-Guid", ForeignKey = false)]
    public partial ExistingGuidKey? GuidTarget { get; set; }
    /// <summary>The string target.</summary>
    [SpoField(2), SpoAssociation("ExistingParityReference-Text", ForeignKey = false)]
    public partial ExistingParityTextKey? TextTarget { get; set; }
    /// <summary>The integral target.</summary>
    [SpoField(3), SpoAssociation("ExistingParityReference-Int", ForeignKey = false)]
    public partial ExistingIntKey? IntTarget { get; set; }
}
