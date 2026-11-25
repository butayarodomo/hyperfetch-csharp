using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HyperFetch;

namespace HyperFetchTests
{
    /// <summary>
    /// Renders the Settings dialog to a PNG offscreen so the new Proxy / Gofile rows can be looked at
    /// instead of only measured. Prints the file path; nothing is captured from the screen, so a
    /// window on top of it cannot be mistaken for the dialog.
    /// </summary>
    internal static class CaptureOptionsDialog
    {
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "hf_layout");
            Directory.CreateDirectory(outDir);

            AppConfig config = StorageManager.LoadConfig();
            config.ProxyUrl = "http://user:pass@proxy.example.com:3128";
            config.GofileToken = "premium-token-example";
            config.GofileWtSalt = Gofile.DefaultWtSalt;
            config.ThemeMode = "Dark";
            DarkTheme.SetTheme("Dark");

            using (OptionsDialog dlg = new OptionsDialog(config))
            {
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(-3000, 60);
                dlg.ShowInTaskbar = false;
                dlg.Show();
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }

                string dark = Path.Combine(outDir, "OptionsDialog_dark.png");
                Capture(dlg, dark);
                Console.WriteLine(dark + "  " + dlg.ClientSize);

                DarkTheme.SetTheme("Light");
                using (OptionsDialog light = new OptionsDialog(config))
                {
                    light.StartPosition = FormStartPosition.Manual;
                    light.Location = new Point(-3000, 400);
                    light.ShowInTaskbar = false;
                    light.Show();
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    string lightPath = Path.Combine(outDir, "OptionsDialog_light.png");
                    Capture(light, lightPath);
                    Console.WriteLine(lightPath + "  " + light.ClientSize);
                }
                DarkTheme.SetTheme("Dark");
            }
        }

        private static void Capture(Form form, string path)
        {
            using (Bitmap bmp = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    PrintWindow(form.Handle, hdc, 2);
                    g.ReleaseHdc(hdc);
                }
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
