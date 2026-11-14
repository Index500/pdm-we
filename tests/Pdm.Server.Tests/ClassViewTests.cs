using Pdm.Client;
using Pdm.Contracts;

namespace Pdm.Server.Tests;

/// <summary>Erweiterung E11: Klassen mit eigenen Feldern (Blechteil), Ansichten (Offene Freigaben), Mappen (Wiederholteile).</summary>
public sealed class ClassViewTests
{
    private const string Alice = "WAGNER\\alice";
    private const string Bob = "WAGNER\\bob";

    private static async Task<(Guid Asm, Guid Sheet, Guid Plain)> SetAsync(PdmClient client, TestWorkspace ws)
    {
        var a = ws.Write("25031/01_Baugruppe/25031.iam", "ASM");
        var b = ws.Write("25031/02_Bauteile/Blech_1000.ipt", "SHEET");
        var p = ws.Write("25031/02_Bauteile/Rohr.ipt", "TUBE");
        var r = (await new CheckInBuilder(ws.Root)
            .AddFile(a, CadSystem.Inventor, DocumentKind.Assembly)
            .AddFile(b, CadSystem.Inventor, DocumentKind.Part, new Dictionary<string, string> { [PdmPropertyNames.SubType] = "SheetMetal", ["WERKSTOFF"] = "S235" })
            .AddFile(p, CadSystem.Inventor, DocumentKind.Part)
            .AddReference(a, b).AddReference(a, p)
            .ExecuteAsync(client)).Result.Files;
        Guid Id(string end) => r.Single(f => f.ClientId.EndsWith(end)).DocumentId;
        return (Id(".iam"), Id("Blech_1000.ipt"), Id("Rohr.ipt"));
    }

