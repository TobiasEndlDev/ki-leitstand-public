using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace HerdrBridge.Power;

/// <summary>Sitzungsinformation (WTS): gesperrt? und Zeit seit der Anmeldung.</summary>
public sealed record SessionSnapshot(bool Locked, TimeSpan SinceLogon);

/// <summary>
/// Alles, was power-v1 vom Betriebssystem braucht (Eingabezeit, Sitzung, TCP-Tabelle, Sperre, Standby).
/// Tests ersetzen diese Schnittstelle: kein echter Standby, keine echte Sperre.
/// </summary>
public interface IPowerPlatform
{
    /// <summary>Zeit seit der letzten Tastatur-/Mauseingabe in der Sitzung (<c>GetLastInputInfo</c>) oder null, wenn nicht lesbar.</summary>
    TimeSpan? LastInputAge();

    /// <summary>Sitzung gesperrt? Zeit seit Anmeldung. Null, wenn nicht lesbar.</summary>
    SessionSnapshot? Session();

    TimeSpan Uptime();

    /// <summary>Besteht eine Verbindung im Zustand Established mit diesem lokalen Port? Null, wenn die Tabelle nicht lesbar ist.</summary>
    bool? HasEstablishedConnection(int localPort);

    /// <summary><c>LockWorkStation()</c>; true bei Erfolg.</summary>
    bool Lock();

    /// <summary>S3 über <c>SetSuspendState(false, false, false)</c>; kehrt nach dem Aufwachen zurück. false bei Fehler.</summary>
    bool Suspend();
}

/// <summary>Nur lesende Systemabfragen der Selbstprüfung (power-v1 §8): Prozessaufruf mit Argument-Array, Zeitlimit 10 s.</summary>
public interface IPowerSystemReader
{
    /// <summary>Standardausgabe von <c>powercfg.exe</c> oder null bei Fehler/Zeitüberschreitung.</summary>
    Task<string?> PowercfgAsync(IReadOnlyList<string> args, CancellationToken ct);

    /// <summary><c>HKLM\SYSTEM\CurrentControlSet\Control\Power\HibernateEnabled</c> oder null.</summary>
    int? HibernateEnabled();

    /// <summary><c>HKLMSOFTWAREMicrosoftWindows NTCurrentVersionWinlogonAutoAdminLogon</c> = 1. Nicht lesbar heißt: nicht 1 (nur Registry lesen, kein Kennwort).</summary>
    bool AutoAdminLogonEnabled();
}

/// <summary>Win32 per P/Invoke (keine Shell, kein shutdown.exe, kein rundll32).</summary>
public sealed class WindowsPowerPlatform : IPowerPlatform
{
    private const uint SeShutdownPrivilegeAttribute = 0x2; // SE_PRIVILEGE_ENABLED
    private const uint TokenAdjustPrivileges = 0x20;
    private const uint TokenQuery = 0x8;
    private const int WtsSessionInfoEx = 25;
    private const int WtsSessionStateLock = 0;
    private const int WtsSessionStateUnlock = 1;

    public TimeSpan? LastInputAge()
    {
        try
        {
            var info = new LastInputInfo { CbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info))
            {
                return null;
            }

            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.DwTime));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public SessionSnapshot? Session()
    {
        var buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, WtsCurrentSession, WtsSessionInfoEx, out buffer, out var bytes) || buffer == IntPtr.Zero
                || bytes < Marshal.SizeOf<WtsInfoEx>())
            {
                return null;
            }

            var info = Marshal.PtrToStructure<WtsInfoEx>(buffer);
            if (info.Level != 1)
            {
                return null;
            }

            var flags = info.Data.SessionFlags;
            bool? locked = flags switch
            {
                WtsSessionStateLock => true,
                WtsSessionStateUnlock => false,
                _ => null,
            };
            if (locked is null || info.Data.LogonTime <= 0 || info.Data.CurrentTime < info.Data.LogonTime)
            {
                return null;
            }

            return new SessionSnapshot(locked.Value, TimeSpan.FromTicks(info.Data.CurrentTime - info.Data.LogonTime));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                WTSFreeMemory(buffer);
            }
        }
    }

    public TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public bool? HasEstablishedConnection(int localPort)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Any(c => c.State == TcpState.Established && c.LocalEndPoint.Port == localPort);
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public bool Lock()
    {
        try
        {
            return LockWorkStation();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public bool Suspend()
    {
        try
        {
            if (!EnableShutdownPrivilege())
            {
                return false;
            }

            return SetSuspendState(false, false, false) != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid))
            {
                return false;
            }

            var privileges = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = SeShutdownPrivilegeAttribute };
            if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
            {
                return false;
            }

            // AdjustTokenPrivileges meldet true auch bei ERROR_NOT_ALL_ASSIGNED (1300).
            return Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private const uint WtsCurrentSession = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint CbSize;
        public uint DwTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsInfoExLevel1
    {
        public uint SessionId;
        public int SessionState;
        public int SessionFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)]
        public string WinStationName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)]
        public string UserName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 18)]
        public string DomainName;

        public long LogonTime;
        public long ConnectTime;
        public long DisconnectTime;
        public long LastInputTime;
        public long CurrentTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsInfoEx
    {
        public uint Level;
        public WtsInfoExLevel1 Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern byte SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force,
        [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TokenPrivileges newState, uint bufferLength, IntPtr previous, IntPtr returnLength);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}

