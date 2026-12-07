namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// A provider whose migrations can switch tenant mode (D-88, card P1.F10.3b-1). A model in tenant mode that applies or requires migrations
/// on any other provider is refused at activation (SPO1148), so a switch that cannot run fails closed.
/// </summary>
internal interface ITenantSwitchProvider;
