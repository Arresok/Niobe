using System;
using System.IO;
using System.Windows;

namespace Niobe
{
    public partial class App : Application
    {
        private static void WriteCrashLog(string source, Exception? ex)
        {
            if (ex == null) return;
            try
            {
                string logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Niobe");
                Directory.CreateDirectory(logDir);
                string logPath = Path.Combine(logDir, "error.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}]\r\n{ex}\r\n\r\n");
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                WriteCrashLog("AppDomain", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString() ?? "Unknown"));
            };

            DispatcherUnhandledException += (s, args) =>
            {
                WriteCrashLog("Dispatcher", args.Exception);
            };

            base.OnStartup(e);
        }
    }
}
