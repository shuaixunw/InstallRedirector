using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace InstallRedirector
{
    internal static class Program
    {
        private const string MutexName = @"Local\InstallRedirector_SingleInstance_Mutex_v1";
        private const string PipeName = "InstallRedirector_IPC_Pipe_v1";

        [STAThread]
        static void Main(string[] args)
        {
            string launchFile = ParseLaunchArg(args);

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // Another instance is already running: forward file/activate command over Named Pipe
                    SendToExistingInstance(launchFile ?? "__ACTIVATE__");
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // Last-resort unhandled exception hook: ensure registry is restored on crash
                AppDomain.CurrentDomain.UnhandledException += (s, e) => EmergencyRestoreOnCrash();
                Application.ThreadException += (s, e) =>
                {
                    EmergencyRestoreOnCrash();
                    MessageBox.Show(
                        L.T("程序发生未处理异常，已自动尝试恢复系统默认安装目录设置：\n\n",
                            "An unhandled error occurred. System default install directory settings have been auto-restored:\n\n") + e.Exception.Message,
                        L.T("InstallRedirector 异常保护", "InstallRedirector Crash Protection"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                };

                using (var form = new MainForm(launchFile))
                {
                    StartIpcListener(form);
                    Application.Run(form);
                }
            }
        }

        private static string ParseLaunchArg(string[] args)
        {
            if (args == null || args.Length == 0) return null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--launch", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    return args[i + 1];
                }
            }
            if (File.Exists(args[0]))
            {
                return args[0];
            }
            return null;
        }

        private static void StartIpcListener(MainForm form)
        {
            var t = new Thread(() =>
            {
                while (!form.IsDisposed)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Message))
                        {
                            server.WaitForConnection();
                            using (var reader = new StreamReader(server, Encoding.UTF8))
                            {
                                string payload = reader.ReadToEnd().Trim();
                                if (!string.IsNullOrEmpty(payload))
                                {
                                    string path = payload == "__ACTIVATE__" ? null : payload;
                                    form.HandleExternalLaunchRequest(path);
                                }
                            }
                        }
                    }
                    catch
                    {
                        Thread.Sleep(250);
                    }
                }
            })
            {
                IsBackground = true,
                Name = "IpcListenerThread"
            };
            t.Start();
        }

        private static void SendToExistingInstance(string payload)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(1500);
                    using (var writer = new StreamWriter(client, Encoding.UTF8))
                    {
                        writer.Write(payload);
                        writer.Flush();
                    }
                }
            }
            catch { }
        }

        private static void EmergencyRestoreOnCrash()
        {
            try
            {
                var reg = new RegistryRedirector();
                if (reg.HasDirtyBackup())
                {
                    string ignoredErr;
                    reg.Restore(out ignoredErr);
                }
            }
            catch { }
        }
    }
}
