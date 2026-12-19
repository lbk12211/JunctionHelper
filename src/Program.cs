using System;
using System.IO;
using System.Windows;

namespace JunctionHelper
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            string source = null;
            string target = null;
            bool linkOnly = false;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--source", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        source = args[++i];
                    }
                    else if (string.Equals(a, "--target", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        target = args[++i];
                    }
                    else if (string.Equals(a, "--linkonly", StringComparison.OrdinalIgnoreCase))
                    {
                        linkOnly = true;
                    }
                    else if (string.IsNullOrEmpty(source) && !a.StartsWith("--"))
                    {
                        // Supports SendTo or dragging a folder onto the exe icon
                        source = a;
                    }
                }
            }

            if (!string.IsNullOrEmpty(source))
            {
                source = PathUtils.NormalizePath(source);
            }

            var app = new Application();
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show("程序发生未处理异常：\n" + e.Exception.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };

            var win = new MainWindow(source, target, linkOnly);
            app.Run(win);
        }
    }
}
