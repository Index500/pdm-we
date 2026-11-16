using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Client.Windows.Tests;

public sealed class JobOverviewTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    private static JobInfo Job(JobStatus status, DerivativeFormat format = DerivativeFormat.Pdf, int minutesAgo = 5, string? worker = null, string? message = null,
        DateTime? started = null, DateTime? finished = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "25031", "Rahmen.idw", 2, format, JobTrigger.Manual, status, "WAGNER\\alice",
            Now.AddMinutes(-minutesAgo), started, finished, worker, worker is null ? 0 : 1, message, null);

    private static WorkerInfo Worker(string name, int secondsAgo, string? current = null, params DerivativeFormat[] formats) =>
        new(name, "WAGNER\\cad", formats.Length > 0 ? formats : [DerivativeFormat.Pdf, DerivativeFormat.Dwg, DerivativeFormat.Step, DerivativeFormat.Dxf],
            [CadSystem.Inventor], Now.AddSeconds(-secondsAgo), current);

    [Fact]
    public void Worker_aktiv_still_oder_bei_der_Arbeit()
    {
        Assert.Equal("CAD01 (Inventor: PDF, DWG, STEP, DXF) · aktiv, wartet auf Aufträge", JobOverview.WorkerText(Worker("CAD01", 8), Now));
        Assert.Equal("CAD01 (Inventor: PDF, DWG, STEP, DXF) · keine Meldung seit 12 min", JobOverview.WorkerText(Worker("CAD01", 12 * 60), Now));
        // waehrend eines langen Auftrags fragt der Worker nicht ab, gilt aber als aktiv
        var busy = Worker("CAD01", 20 * 60, "Rahmen.idw (Pdf)");
        Assert.True(JobOverview.IsActive(busy, Now));
        Assert.EndsWith("aktiv, arbeitet an Rahmen.idw (Pdf)", JobOverview.WorkerText(busy, Now));
        Assert.Equal("2 Tagen", JobOverview.Ago(TimeSpan.FromHours(50)));
        Assert.Equal("Vorschau", JobOverview.Name(DerivativeFormat.Preview));
    }

    [Fact]
    public void Warnung_nur_wenn_Auftraege_liegen_bleiben()
    {
        var waiting = new[] { Job(JobStatus.Queued, minutesAgo: 10), Job(JobStatus.Queued, DerivativeFormat.Dxf, minutesAgo: 10) };
        Assert.Null(JobOverview.Warning([Job(JobStatus.Queued, minutesAgo: 1)], [], Now));                 // gerade erst angelegt
        Assert.Contains("seit dem Serverstart hat sich kein Worker gemeldet", JobOverview.Warning(waiting, [], Now));
        Assert.Contains("kein Worker ist aktiv", JobOverview.Warning(waiting, [Worker("CAD01", 600)], Now));
        Assert.Null(JobOverview.Warning(waiting, [Worker("CAD01", 5)], Now));
        Assert.Equal("Für DXF ist kein aktiver Worker eingerichtet, diese Aufträge bleiben liegen.",
            JobOverview.Warning(waiting, [Worker("CAD01", 5, null, DerivativeFormat.Pdf)], Now));
    }

    [Fact]
    public void Suche_und_Dauer()
    {
        var job = Job(JobStatus.Failed, worker: "CAD01", message: "Inventor: Lizenz nicht verfügbar",
            started: Now.AddSeconds(-95), finished: Now.AddSeconds(-10));
        Assert.True(JobOverview.Matches(job, "rahmen lizenz"));
        Assert.True(JobOverview.Matches(job, "cad01"));
        Assert.True(JobOverview.Matches(job, " "));
        Assert.False(JobOverview.Matches(job, "rahmen halter"));
        Assert.Equal("1 min 25 s", JobOverview.Duration(job, Now));
        Assert.Equal("", JobOverview.Duration(Job(JobStatus.Queued), Now));
        Assert.Equal("30 s", JobOverview.Duration(Job(JobStatus.Running, started: Now.AddSeconds(-30)), Now));
    }
}