/// <summary>Echte Abfragen für die Selbstprüfung (nur lesen, ohne Admin).</summary>
public sealed class WindowsPowerSystemReader : IPowerSystemReader
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public async Task<string?> PowercfgAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var path = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
        var psi = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Limit);
            var output = process.StandardOutput.ReadToEndAsync(cts.Token);
            _ = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                var text = await output.ConfigureAwait(false);
                return process.ExitCode == 0 ? text : null;
            }
            catch (OperationCanceledException)
            {
                // Zeitlimit oder Beenden der Bridge: Prozess in beiden Fällen beenden.
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                }

                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    public int? HibernateEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled", null) is int v
                ? v
                : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool AutoAdminLogonEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "AutoAdminLogon", null)
                is string s && s.Trim() == "1";
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Auswertung der Selbstprüfung (power-v1 §8). Sprachabhängige Ausgaben nur über Hex-Werte.</summary>
public static partial class PowerSelfCheck
{
    public const string Ok = "ok";
    public const string Warning = "warnung";
    public const string Unknown = "unbekannt";

    // Energieplan-Einstellungen per GUID (sprachunabhängig)
    public static readonly string[] StandbyIdleArgs =
        ["/query", "SCHEME_CURRENT", "238c9fa8-0aad-41ed-83f4-97be242c8f20", "29f6c1db-86da-48c5-9fdb-f2b67b1f44da"];

    public static readonly string[] ConsoleLockArgs =
        ["/query", "SCHEME_CURRENT", "fea3413e-7e05-4911-9a71-700331f1c294", "0e796bdb-100d-47d6-a2d5-f7d2daa51f51"];

    public static readonly string[] WakeArmedArgs = ["/devicequery", "wake_armed"];

    /// <summary>Exakter Zeilenvergleich (getrimmt, ohne Groß-/Kleinschreibung): ein kurzer Name trifft nicht fremde Geräte.</summary>
    public static string NicWake(string? wakeArmedOutput, string nicName) =>
        wakeArmedOutput is null || string.IsNullOrWhiteSpace(nicName)
            ? Unknown
            : wakeArmedOutput.Split('\n').Any(l => string.Equals(l.Trim(), nicName.Trim(), StringComparison.OrdinalIgnoreCase)) ? Ok : Warning;

    public static string HibernateOff(int? value) => value is null ? Unknown : value == 0 ? Ok : Warning;

    /// <summary>Netzbetrieb-Standbyzeit = 0 (nie).</summary>
    public static string StandbyNever(string? queryOutput) =>
        AcIndex(queryOutput) is { } ac ? (ac == 0 ? Ok : Warning) : Unknown;

    /// <summary>Kennwort nach Reaktivierung (Konsolensperre) aktiv = 1.</summary>
    public static string LockOnResume(string? queryOutput) =>
        AcIndex(queryOutput) is { } ac ? (ac == 1 ? Ok : Warning) : Unknown;

    /// <summary>Die beiden letzten Hex-Werte der Ausgabe sind Wechselstrom- und Gleichstromindex.</summary>
    public static uint? AcIndex(string? output)
    {
        if (output is null)
        {
            return null;
        }

        var values = HexPattern().Matches(output).Select(m => m.Groups[1].Value).ToList();
        return values.Count >= 2 && uint.TryParse(values[^2], System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var ac)
            ? ac
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"0x([0-9a-fA-F]{1,8})\b")]
    private static partial System.Text.RegularExpressions.Regex HexPattern();
}
