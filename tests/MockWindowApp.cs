using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MockWindowApp
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Args: <title> <initialText> <buttonText> <stateFilePath>
            string title = args.Length > 0 ? args[0] : "MockApp 安装向导";
            string initialText = args.Length > 1 ? args[1] : @"C:\Program Files\MockApp";
            string buttonText = args.Length > 2 ? args[2] : "立即安装";
            string stateFile = args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "mock_win_state.txt");

            Application.EnableVisualStyles();

            var form = new Form
            {
                Text = title,
                Size = new Size(420, 160),
                StartPosition = FormStartPosition.Manual,
                Location = new Point(40, 40),
                ShowInTaskbar = false
            };

            var txt = new TextBox
            {
                Location = new Point(20, 20),
                Size = new Size(360, 26),
                Text = initialText
            };

            int changeEvents = 0;
            txt.TextChanged += (s, e) =>
            {
                changeEvents++;
                WriteState(stateFile, txt.Text, changeEvents);
            };

            var btn = new Button
            {
                Location = new Point(20, 60),
                Size = new Size(120, 32),
                Text = buttonText
            };

            form.Controls.Add(txt);
            form.Controls.Add(btn);

            // Watch for a command file "<stateFile>.cmd" to simulate manual user edit or exit
            string cmdFile = stateFile + ".cmd";
            var timer = new Timer { Interval = 100 };
            timer.Tick += (s, e) =>
            {
                WriteState(stateFile, txt.Text, changeEvents);
                if (File.Exists(cmdFile))
                {
                    string cmd = File.ReadAllText(cmdFile).Trim();
                    File.Delete(cmdFile);
                    if (cmd == "EXIT")
                    {
                        form.Close();
                    }
                    else if (cmd.StartsWith("SET:"))
                    {
                        txt.Text = cmd.Substring(4);
                    }
                }
            };
            timer.Start();

            form.Shown += (s, e) => WriteState(stateFile, txt.Text, changeEvents);
            Application.Run(form);
        }

        private static void WriteState(string path, string text, int changeCount)
        {
            try
            {
                File.WriteAllText(path, text + "|" + changeCount);
            }
            catch { }
        }
    }
}
