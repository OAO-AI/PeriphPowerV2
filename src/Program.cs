using System;
using System.Threading;
using System.Windows.Forms;

namespace PeriphPower
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool startMinimized = false;
            int port = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (string.Equals(a, "--no-window", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)) startMinimized = true;
                else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int.TryParse(args[i + 1], out port);
                    i++;
                }
                else if (string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show("PeriphPower 2.0.0", "外设电量", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }

            bool firstInstance = true;
            EventWaitHandle signal = null;
            try
            {
                signal = new EventWaitHandle(false, EventResetMode.AutoReset,
                    @"Local\PeriphPower_ShowSignal", out firstInstance);
            }
            catch (Exception)
            {
                firstInstance = true;
            }

            if (!firstInstance)
            {
                // A second launch simply asks the running instance to reveal its window.
                if (signal != null)
                {
                    try { signal.Set(); } catch (Exception) { }
                    signal.Close();
                }
                return;
            }

            Application.Run(new TrayApp(signal, startMinimized, port));
        }
    }
}