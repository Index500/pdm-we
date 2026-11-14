using System;

namespace Pdm.Derivatives;

/// <summary>
/// Ableitungen ohne Klick (E7c): Wann darf das HiCAD-Plugin wartende Auftraege selbst abarbeiten? Nur wenn der Anwender eine
/// Weile nichts eingegeben hat (Maus/Tastatur, systemweit), HiCAD keinen modalen Dialog offen hat und gerade nichts anderes
/// laeuft. Den Server fragt es hoechstens alle <see cref="PollInterval"/>. Zwischen zwei Auftraegen wird abgebrochen,
/// sobald seit dem Start wieder eingegeben wurde (der laufende Auftrag wird noch fertig).
/// Reine Logik ohne HiCAD, damit sie testbar ist.
/// </summary>
public sealed class AutoDerivePolicy
{
    public static readonly TimeSpan DefaultIdle = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMinutes(1);

    private DateTime _lastPollUtc = DateTime.MinValue;

    public AutoDerivePolicy(TimeSpan idleThreshold, TimeSpan? pollInterval = null)
    {
        IdleThreshold = idleThreshold;
        PollInterval = pollInterval ?? DefaultPollInterval;
    }

    /// <summary>Ohne Eingabe so lange, bevor es losgeht; 0 = ausgeschaltet.</summary>
    public TimeSpan IdleThreshold { get; }

    public TimeSpan PollInterval { get; }

    public bool Enabled => IdleThreshold > TimeSpan.Zero;

    /// <summary>Jetzt beim Server nach Auftraegen fragen (und ggf. abarbeiten)? Merkt sich den Zeitpunkt bei "ja".</summary>
    public bool ShouldPoll(TimeSpan idle, bool busy, bool hostBlocked, DateTime nowUtc)
    {
        if (!Enabled || busy || hostBlocked || idle < IdleThreshold) return false;
        if (nowUtc - _lastPollUtc < PollInterval) return false;
        _lastPollUtc = nowUtc;
        return true;
    }

    /// <summary>Naechsten Auftrag beginnen? Nein, wenn seit dem Start der Runde eingegeben wurde (Leerlauf kuerzer als die Laufzeit).</summary>
    public static bool ShouldContinue(TimeSpan idleNow, TimeSpan runningFor) => idleNow >= runningFor;

    /// <summary>
    /// Leerlaufzeit aus client.json ("HiCadAutoDeriveMinutes", Zahl; 0 = aus) bzw. Umgebung PDM_HICAD_AUTO_IDLE_SECONDS (Tests).
    /// Fehlt beides: <see cref="DefaultIdle"/>.
    /// </summary>
    public static TimeSpan ParseIdle(string? envSeconds, double? configMinutes)
    {
        if (!string.IsNullOrWhiteSpace(envSeconds) &&
            double.TryParse(envSeconds, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s))
        {
            return s <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(s);
        }
        if (configMinutes is { } m) return m <= 0 || double.IsNaN(m) ? TimeSpan.Zero : TimeSpan.FromMinutes(m);
        return DefaultIdle;
    }
}
