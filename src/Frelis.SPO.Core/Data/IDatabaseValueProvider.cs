namespace Frelis.SPO.Core.Data;

/// <summary>Marks a provider whose inserts leave out the columns the database fills (D-135, card P1.F20.6).</summary>
/// <remarks>A model with such a column on a provider without this fails at activation (SPO1505).</remarks>
internal interface IDatabaseValueProvider;
