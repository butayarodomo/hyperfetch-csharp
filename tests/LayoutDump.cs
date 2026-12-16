using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using HyperFetch;

namespace LayoutDump
{
    static class Program
    {
        static readonly List<string> Problems = new List<string>();

        static int Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 128;

            int exit = 0;
            Thread t = new Thread(() =>
            {
                try
                {
                    using (MainForm mf = new MainForm(new string[0], false))
                    {
                        mf.StartPosition = FormStartPosition.Manual;
                        mf.Location = new Point(-3000, 60);
                        mf.ShowInTaskbar = false;
                        mf.Show();
                        Pump(10);
                        Inspect("MainForm", mf);
                        Dump(mf, "MainForm");

                        FieldInfo itemsField = typeof(MainForm).GetField("_items", BindingFlags.NonPublic | BindingFlags.Instance);
                        List<DownloadItem> items = itemsField.GetValue(mf) as List<DownloadItem>;

                        DownloadItem running = new DownloadItem
                        {
                            FileName = "ubuntu-24.04.2-desktop-amd64.iso",
                            Url = "https://releases.ubuntu.com/24.04/ubuntu-24.04.2-desktop-amd64.iso",
                            SavePath = Path.Combine(Path.GetTempPath(), "ubuntu-24.04.2-desktop-amd64.iso"),
                            TotalBytes = 5905580032L,
                            DownloadedBytes = 3897682820L,
                            SupportsRange = true,
                            Status = "Downloading",
                            SpeedBps = 48234496.0,
                            Category = "Programs",
                            MaxConnections = 8,
                            ExpectedHash = "sha256:0e2b8f8a1c3f4f6a9b0d1e2f3a4b5c6d7e8f9012345678901234567890abcd"
                        };
                        running.Segments.Add(new SegmentState { Id = 1, StartByte = 0, CurrentByte = 620000000L, EndByte = 738197503L, Status = "Receiving", SpeedBps = 6291456 });
                        running.Segments.Add(new SegmentState { Id = 2, StartByte = 738197504L, CurrentByte = 1350000000L, EndByte = 1476395007L, Status = "Receiving", SpeedBps = 6081740 });
                        running.Segments.Add(new SegmentState { Id = 3, StartByte = 1476395008L, CurrentByte = 2214592512L, EndByte = 2214592512L, Status = "Completed" });
                        running.Segments.Add(new SegmentState { Id = 4, StartByte = 2214592513L, CurrentByte = 2780000000L, EndByte = 2952790015L, Status = "Receiving", SpeedBps = 5940000 });
                        running.Segments.Add(new SegmentState { Id = 5, StartByte = 2952790016L, CurrentByte = 3420000000L, EndByte = 3690987519L, Status = "Receiving", SpeedBps = 6120000 });
                        running.Segments.Add(new SegmentState { Id = 6, StartByte = 3690987520L, CurrentByte = 4150000000L, EndByte = 4429185023L, Status = "Receiving", SpeedBps = 5810000 });
                        running.Segments.Add(new SegmentState { Id = 7, StartByte = 4429185024L, CurrentByte = 4910000000L, EndByte = 5167382527L, Status = "Receiving", SpeedBps = 6050000 });
                        running.Segments.Add(new SegmentState { Id = 8, StartByte = 5167382528L, CurrentByte = 5620000000L, EndByte = 5905580031L, Status = "Receiving", SpeedBps = 6410000 });

                        DownloadItem done = new DownloadItem
                        {
                            FileName = "gh_2.63.2_windows_amd64.msi",
                            Url = "https://github.com/cli/cli/releases/download/v2.63.2/gh_2.63.2_windows_amd64.msi",
                            SavePath = Path.Combine(Path.GetTempPath(), "gh_2.63.2_windows_amd64.msi"),
                            TotalBytes = 13463552,
                            DownloadedBytes = 13463552,
                            Status = "Completed",
                            Category = "Programs",
                            MaxConnections = 8,
                            Sha256 = "07e36a35e3239281048011791050369bacb918b0fa24302f47ddabceb58b9e2a",
                            ExpectedHash = "sha256:07e36a35e3239281048011791050369bacb918b0fa24302f47ddabceb58b9e2a"
                        };

                        DownloadItem failed = new DownloadItem
                        {
                            FileName = "installer-x64.exe",
                            Url = "https://example.invalid/installer-x64.exe",
                            SavePath = Path.Combine(Path.GetTempPath(), "installer-x64.exe"),
                            TotalBytes = 0,
                            Status = "Error",
                            ErrorMessage = "Server answered 403 Forbidden.",
                            Category = "Programs",
                            MaxConnections = 4
                        };

                        DownloadItem otherDone = new DownloadItem
                        {
                            FileName = "q1.bin",
                            Url = "https://example.invalid/q1.bin",
                            SavePath = Path.Combine(Path.GetTempPath(), "q1.bin"),
                            TotalBytes = 1048576,
                            DownloadedBytes = 1048576,
                            Status = "Completed",
                            Category = "Other",
                            MaxConnections = 1,
                            SupportsRange = true
                        };

                        DownloadItem verifyingItem = new DownloadItem
                        {
                            FileName = "archive-release.7z",
                            Url = "https://example.invalid/archive-release.7z",
                            SavePath = Path.Combine(Path.GetTempPath(), "archive-release.7z"),
                            TotalBytes = 268435456,
                            DownloadedBytes = 268435456,
                            Status = "Verifying",
                            Category = "Compressed",
                            MaxConnections = 8,
                            SupportsRange = true
                        };

                        items.Insert(0, running);
                        items.Insert(1, verifyingItem);
                        items.Insert(2, done);
                        items.Insert(3, otherDone);
                        items.Insert(4, failed);

                        MethodInfo refresh = typeof(MainForm).GetMethod("RefreshDownloadTable", BindingFlags.NonPublic | BindingFlags.Instance);
                        refresh.Invoke(mf, null);
                        Pump(10);
                        Inspect("MainForm(+rows)", mf);
                        Dump(mf, "MainForm_rows");

                        using (DownloadProgressForm pf = new DownloadProgressForm(running, null))
                        {
                            pf.StartPosition = FormStartPosition.Manual;
                            pf.Location = new Point(-3000, 60);
                            pf.ShowInTaskbar = false;
                            pf.Show();
                            Pump(8);
                            Inspect("ProgressForm", pf);
                            Dump(pf, "ProgressForm");

                            FieldInfo lvSegField = typeof(DownloadProgressForm).GetField("_lvSegments", BindingFlags.NonPublic | BindingFlags.Instance);
                            BufferedListView lvSeg = lvSegField != null ? lvSegField.GetValue(pf) as BufferedListView : null;
                            if (lvSeg != null)
                            {
                                lvSeg.ScrollOffset = 9999; // Scroll all the way to bottom (fractional row offset)
                                Pump(6);
                                Inspect("ProgressForm(scrolled)", pf);
                                Dump(pf, "ProgressForm_scrolled");
                            }

                            MethodInfo togglePart = typeof(DownloadProgressForm).GetMethod("TogglePartInfoSection", BindingFlags.NonPublic | BindingFlags.Instance);
                            if (togglePart != null)
                            {
                                togglePart.Invoke(pf, null);
                                Pump(4);
                                Inspect("ProgressForm(collapsed)", pf);
                                Dump(pf, "ProgressForm_collapsed");
                                togglePart.Invoke(pf, null);
                                Pump(4);
                            }
                        }

                        done.PostActionStatus = "Extracted archive; Windows Defender scan: clean.";
                        using (DownloadProgressForm cf = new DownloadProgressForm(done, null))
                        {
                            cf.StartPosition = FormStartPosition.Manual;
                            cf.Location = new Point(-3000, 60);
                            cf.ShowInTaskbar = false;
                            cf.Show();
                            Pump(8);
                            Inspect("CompletedForm", cf);
                            Dump(cf, "CompletedForm");

                            FieldInfo manualField = typeof(DownloadProgressForm).GetField("_manualDetailsMode", BindingFlags.NonPublic | BindingFlags.Instance);
                            if (manualField != null) manualField.SetValue(cf, true);
                            cf.SwitchToProgressMode();
                            Pump(6);
                            Inspect("ProgressForm(summaryBtn+minSize)", cf);
                            cf.Size = cf.MinimumSize;
                            Pump(4);
                            Inspect("ProgressForm(minSizeWithSummary)", cf);
                        }

                        ShowAndInspect(new AddDownloadDialog(8, Path.GetTempPath()), "AddDownloadDialog", "AddDialog");
                        ShowAndInspect(new ExtensionGuideDialog(() => "Registered"), "ExtensionGuideDialog", "ExtensionGuide");
                        ShowAndInspect(new CustomSpeedDialog(2048), "CustomSpeedDialog", "CustomSpeed");
                        ShowAndInspect(new CaptureConfirmDialog(
                            new CapturePayload { url = "https://releases.ubuntu.com/24.04/ubuntu-24.04.2-desktop-amd64.iso", fileSize = 5905580032L },
                            Path.GetTempPath(), 8, StorageManager.LoadConfig(), null), "CaptureConfirmDialog", "CaptureConfirm");
                        ShowAndInspect(new BatchAddDialog(8, Path.GetTempPath()), "BatchAddDialog", "BatchAdd");
                        ShareResolutionResult fakeShare = new ShareResolutionResult { ResolverName = "Gofile", FolderName = "ReleaseBundle" };
                        fakeShare.Files.Add(new ShareResolvedFile { Name = "part1.7z", DirectUrl = "https://example.test/part1.7z", Size = 104857600 });
                        fakeShare.Files.Add(new ShareResolvedFile { Name = "part2.7z", DirectUrl = "https://example.test/part2.7z", Size = 52428800 });
                        ShowAndInspect(new ShareFilePickerDialog(fakeShare), "ShareFilePickerDialog", "SharePicker");
                        ShowAndInspect(new RefreshLinkDialog(running, StorageManager.LoadConfig()), "RefreshLinkDialog", "RefreshLink");
                        ShowAndInspect(new DeleteConfirmDialog(2, running.FileName, false), "DeleteConfirmDialog", "DeleteConfirm");
                        ShowAndInspect(new DownloadPropertiesDialog(done), "DownloadPropertiesDialog", "Properties");
                        ShowAndInspect(new HostRulesDialog(new List<HostRule> { new HostRule { HostPattern = "*.gofile.io", MaxConnections = 8, SpeedLimitKbps = 0 } }), "HostRulesDialog", "HostRules");
                        ShowAndInspect(new ShutdownCountdownDialog("Hibernate"), "ShutdownCountdownDialog", "ShutdownCountdown");

                        using (OptionsDialog od = new OptionsDialog(StorageManager.LoadConfig()))
                        {
                            od.StartPosition = FormStartPosition.Manual;
                            od.Location = new Point(-3000, 60);
                            od.ShowInTaskbar = false;
                            od.Show();
                            for (int tab = 0; tab < 5; tab++)
                            {
                                od.SelectTab(tab);
                                Pump(4);
                                Inspect("OptionsDialog(tab" + tab + ")", od);
                                Dump(od, "OptionsDialog_tab" + tab);
                            }
                        }

                        // ---- LIGHT MODE VERIFICATION ----
                        mf.ApplyThemeMode("Light");
                        Pump(8);
                        Inspect("MainForm(light)", mf);
                        Dump(mf, "MainForm_light");

                        using (DownloadProgressForm pfl = new DownloadProgressForm(running, null))
                        {
                            pfl.StartPosition = FormStartPosition.Manual;
                            pfl.Location = new Point(-3000, 60);
                            pfl.ShowInTaskbar = false;
                            DarkTheme.ApplyThemeToControlTree(pfl);
                            pfl.Show();
                            Pump(6);
                            Inspect("ProgressForm(light)", pfl);
                            Dump(pfl, "ProgressForm_light");
                        }

                        using (DownloadProgressForm cfl = new DownloadProgressForm(done, null))
                        {
                            cfl.StartPosition = FormStartPosition.Manual;
                            cfl.Location = new Point(-3000, 60);
                            cfl.ShowInTaskbar = false;
                            DarkTheme.ApplyThemeToControlTree(cfl);
                            cfl.Show();
                            Pump(6);
                            Inspect("CompletedForm(light)", cfl);
                            Dump(cfl, "CompletedForm_light");
                        }

                        ShowAndInspect(new AddDownloadDialog(8, Path.GetTempPath()), "AddDownloadDialog(light)", "AddDialog_light");
                        ShowAndInspect(new DeleteConfirmDialog(2, running.FileName, false), "DeleteConfirmDialog(light)", "DeleteConfirm_light");
                        ShowAndInspect(new CaptureConfirmDialog(
                            new CapturePayload { url = "https://releases.ubuntu.com/24.04/ubuntu-24.04.2-desktop-amd64.iso", fileSize = 5905580032L },
                            Path.GetTempPath(), 8, StorageManager.LoadConfig(), null), "CaptureConfirmDialog(light)", "CaptureConfirm_light");

                        using (OptionsDialog odl = new OptionsDialog(StorageManager.LoadConfig()))
                        {
                            odl.StartPosition = FormStartPosition.Manual;
                            odl.Location = new Point(-3000, 60);
                            odl.ShowInTaskbar = false;
                            DarkTheme.ApplyThemeToControlTree(odl);
                            odl.Show();
                            for (int tab = 0; tab < 5; tab++)
                            {
                                odl.SelectTab(tab);
                                Pump(4);
                                Inspect("OptionsDialog_light(tab" + tab + ")", odl);
                                Dump(odl, "OptionsDialog_light_tab" + tab);
                            }
                        }

                        mf.ApplyThemeMode("Dark");

                        mf.Size = mf.MinimumSize;
                        Pump(6);
                        Inspect("MainForm(minSize)", mf);
                        mf.Size = new Size(1180, 700);
                        Pump(4);

                        Report();
                        if (Problems.Count > 0) exit = 2;
                        mf.Close();
                        Application.DoEvents();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("DUMP EXCEPTION: " + ex);
                    exit = 1;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(90000);
            return exit;
        }

        static void ShowAndInspect(Form dlg, string inspectLabel, string dumpTag)
        {
            using (dlg)
            {
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(-3000, 60);
                dlg.ShowInTaskbar = false;
                if (DarkTheme.IsLightMode) DarkTheme.ApplyThemeToControlTree(dlg);
                dlg.Show();
                Pump(5);
                Inspect(inspectLabel, dlg);
                Dump(dlg, dumpTag);
                dlg.Close();
            }
        }

        static void Pump(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                Application.DoEvents();
                Thread.Sleep(35);
            }
        }

        static void Inspect(string label, Form form)
        {
            Console.WriteLine();
            Console.WriteLine("=== " + label + " client=" + form.ClientSize.Width + "x" + form.ClientSize.Height);
            Walk(form, form.ClientSize, "");
        }

        static void Walk(Control parent, Size parentClient, string path)
        {
            List<Control> siblings = new List<Control>();
            foreach (Control c in parent.Controls)
            {
                if (!c.Visible) continue;
                siblings.Add(c);
            }

            foreach (Control c in siblings)
            {
                string here = path + "/" + c.GetType().Name + (string.IsNullOrEmpty(c.Text) ? "" : "[" + Shorten(c.Text) + "]");
                Rectangle b = c.Bounds;

                if (b.Right > parentClient.Width + 1 || b.Bottom > parentClient.Height + 1 || b.Left < -1 || b.Top < -1)
                {
                    Problems.Add("OUTSIDE  " + here + " bounds=" + b + " parentClient=" + parentClient);
                }
                if (b.Width <= 2 || b.Height <= 2)
                {
                    Problems.Add("TINY     " + here + " bounds=" + b);
                }

                Label lbl = c as Label;
                if (lbl != null && !string.IsNullOrEmpty(lbl.Text) && lbl.AutoSize == false && !lbl.AutoEllipsis)
                {
                    Size need = TextRenderer.MeasureText(lbl.Text, lbl.Font);
                    int avail = b.Width - lbl.Padding.Horizontal;
                    if (need.Width > avail + 2)
                        Problems.Add("CLIPPED  " + here + " textW=" + need.Width + " avail=" + avail + " font=" + lbl.Font.FontFamily.Name + " " + lbl.Font.SizeInPoints.ToString("0.0"));
                }

                CheckBox chk = c as CheckBox;
                if (chk != null && !string.IsNullOrEmpty(chk.Text))
                {
                    Size need = TextRenderer.MeasureText(chk.Text, chk.Font);
                    if (need.Width + 20 > b.Width + 2)
                        Problems.Add("CHK-CLIP " + here + " textW=" + need.Width + "+20 box=" + b.Width);
                }

                RadioButton rb = c as RadioButton;
                if (rb != null && !string.IsNullOrEmpty(rb.Text))
                {
                    Size need = TextRenderer.MeasureText(rb.Text, rb.Font);
                    if (need.Width + 20 > b.Width + 2)
                        Problems.Add("RAD-CLIP " + here + " textW=" + need.Width + "+20 box=" + b.Width);
                }

                RoundedButton rbtn = c as RoundedButton;
                if (rbtn != null && !string.IsNullOrEmpty(rbtn.Text))
                {
                    Size need = TextRenderer.MeasureText(rbtn.Text, rbtn.Font);
                    int iconExtra = rbtn.HasAddUrlBadge ? 28 : ((!rbtn.IconAboveText && !string.IsNullOrEmpty(rbtn.IconName)) ? 20 : 0);
                    if (need.Width + iconExtra > b.Width - 6)
                        Problems.Add("RBTN-TIGHT " + here + " textW=" + need.Width + " iconExtra=" + iconExtra + " box=" + b.Width);
                }
                else
                {
                    Button btn = c as Button;
                    if (btn != null && !string.IsNullOrEmpty(btn.Text))
                    {
                        Size need = TextRenderer.MeasureText(btn.Text, btn.Font);
                        if (need.Width > b.Width - 8)
                            Problems.Add("BTN-TIGHT " + here + " textW=" + need.Width + " box=" + b.Width);
                    }
                }

                // Sibling overlap check across all controls (labels, buttons, inputs, panels).
                foreach (Control other in siblings)
                {
                    if (object.ReferenceEquals(other, c)) continue;
                    if (c.Parent != other.Parent) continue;
                    bool aInsideB = other.Bounds.Contains(c.Bounds) || c.Bounds.Contains(other.Bounds);
                    if (aInsideB) continue;
                    if (!c.Bounds.IntersectsWith(other.Bounds)) continue;
                    Problems.Add("OVERLAP  " + here + " " + c.Bounds + "  vs  " + other.GetType().Name + "[" + Shorten(other.Text) + "] " + other.Bounds);
                }

                if (c.Controls.Count > 0)
                {
                    Walk(c, c.ClientSize, here);
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        static void Dump(Form form, string tag)
        {
            string dir = Path.Combine(Path.GetTempPath(), "hf_layout");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, tag + ".txt");
            using (StreamWriter w = new StreamWriter(file))
            {
                WriteTree(w, form, 0);
            }
            try
            {
                using (Bitmap bmp = new Bitmap(form.Width, form.Height))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        try { PrintWindow(form.Handle, hdc, 2); }
                        finally { g.ReleaseHdc(hdc); }
                    }
                    bmp.Save(Path.Combine(dir, tag + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch { }
        }

        static void WriteTree(StreamWriter w, Control c, int depth)
        {
            w.WriteLine(new string(' ', depth * 2) + c.GetType().Name + " " + c.Bounds + " vis=" + c.Visible +
                        " font=" + c.Font.FontFamily.Name + "/" + c.Font.SizeInPoints.ToString("0.0") +
                        " back=" + ColorName(c.BackColor) + " fore=" + ColorName(c.ForeColor) +
                        (string.IsNullOrEmpty(c.Text) ? "" : " text=" + Shorten(c.Text)));
            foreach (Control child in c.Controls) WriteTree(w, child, depth + 1);
        }

        static string ColorName(Color c)
        {
            return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2");
        }

        static string Shorten(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= 42 ? s : s.Substring(0, 39) + "...";
        }

        static void Report()
        {
            Console.WriteLine();
            Console.WriteLine("=== PROBLEMS: " + Problems.Count);
            foreach (string p in Problems) Console.WriteLine(" - " + p);
        }
    }
}
