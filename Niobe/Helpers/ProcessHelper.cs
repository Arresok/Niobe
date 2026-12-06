using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Niobe.Helpers
{
    internal static class ProcessHelper
    {
        public static bool HasProcess(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return false;
            Process[] procs = Process.GetProcessesByName(processName);
            try
            {
                return procs.Length > 0;
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }
        }

        public static HashSet<int> GetProcessIds(string processName)
        {
            var ids = new HashSet<int>();
            if (string.IsNullOrEmpty(processName)) return ids;

            Process[] procs = Process.GetProcessesByName(processName);
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try { ids.Add(procs[i].Id); }
                    catch { }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }
            return ids;
        }

        public static bool TryGetFirstProcessId(string processName, out uint pid)
        {
            pid = 0;
            if (string.IsNullOrEmpty(processName)) return false;

            Process[] procs = Process.GetProcessesByName(processName);
            try
            {
                if (procs.Length == 0) return false;
                pid = (uint)procs[0].Id;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }
        }

        public static void KillAll(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return;

            Process[] procs = Process.GetProcessesByName(processName);
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Kill(); }
                    catch { }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }
        }

        public static string? TryGetProcessNameById(uint pid)
        {
            if (pid == 0) return null;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                return proc.ProcessName;
            }
            catch
            {
                return null;
            }
        }
    }
}
