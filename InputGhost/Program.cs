using System;
using System.Threading;
using System.Windows.Forms;

namespace InputGhost
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\InputGhost.SingleInstance";

        [STAThread]
        private static void Main()
        {
            using Mutex mutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);

            if (!createdNew)
            {
                MessageBox.Show(
                    "InputGhost is already running.",
                    "InputGhost",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InputGhostContext());
        }
    }
}
