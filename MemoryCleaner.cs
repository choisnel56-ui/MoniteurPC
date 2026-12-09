using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MoniteurPC;

/// <summary>
/// Libère la mémoire vive : vide les « working sets » des programmes (leurs pages inactives partent
/// en mémoire de réserve ou dans le fichier d'échange), puis purge la liste de réserve (cache).
/// Aucun programme n'est fermé ; ils rechargent ce dont ils ont besoin à la demande.
/// Nécessite les droits administrateur (le widget les a).
/// </summary>
public static class MemoryCleaner
{
    public sealed record Result(double FreeBeforeGB, double FreeAfterGB)
    {
        public double FreedGB => Math.Max(0, FreeAfterGB - FreeBeforeGB);
    }

    public static Result Clean()
    {
        var before = AvailableGB();

        EnablePrivilege("SeProfileSingleProcessPrivilege");
        EnablePrivilege("SeIncreaseQuotaPrivilege");

        Command(MemoryEmptyWorkingSets);   // retire les pages inactives de tous les programmes
        Command(MemoryFlushModifiedList);  // écrit sur disque les pages modifiées en attente
        Command(MemoryPurgeStandbyList);   // vide le cache de réserve

        Thread.Sleep(500);
        return new Result(before, AvailableGB());
    }

    /// <summary>Vide uniquement le cache de réserve : ne retire rien aux programmes en cours (le jeu garde sa mémoire).</summary>
    public static Result PurgeStandby()
    {
        var before = AvailableGB();
        EnablePrivilege("SeProfileSingleProcessPrivilege");
        Command(MemoryPurgeStandbyList);
        Thread.Sleep(300);
        return new Result(before, AvailableGB());
    }

    public static double AvailableGB()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? m.ullAvailPhys / 1073741824.0 : 0;
    }

    // ---------- Windows natif ----------

    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;

    private static void Command(int command)
    {
        int status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));
        if (status != 0)
            throw new Win32Exception($"Opération mémoire {command} refusée (code 0x{status:X8}).");
    }

    private static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!LookupPrivilegeValue(null, name, out var luid))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) ||
                Marshal.GetLastWin32Error() != 0)
                throw new Win32Exception($"Privilège {name} indisponible : lance le widget en administrateur.");
        }
        finally { CloseHandle(token); }
    }

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                     ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, ref int info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState,
        uint bufferLength, IntPtr previous, IntPtr returnLength);
}
