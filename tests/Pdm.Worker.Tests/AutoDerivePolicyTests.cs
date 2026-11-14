using Pdm.Derivatives;

namespace Pdm.Worker.Tests;

/// <summary>E7c: Ableitungen ohne Klick im HiCAD-Plugin – wann es losgeht und wann es aufhoert.</summary>
public sealed class AutoDerivePolicyTests
{
    private static readonly DateTime T0 = new(2026, 11, 14, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Startet_erst_nach_Leerlauf_ohne_Dialog_und_ohne_laufende_Aktion()
    {
        var p = new AutoDerivePolicy(TimeSpan.FromMinutes(5));
        Assert.False(p.ShouldPoll(TimeSpan.FromMinutes(4), busy: false, hostBlocked: false, T0));    // zu kurz
        Assert.False(p.ShouldPoll(TimeSpan.FromMinutes(6), busy: true, hostBlocked: false, T0));     // Panel beschaeftigt
        Assert.False(p.ShouldPoll(TimeSpan.FromMinutes(6), busy: false, hostBlocked: true, T0));     // modaler Dialog offen
        Assert.True(p.ShouldPoll(TimeSpan.FromMinutes(6), busy: false, hostBlocked: false, T0));
    }

    [Fact]
    public void Fragt_den_Server_hoechstens_einmal_je_Intervall()
    {
        var p = new AutoDerivePolicy(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        var idle = TimeSpan.FromMinutes(10);
        Assert.True(p.ShouldPoll(idle, false, false, T0));
        Assert.False(p.ShouldPoll(idle, false, false, T0.AddSeconds(30)));
        Assert.True(p.ShouldPoll(idle, false, false, T0.AddSeconds(61)));
    }

    [Fact]
    public void Hoert_zwischen_Auftraegen_auf_sobald_wieder_eingegeben_wurde()
    {
        // Runde laeuft seit 3 min; Leerlauf 8 min = keine Eingabe seither, Leerlauf 1 min = Eingabe vor 1 min
        Assert.True(AutoDerivePolicy.ShouldContinue(TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(3)));
        Assert.False(AutoDerivePolicy.ShouldContinue(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3)));
    }

    [Fact]
    public void Leerlauf_aus_Umgebung_oder_client_json_0_schaltet_aus()
    {
        Assert.Equal(AutoDerivePolicy.DefaultIdle, AutoDerivePolicy.ParseIdle(null, null));
        Assert.Equal(TimeSpan.FromMinutes(10), AutoDerivePolicy.ParseIdle(null, 10));
        Assert.Equal(TimeSpan.FromSeconds(20), AutoDerivePolicy.ParseIdle("20", 10));                  // Umgebung (Tests) gewinnt
        var off = new AutoDerivePolicy(AutoDerivePolicy.ParseIdle(null, 0));
        Assert.False(off.Enabled);
        Assert.False(off.ShouldPoll(TimeSpan.FromHours(1), false, false, T0));
    }
}
