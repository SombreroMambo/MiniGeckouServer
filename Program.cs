using System;
using System.Windows.Forms;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Mambo
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            Form1 mainForm = null;
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                if (mainForm != null) mainForm.HandleException("UNHANDLED UI EXCEPTION", e.Exception);
                else WriteEmergencyLog("UNHANDLED UI EXCEPTION", e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                WriteEmergencyLog("UNHANDLED APPDOMAIN EXCEPTION", e.ExceptionObject as Exception);
            };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e)
            {
                // v17.7: a read from an OLD connection that was cut (console restarted, reconnect, Wi-Fi drop)
                // ends with "I/O operation has been aborted". That is harmless: only note it in the debug log.
                if (IsOldConnectionNoise(e.Exception))
                {
                    if (mainForm != null) mainForm.DebugWrite("OLD CONNECTION CLOSED (harmless)", e.Exception.ToString());
                    else WriteEmergencyLog("OLD CONNECTION CLOSED (harmless)", e.Exception);
                    e.SetObserved();
                    return;
                }
                if (mainForm != null) mainForm.HandleException("UNOBSERVED TASK EXCEPTION", e.Exception);
                else WriteEmergencyLog("UNOBSERVED TASK EXCEPTION", e.Exception);
                e.SetObserved();
            };

            mainForm = new Form1();
            Application.Run(mainForm);
        }
        private static bool IsOldConnectionNoise(AggregateException agg)
        {
            if (agg == null || agg.Flatten().InnerExceptions.Count == 0) return false;
            foreach (Exception inner in agg.Flatten().InnerExceptions)
            {
                Exception x = inner;
                while (x != null)
                {
                    if (!(x is IOException || x is System.Net.Sockets.SocketException || x is ObjectDisposedException || x is OperationCanceledException))
                        return false;
                    x = x.InnerException;
                }
            }
            return true;
        }

        private static void WriteEmergencyLog(string context, Exception ex)
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mambo", "Logs");
                Directory.CreateDirectory(folder);
                string entry = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] [" + context + "]" + Environment.NewLine + (ex == null ? "Unknown error." : ex.ToString()) + Environment.NewLine + Environment.NewLine;
                File.AppendAllText(Path.Combine(folder, "Mambo-debug.log"), entry, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
