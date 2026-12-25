using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Statements of the company mode guide on the less used paths: set statements and a child ObjectSpace.</summary>
public abstract class CompanyProofTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000007ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000007cb");

    private SpoModel Model() => new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().Build(NewProvider());

    private ISpoObjectSpace Open(SpoModel model, Guid current, params Guid[] alsoActive) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = current;
            foreach (var company in alsoActive)
                b.ActiveCompanyIds.Add(company);
        }));

    // Company A: invoice 1 with line 1 and tag "a"; company B: invoice 11 with line 11 and tag "b".
    private SpoModel Seeded()
    {
        var model = Model();
        foreach (var (company, name, at) in new[] { (CompanyA, "a", 1), (CompanyB, "b", 11) })
        {
            using var space = Open(model, company);
            var invoice = space.CreateObject<CmInvoice>(at);
            invoice.Text = name;
            invoice.Lines.Add(space.CreateObject<CmLine>(at));
            var tag = space.CreateObject<CmTag>(name);
            tag.Name = name;
            invoice.Tags.Add(tag);
            space.CommitChanges();
        }
        return model;
    }

    private (string Text, int Lines, int Tags) State(SpoModel model, Guid company, int invoiceId)
    {
        using var space = Open(model, company);
        var invoice = space.GetObjectByKey<CmInvoice>(invoiceId)!;
        return (invoice.Text, invoice.Lines.Count, invoice.Tags.Count);
    }

    private long Rows(string table, string id, Guid company) =>
        Convert.ToInt64(Db.Scalar($"SELECT COUNT(*) FROM \"{table}\" WHERE \"Id\" = {id} AND \"CompanyId\" = {Db.GuidLiteral(company)}"),
            CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void SetStatementsReachOnlyTheActiveCompaniesRowsAndLinkRows()
    {
        var model = Seeded();

        using (var a = Open(model, CompanyA))
        {
            Assert.Equal(1, a.Query<CmInvoice>().ExecuteUpdate(s => s.Set(x => x.Text, "changed")));
            Assert.Equal(1, a.Query<CmLine>().ExecuteDelete());
            Assert.Equal(1, a.Query<CmTag>().ExecuteDelete()); // its link rows go first
            Assert.Equal(0, a.Query<CmInvoice>().Where(x => x.Id == 11).ExecuteUpdate(s => s.Set(x => x.Text, "reached")));
        }

        Assert.Equal(("changed", 0, 0), State(model, CompanyA, 1));
        Assert.Equal(("b", 1, 1), State(model, CompanyB, 11));
    }

    [ConformanceFact]
    public void WhatAChildObjectSpacePlacesInACompanyIsSavedThere()
    {
        var model = Seeded();

        using (var parent = Open(model, CompanyA, CompanyB))
        {
            using var child = parent.CreateNestedObjectSpace();
            var customer = child.CreateObject<CmCustomer>(20);
            child.SetCompanyOf(customer, CompanyB);
            // A new line of company B's invoice takes its owner's company, not the current one.
            child.GetObjectByKey<CmInvoice>(11)!.Lines.Add(child.CreateObject<CmLine>(21));
            child.CommitChanges();
            parent.CommitChanges();
        }

        Assert.Equal(1, Rows("CmCustomer", "20", CompanyB));
        Assert.Equal(1, Rows("CmLine", "21", CompanyB));
        using var a = Open(model, CompanyA);
        Assert.Null(a.GetObjectByKey<CmCustomer>(20));
        Assert.Null(a.GetObjectByKey<CmLine>(21));
    }
}
