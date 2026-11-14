using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace Pdm.HiCad;

/// <summary>Leerlauf des Anwenders (letzte Maus-/Tastatureingabe, systemweit) und ob HiCAD gerade einen modalen Dialog zeigt.</summary>
internal static class UserIdle
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    /// <summary>
    /// Gegen das Haengen im Automatikfall: Ohne Eingabe des Anwenders kehrt context.Load (und der Export nach einer
    /// Rueckfrage) nicht zurueck - HiCAD steht wieder in "Funktion/Objekt auswählen" und wartet, bis jemand Esc drueckt.
    /// Beim Klick auf den Knopf passiert das nicht. Waechter: Ist HiCAD 3 s am Stueck untaetig (kaum CPU) und kein Dialog
    /// offen, wird ein Esc ans Hauptfenster geschickt (PostMessage, zaehlt nicht als Eingabe des Anwenders).
    /// Offene Rueckfragen (Hauptfenster gesperrt) bleiben unberuehrt - die beantwortet der Anwender.
    /// </summary>
    public static IDisposable EscapeWhenStuck(Action<string> log)
    {
        IntPtr hwnd;
        try
        {
            using var p = Process.GetCurrentProcess();
            hwnd = p.MainWindowHandle;
        }
        catch (Exception) { hwnd = IntPtr.Zero; }
        return new StuckWatch(hwnd, GetCurrentThreadId(), log);   // aufgerufen auf dem HiCAD-Oberflaechen-Thread
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);

    private static string ClassOf(IntPtr hwnd)
    {
        var s = new System.Text.StringBuilder(256);
        GetClassName(hwnd, s, s.Capacity);
        return s.ToString();
    }

    private sealed class StuckWatch : IDisposable
    {
        private const int VkEscape = 0x1B, WmKeyDown = 0x100, WmKeyUp = 0x101;
        private const int WindowSeconds = 4;
        private static readonly TimeSpan IdleCpuInWindow = TimeSpan.FromMilliseconds(250);
        private readonly System.Collections.Generic.Queue<TimeSpan> _window = new();
        private readonly IntPtr _hwnd;
        private readonly uint _uiThread;
        private readonly Action<string> _log;
        private readonly System.Threading.Timer? _timer;
        private TimeSpan _lastCpu;
        private int _nudges;

        public StuckWatch(IntPtr hwnd, uint uiThread, Action<string> log)
        {
            _hwnd = hwnd;
            _uiThread = uiThread;
            _log = log;
            if (hwnd == IntPtr.Zero) return;
            _lastCpu = Cpu();
            _timer = new System.Threading.Timer(_ => Tick(), null, 1000, 1000);
        }

        /// <summary>
        /// Esc muss an das Fenster mit dem Tastaturfokus von HiCAD (z. B. die Grafik); ans Hauptfenster oder an ein
        /// WPF-Fenster (unser Panel) geschickt bleibt es wirkungslos. Ersatz: die erste HiCAD-Ansicht (AfxFrameOrView).
        /// </summary>
        private IntPtr Target()
        {
            var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (GetGUIThreadInfo(_uiThread, ref info) && info.Focus != IntPtr.Zero && !ClassOf(info.Focus).StartsWith("HwndWrapper", StringComparison.Ordinal))
                return info.Focus;
            var view = IntPtr.Zero;
            EnumChildWindows(_hwnd, (h, _) =>
            {
                if (!ClassOf(h).StartsWith("AfxFrameOrView", StringComparison.Ordinal)) return true;
                view = h;
                return false;
            }, IntPtr.Zero);
            return view != IntPtr.Zero ? view : _hwnd;
        }

        private static TimeSpan Cpu()
        {
            using var p = Process.GetCurrentProcess();
            return p.TotalProcessorTime;
        }

        private void Tick()
        {
            try
            {
                var cpu = Cpu();
                var used = cpu - _lastCpu;
                _lastCpu = cpu;
                if (!IsWindowEnabled(_hwnd)) { _window.Clear(); return; }      // Rueckfrage offen: Anwender antwortet
                _window.Enqueue(used);
                if (_window.Count > WindowSeconds) _window.Dequeue();
                // untaetig = in den letzten 4 s zusammen weniger als 250 ms CPU (HiCAD zeichnet auch im Leerlauf ab und zu)
                if (_window.Count < WindowSeconds || _window.Aggregate(TimeSpan.Zero, (a, b) => a + b) > IdleCpuInWindow) return;
                _window.Clear();
                _nudges++;
                var target = Target();
                PostMessage(target, WmKeyDown, (IntPtr)VkEscape, (IntPtr)0x00010001);
                PostMessage(target, WmKeyUp, (IntPtr)VkEscape, unchecked((IntPtr)(long)0xC0010001));
            }
            catch (Exception)
            {
                // Waechter darf HiCAD nie stoeren
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            if (_nudges > 0) _log($"  HiCAD wartete ohne Eingabe – {_nudges}× Esc gesendet.");
        }
    }

    public static TimeSpan Idle()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        var ms = unchecked((uint)Environment.TickCount - info.Time);   // beide 32 Bit, Ueberlauf nach 49 Tagen egal
        return TimeSpan.FromMilliseconds(ms);
    }

    /// <summary>Hauptfenster gesperrt = modaler Dialog offen (Meldung, Einstellungen, ...): dann nicht dazwischenfunken.</summary>
    public static bool HostBlocked()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            var hwnd = p.MainWindowHandle;
            return hwnd == IntPtr.Zero || !IsWindowEnabled(hwnd);
        }
        catch (Exception)
        {
            return true;
        }
    }
}
