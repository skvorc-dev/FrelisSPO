namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// A provider whose migrations can mark and unmark company-owned classes that have rows and switch the counter table's company column
/// (D-159, card P1.F10.5c-1). Any other provider refuses such a migration at scaffold time and at activation (SPO1159, temporary).
/// </summary>
internal interface ICompanySwitchProvider;
