using System.Runtime.InteropServices;

namespace HerdrBridge.Core;

/// <summary>
/// Start aus der Aufgabenplanung („bei Anmeldung“) öffnet ein eigenes Konsolenfenster.
/// Gehört die Konsole nur diesem Prozess (nicht aus einem Terminal gestartet), wird sie ausgeblendet.
/// </summary>
internal static class ConsoleWindow
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList([Out] uint[] processList, uint processCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SwHide = 0;

    public static void HideIfOwnedAlone()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var window = GetConsoleWindow();
        if (window == IntPtr.Zero)
        {
            return;
        }

        var list = new uint[4];
        if (GetConsoleProcessList(list, (uint)list.Length) == 1)
        {
            ShowWindow(window, SwHide);
        }
    }
}