    [Fact]
    public async Task Blechteil_wird_automatisch_eingeordnet_und_hat_Material_Dicke_Oberflaeche()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, sheet, plain) = await SetAsync(client, ws);

        var blech = Assert.Single(await client.GetClassesAsync());
        Assert.Equal("Blechteil", blech.Name);
        Assert.Equal(["Material", "Dicke (mm)", "Oberfläche"], blech.Fields.Select(f => f.Label));

        var doc = (await client.GetDocumentAsync(sheet)).Summary;
        Assert.Equal(blech.Id, doc.ClassId);
        Assert.Equal("Blechteil", doc.ClassName);
        Assert.Null((await client.GetDocumentAsync(plain)).Summary.ClassId);

        var fields = await client.GetFieldsAsync(sheet);
        var material = fields.Single(f => f.Key == "blech.material");
        Assert.Equal(("Blechteil", "S235", true), (material.ClassName, material.FileValue, material.Required));
        Assert.Equal(FieldType.Choice, fields.Single(f => f.Key == "blech.oberflaeche").Type);
        Assert.DoesNotContain(await client.GetFieldsAsync(plain), f => f.Key.StartsWith("blech."));      // Maske je Klasse

        var saved = await client.SetFieldsAsync(sheet, new Dictionary<string, string?> { ["blech.material"] = "S235", ["blech.dicke"] = "6", ["blech.oberflaeche"] = "verzinkt" });
        Assert.Equal("6", saved.Single(f => f.Key == "blech.dicke").Value);
        Assert.True(saved.Single(f => f.Key == "blech.material").InSync);

        var wrongNumber = await Assert.ThrowsAsync<PdmClientException>(() => client.SetFieldsAsync(sheet, new Dictionary<string, string?> { ["blech.dicke"] = "sechs" }));
        Assert.Contains("muss eine Zahl sein", string.Join(" ", wrongNumber.Problem.Details ?? []));
        var wrongChoice = await Assert.ThrowsAsync<PdmClientException>(() => client.SetFieldsAsync(sheet, new Dictionary<string, string?> { ["blech.oberflaeche"] = "golden" }));
        Assert.Contains("erlaubt sind", string.Join(" ", wrongChoice.Problem.Details ?? []));
        var notInClass = await Assert.ThrowsAsync<PdmClientException>(() => client.SetFieldsAsync(plain, new Dictionary<string, string?> { ["blech.dicke"] = "3" }));
        Assert.Equal(PdmProblemCodes.InvalidRequest, notInClass.Problem.Code);

        // Klasse von Hand setzen und filtern
        await client.SetDocumentClassAsync(plain, blech.Id);
        Assert.Equal(2, (await client.SearchAsync(new DocumentFilter(ClassId: blech.Id))).Count);
    }

    [Fact]
    public async Task Ansicht_Offene_Freigaben_und_persoenliche_Ansichten()
    {
        using var server = new PdmTestServer(new Dictionary<string, string> { ["Pdm:Derivatives:OnRelease"] = "false" });
        using var ws = new TestWorkspace();
        var alice = server.ClientFor(Alice);
        var bob = server.ClientFor(Bob);
        await alice.GetMeAsync();                                                              // Alice ist Admin
        var (asm, sheet, plain) = await SetAsync(alice, ws);
        await alice.ChangeStateAsync(LifecycleAction.Submit, [asm, sheet, plain]);

        var views = await bob.GetViewsAsync();
        var open = Assert.Single(views, v => v.Name == "Offene Freigaben");
        Assert.True(open.Shared);
        var hits = await bob.SearchAsync(new DocumentFilter(open.Query, open.ProjectId, open.State, open.Kind, open.ClassId, LockedOnly: open.LockedOnly));
        Assert.Equal(3, hits.Count);
        await bob.ChangeStateAsync(LifecycleAction.Release, [asm, sheet, plain]);
        Assert.Empty(await bob.SearchAsync(new DocumentFilter(State: LifecycleState.InReview)));

        var mine = await bob.SaveViewAsync(new ViewSaveRequest(null, "Meine Baugruppen", false, null, null, DocumentKind.Assembly, null, null, false, ["Projekt"]));
        Assert.Equal(["Projekt"], mine.HiddenColumns);
        Assert.Contains(await bob.GetViewsAsync(), v => v.Name == "Meine Baugruppen");
        Assert.DoesNotContain(await alice.GetViewsAsync(), v => v.Name == "Meine Baugruppen");       // persoenlich
        Assert.Single(await bob.SearchAsync(new DocumentFilter(Kind: DocumentKind.Assembly)));

        var shared = await Assert.ThrowsAsync<PdmClientException>(() => bob.SaveViewAsync(new ViewSaveRequest(null, "Für alle", true, null, null, null, null, null, false, null)));
        Assert.Equal(PdmProblemCodes.Forbidden, shared.Problem.Code);
        await bob.DeleteViewAsync(mine.Id);
        Assert.DoesNotContain(await bob.GetViewsAsync(), v => v.Name == "Meine Baugruppen");
    }

    [Fact]
    public async Task Mappe_Wiederholteile_sammelt_Dokumente_quer_zu_Projekten()
    {
        using var server = new PdmTestServer();
        using var ws = new TestWorkspace();
        var client = server.ClientFor(Alice);
        var (_, sheet, plain) = await SetAsync(client, ws);
        var other = ws.Write("26001/02_Bauteile/Lasche.ipt", "LASCHE");
        var otherId = (await new CheckInBuilder(ws.Root).AddFile(other, CadSystem.Inventor, DocumentKind.Part).ExecuteAsync(client)).Result.Files[0].DocumentId;

        var folder = await client.SaveCollectionAsync(new CollectionSaveRequest(null, "Wiederholteile", "Teile, die in mehreren Aufträgen vorkommen"));
        Assert.Equal(3, await client.AddToCollectionAsync(folder.Id, [sheet, plain, otherId]));
        Assert.Equal(0, await client.AddToCollectionAsync(folder.Id, [sheet]));                    // doppelt wird uebergangen

        var content = await client.SearchAsync(new DocumentFilter(CollectionId: folder.Id));
        Assert.Equal(["Blech_1000.ipt", "Lasche.ipt", "Rohr.ipt"], content.Select(d => d.FileName).Order());
        Assert.Equal(3, Assert.Single(await client.GetCollectionsAsync()).Count);

        Assert.Equal(1, await client.RemoveFromCollectionAsync(folder.Id, [plain]));
        Assert.Equal(2, (await client.SearchAsync(new DocumentFilter(CollectionId: folder.Id))).Count);
        await client.DeleteCollectionAsync(folder.Id);
        Assert.Empty(await client.GetCollectionsAsync());
        Assert.Equal(4, (await client.SearchAsync()).Count);                                       // Dokumente bleiben
    }

    [Fact]
    public async Task Klassen_verwaltet_nur_der_Admin_und_Regeln_werden_geprueft()
    {
        using var server = new PdmTestServer();
        var alice = server.ClientFor(Alice);
        await alice.GetMeAsync();
        var bob = server.ClientFor(Bob);
        var request = new ClassSaveRequest(null, "Kaufteil-Zeichnung", ClassTarget.Document, null, "Kind=Drawing",
            [new ClassFieldInfo("kauf.lieferant", "Lieferant", FieldType.Text)]);

        var denied = await Assert.ThrowsAsync<PdmClientException>(() => bob.SaveClassAsync(request));
        Assert.Equal(PdmProblemCodes.Forbidden, denied.Problem.Code);
        var badRule = await Assert.ThrowsAsync<PdmClientException>(() => alice.SaveClassAsync(request with { AutoRule = "Farbe=rot" }));
        Assert.Equal(PdmProblemCodes.InvalidRequest, badRule.Problem.Code);
        var duplicateKey = await Assert.ThrowsAsync<PdmClientException>(() => alice.SaveClassAsync(request with { Fields = [new ClassFieldInfo("blech.dicke", "Dicke", FieldType.Number)] }));
        Assert.Contains("schon vergeben", duplicateKey.Problem.Message);

        var saved = await alice.SaveClassAsync(request);
        Assert.Equal(2, (await alice.GetClassesAsync()).Count);
        Assert.Equal("Kind=Drawing", saved.AutoRule);
    }
}
