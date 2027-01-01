using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Account2FA
{
    // 只用假帳號;不會碰到正式資料檔。用法:tests.exe <暫存資料夾>
    public static class Tests
    {
        static int failed;
        static void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failed++; }
        static void Parse(string line, string eu, string ep, string ek)
        {
            string u, p, k;
            bool ok = Parser.TryParse(line, out u, out p, out k);
            Check("parse " + line, eu == null ? !ok : ok && u == eu && p == ep && k == ek);
        }
        static T Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                T t = c as T;
                if (t != null && match(t)) return t;
                t = Find(c, match);
                if (t != null) return t;
            }
            return null;
        }
        static void Pump(int ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); f.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(f);
        }
        // 剪貼簿可能剛好被其他程式占用,稍等再試
        static string ReadClip()
        {
            for (int i = 0; ; i++)
            {
                try { return Clipboard.GetText(); }
                catch (System.Runtime.InteropServices.ExternalException) { if (i == 20) throw; Pump(100); }
            }
        }
        static void Shot(Window w, string path)
        {
            var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var s = File.Create(path)) enc.Save(s);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            string dir = args[0];
            const string K = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
            Check("RFC6238 t=59", Totp.Compute(K, 59 / 30) == "287082");
            Check("RFC6238 t=1111111109", Totp.Compute(K, 1111111109 / 30) == "081804");
            Check("RFC6238 t=2000000000", Totp.Compute(K, 2000000000 / 30) == "279037");
            Check("RFC6238 t=20000000000", Totp.Compute(K, 20000000000L / 30) == "353130");

            Parse("a@b.com-pw123-" + K, "a@b.com", "pw123", K);
            Parse("my-name@my-site.com-p-w-1-" + K.ToLower(), "my-name@my-site.com", "p-w-1", K);
            Parse("a@mail.com.tw-pw.x-" + K, "a@mail.com.tw", "pw.x", K);
            Parse("a@b.com-p@ss-" + K, "a@b.com", "p@ss", K);
            Parse("a@b.com----p-w----" + K, "a@b.com", "p-w", K);
            Parse("a@b.com|pw|" + K, "a@b.com", "pw", K);
            Parse("user1-pw-GEZD GNBV GY3T QOJQ", "user1", "pw", "GEZDGNBVGY3TQOJQ");
            Parse("a@b.com-pw", null, null, null);
            Parse("a@b.com-" + K, null, null, null);
            Parse("a@b.com-pw-KEY01890189018901", null, null, null);

            string path = Path.Combine(dir, "t-" + Guid.NewGuid().ToString("N"), "accounts.dat");
            var s1 = new Store(path);
            string text = string.Join("\r\n", Enumerable.Range(1, 300).Select(i => "demo" + i + "@example.com-FakePass-" + i + "-" + K.Substring(0, 24) + "ABCDEFGH".Substring(i % 8) + "ABCDEFGH"));
            ImportResult r = s1.Import(text + "\r\n\r\nbad line");
            Check("import 300, 1 bad", r.Added == 300 && r.BadLines.Count == 1 && r.BadNumbers[0] == 302);
            s1.Save(); s1.Save();
            var s2 = new Store(path); s2.Load();
            Check("save/load", s2.Items.Count == 300 && s2.Items[6].Password == "FakePass-7" && s2.Items[6].Created == s1.Items[6].Created && s2.Items[6].Key == s1.Items[6].Key);
            Check("file is encrypted", !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("FakePass-7"))));
            DateTime c = s2.Items[0].Created;
            r = s2.Import("DEMO1@example.com-NewPass-" + K);
            Check("duplicate updates", r.Updated == 1 && s2.Items.Count == 300 && s2.Items[0].Password == "NewPass" && s2.Items[0].Created == c);
            string bad = Path.Combine(dir, "bad-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(bad);
            File.WriteAllText(Path.Combine(bad, "accounts.dat"), "garbage");
            var s3 = new Store(Path.Combine(bad, "accounts.dat")); s3.Load();
            Check("corrupt file kept", s3.LoadWarning != null && Directory.GetFiles(bad).Length == 2);

            string moved = Path.Combine(dir, "m-" + Guid.NewGuid().ToString("N"), "new", "accounts.dat");
            Store.Migrate(path + ".none", moved);
            Check("migrate: nothing to move", !File.Exists(moved));
            Store.Migrate(path, moved);
            var s4 = new Store(moved); s4.Load();
            Check("migrate keeps accounts and old file", s4.Items.Count == 300 && s4.Items[6].Created == s1.Items[6].Created && File.Exists(path));
            s4.Items.RemoveAt(0); s4.Save(); Store.Migrate(path, moved);
            var s5 = new Store(moved); s5.Load();
            Check("migrate never overwrites new data", s5.Items.Count == 299);

            s2.Items[1].User = "99example-longname+abc1d@icloud.example.com";
            s2.Items[3].User = "a.very.long.account.name.for.layout.testing+tag12345@mail.example.com.tw";
            s2.Items[4].User = "x@y.co"; s2.Items[4].Password = "A-Very-Long-Fake-Password-123456"; s2.Items[4].Reveal = true;
            var v = new MainView(s2);
            Window w = v.Window;
            w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -5000; w.Top = 0; w.ShowActivated = false; w.ShowInTaskbar = false;
            w.Show(); Pump(800);
            Check("code shown", s2.Items[0].Code == Totp.Compute(K, Totp.UnixNow() / 30));
            Check("list is virtualized", ((ListBox)w.FindName("List")).ItemContainerGenerator.ContainerFromIndex(250) == null);
            var lb = (ListBox)w.FindName("List");
            foreach (string tag in new[] { "user", "pass", "code", "edit", "delete" })
            {
                string tg = tag;
                var xs = Enumerable.Range(0, 8).Select(i => {
                    var b = Find<Button>(lb.ItemContainerGenerator.ContainerFromIndex(i), q => (q.Tag as string) == tg);
                    return Math.Round(b.TranslatePoint(new Point(b.ActualWidth, 0), lb).X, 1); }).ToList();
                Check("column aligned: " + tag + " " + xs[0], xs.Distinct().Count() == 1 && xs[0] < lb.ActualWidth - 17);
            }
            foreach (int i in new[] { 1, 3, 4 })
            {
                var row = lb.ItemContainerGenerator.ContainerFromIndex(i);
                foreach (string text0 in new[] { s2.Items[i].User, s2.Items[i].PasswordText })
                {
                    string want = text0;
                    var t = Find<TextBlock>(row, q => q.Text == want);
                    double actual = t.ActualWidth;
                    var m = new TextBlock { Text = want, FontFamily = t.FontFamily, FontSize = t.FontSize };
                    TextOptions.SetTextFormattingMode(m, TextFormattingMode.Display);
                    m.Measure(new Size(9999, 99));
                    Check("full text visible: " + want, actual >= m.DesiredSize.Width - 0.5);
                }
            }
            Find<Button>(w, b => (b.Tag as string) == "reveal").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("reveal", s2.Items[0].PasswordText == "NewPass");

            // 剪貼簿只有文字或空白時才測,測完還原
            IDataObject data = Clipboard.GetDataObject();
            bool isEmpty = data == null || data.GetFormats().Length == 0;
            if (isEmpty || Clipboard.ContainsText())
            {
                string old = isEmpty ? null : ReadClip();
                Find<Button>(w, b => (b.Tag as string) == "code").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check("copy code to clipboard", ReadClip() == s2.Items[0].Code);
                Find<Button>(w, b => (b.Tag as string) == "user").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check("copy user to clipboard", ReadClip() == "demo1@example.com");
                Find<Button>(w, b => (b.Tag as string) == "pass").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check("copy password to clipboard", ReadClip() == "NewPass");
                if (old == null) Clipboard.Clear(); else Clipboard.SetText(old);
            }
            else Console.WriteLine("SKIP clipboard (non-text content)");
            Pump(300);
            Shot(w, Path.Combine(dir, "main.png"));

            w.Width = 1000; Pump(300); Shot(w, Path.Combine(dir, "narrow.png"));
            // 真的等到下一個 30 秒週期,確認畫面上的碼自己換掉
            TextBlock shown = Find<TextBlock>(w, t => t.FontSize == 23);
            string before = shown.Text;
            Pump((s2.Items[0].Left + 1) * 1000);
            Check("code auto-refreshed " + before + " -> " + shown.Text, shown.Text != before && shown.Text.Replace(" ", "") == Totp.Compute(K, Totp.UnixNow() / 30));
            ((TextBox)w.FindName("Search")).Text = "demo29"; Pump(200);
            Check("search", ((ListBox)w.FindName("List")).Items.Count == 11);

            foreach (string btn in new[] { "ImportBtn", "edit" })
            {
                string name = btn;
                w.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Window d = w.OwnedWindows[0];
                    d.UpdateLayout(); Shot(d, Path.Combine(dir, name + ".png")); d.Close();
                }), DispatcherPriority.ApplicationIdle);
                Button target = name == "edit" ? Find<Button>(w, b => (b.Tag as string) == "edit") : (Button)w.FindName(name);
                target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            w.Close();
            Console.WriteLine(failed == 0 ? "ALL PASS" : failed + " FAILED");
            return failed;
        }
    }
}
