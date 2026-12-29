using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AiQuotaPet.Windows;

namespace AiQuotaPet.App
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        public static int Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { try { SetProcessDPIAware(); } catch { } }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string settingsDir = null;
            string instanceKey = "Local\\AI-Quota-Pet.Main.SingleInstance";
            bool persistentCodex = true;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--settings-dir" && i + 1 < args.Length) settingsDir = args[++i];
                else if (args[i] == "--instance-key" && i + 1 < args.Length) instanceKey = args[++i];
                else if (args[i] == "--codex-ondemand") persistentCodex = false;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, instanceKey, out createdNew))
            {
                if (!createdNew) return 0;
                try
                {
                    using (var ctx = new PetApplicationContext(settingsDir, persistentCodex))
                        Application.Run(ctx);
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
            return 0;
        }
    }
}
