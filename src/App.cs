using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyTitle("GPT 管理器")]
[assembly: AssemblyProduct("GPT 管理器")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace GptManager
{
    public class MainView
    {
        public readonly Window Window;
        readonly Store store;
        readonly TextBox search;
        readonly ListBox list;
        readonly TextBlock empty, count, status, searchHint;
        readonly CheckBox showAll, pin;
        readonly DispatcherTimer timer, statusTimer;

        T Get<T>(string name) where T : class { return Window.FindName(name) as T; }

        public MainView(Store store)
        {
            this.store = store;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window = (Window)XamlReader.Load(s);
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                if (s != null) Window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            search = Get<TextBox>("Search"); searchHint = Get<TextBlock>("SearchHint");
            list = Get<ListBox>("List"); empty = Get<TextBlock>("Empty");
            count = Get<TextBlock>("Count"); status = Get<TextBlock>("Status");
            showAll = Get<CheckBox>("ShowAll"); pin = Get<CheckBox>("Pin");

            search.TextChanged += delegate { Refresh(); };
            showAll.Click += delegate { foreach (Account a in store.Items) a.Reveal = showAll.IsChecked == true; };
            pin.Click += delegate { Window.Topmost = pin.IsChecked == true; };
            Get<Button>("ImportBtn").Click += delegate { ShowImport(); };
            Get<Button>("ExportBtn").Click += delegate { Export(); };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(RowClick));

            statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            statusTimer.Tick += delegate { statusTimer.Stop(); status.Text = ""; };
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += delegate { TickAll(); };
            timer.Start();
            Window.Closed += delegate { timer.Stop(); statusTimer.Stop(); };
            Window.Loaded += delegate { FitColumns(); };
            Refresh();
        }

        double TextWidth(string text)
        {
            var t = new TextBlock { Text = text, FontFamily = Window.FontFamily, FontSize = Window.FontSize };
            TextOptions.SetTextFormattingMode(t, TextFormattingMode.Display);
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(t.DesiredSize.Width);
        }

        /// <summary>依最長的帳號和密碼決定全部列共用的欄寬;放不下時加寬視窗,再不夠就橫向捲動。</summary>
        void FitColumns()
        {
            // 每個欄位除了文字,還要留按鈕和間距的位置
            double user = 270, pass = 250;
            foreach (Account a in store.Items)
            {
                user = Math.Max(user, TextWidth(a.User) + 90);
                pass = Math.Max(pass, TextWidth(a.Password) + 144);
            }
            Window.Resources["UserCol"] = new GridLength(user);
            Window.Resources["PassCol"] = new GridLength(pass);
            double need = 44 + user + pass + 256 + 136 + 116 + 44;
            Get<Grid>("Table").MinWidth = need;
            if (!Window.IsLoaded || Window.WindowState != WindowState.Normal) return;
            double extra = need - Get<ScrollViewer>("HScroll").ActualWidth;
            if (extra <= 0) return;
            Rect area = SystemParameters.WorkArea;
            double width = Math.Min(Window.ActualWidth + extra, area.Width);
            if (width <= Window.ActualWidth) return;
            Window.Width = width;
            if (Window.Left >= area.Left && Window.Left + width > area.Right) Window.Left = area.Right - width;
        }

        void TickAll()
        {
            long now = Totp.UnixNow();
            foreach (Account a in store.Items) a.Tick(now);
        }

        public void Refresh()
        {
            TickAll();
            FitColumns();
            string q = search.Text.Trim();
            searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < store.Items.Count; i++) store.Items[i].Number = i + 1;
            List<Account> view = store.Items
                .Where(a => a.User.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            list.ItemsSource = view;
            empty.Text = view.Count > 0 ? "" : store.Items.Count == 0
                ? "還沒有帳號\n按右上角「匯入帳號」,貼上「帳號-密碼-2FA金鑰」,一行一個" : "找不到符合的帳號";
            count.Text = q.Length == 0 ? "共 " + store.Items.Count + " 個帳號" : "符合 " + view.Count + " / " + store.Items.Count + " 個";
        }

        public void Say(string text)
        {
            status.Text = text;
            statusTimer.Stop(); statusTimer.Start();
        }

        bool Save()
        {
            try { store.Save(); return true; }
            catch (Exception ex)
            {
                MessageBox.Show(Window, "存檔失敗,這次的變更關閉程式後會消失:\n" + ex.Message, "GPT 管理器", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        void RowClick(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button;
            var a = b == null ? null : b.DataContext as Account;
            if (a == null) return;
            switch (b.Tag as string)
            {
                case "user": Copy(b, a.User, "帳號 " + a.User); break;
                case "pass": Copy(b, a.Password, a.User + " 的密碼"); break;
                case "code":
                    a.Tick(Totp.UnixNow());
                    Copy(b, a.Code, a.User + " 的驗證碼 " + a.Code); break;
                case "reveal": a.Reveal = !a.Reveal; break;
                case "edit": ShowEdit(a); break;
                case "delete":
                    if (MessageBox.Show(Window, "確定要刪除這個帳號嗎?刪除後無法復原。\n\n" + a.User, "刪除帳號",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                    {
                        store.Items.Remove(a);
                        bool ok = Save();
                        Refresh();
                        if (ok) Say("已刪除 " + a.User);
                    }
                    break;
            }
        }

        void Copy(Button b, string text, string what)
        {
            try { Clipboard.SetDataObject(text, true); }
            catch (ExternalException)
            {
                Say("複製失敗,剪貼簿正被其他程式使用,請再按一次");
                return;
            }
            Say("已複製 " + what);
            b.Content = "已複製";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            t.Tick += delegate { t.Stop(); b.Content = "複製"; };
            t.Start();
        }

        Window Dialog(string title, double width, UIElement content)
        {
            var w = new Window
            {
                Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window, ShowInTaskbar = false,
                FontFamily = Window.FontFamily, FontSize = 14, Foreground = Window.Foreground,
                Background = Window.Background, Content = content, Icon = Window.Icon
            };
            w.Resources.MergedDictionaries.Add(Window.Resources);
            return w;
        }

        static TextBlock Note(string text)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), LineHeight = 22 };
        }

        Button Btn(string text, bool primary)
        {
            var b = new Button { Content = text, Height = 34, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            if (primary) b.Style = (Style)Window.Resources["Primary"];
            return b;
        }

        void ShowImport()
        {
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(Note("一行一個帳號,格式:帳號-密碼-2FA金鑰\n帳號已存在時,會更新它的密碼和金鑰。"));
            var box = new TextBox
            {
                Height = 260, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI"),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6)
            };
            panel.Children.Add(box);
            var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xB3, 0x36, 0x1E)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(error);
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            Button file = Btn("從 txt 檔讀取", false), ok = Btn("匯入", true), cancel = Btn("取消", false);
            file.Margin = new Thickness(0);
            DockPanel.SetDock(ok, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
            cancel.IsCancel = true;
            row.Children.Add(file); row.Children.Add(ok); row.Children.Add(cancel);
            panel.Children.Add(row);
            Window w = Dialog("匯入帳號", 680, panel);

            file.Click += delegate
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "文字檔 (*.txt;*.csv)|*.txt;*.csv|所有檔案|*.*" };
                if (d.ShowDialog(w) != true) return;
                try { box.Text = ReadText(d.FileName); }
                catch (Exception ex) { error.Text = "讀取失敗:" + ex.Message; }
            };
            ok.Click += delegate
            {
                ImportResult r = store.Import(box.Text);
                if (r.Added + r.Updated > 0)
                {
                    bool saved = Save();
                    if (showAll.IsChecked == true) foreach (Account a in store.Items) a.Reveal = true;
                    Refresh();
                    if (saved) Say("新增 " + r.Added + " 個,更新 " + r.Updated + " 個");
                }
                if (r.BadLines.Count == 0 && r.Added + r.Updated > 0) { w.Close(); return; }
                if (r.BadLines.Count == 0) { error.Text = "請先貼上帳號"; return; }
                // 只留下有問題的行,讓使用者直接修正後再匯入
                error.Text = "已新增 " + r.Added + " 個、更新 " + r.Updated + " 個。有 " + r.BadLines.Count + " 行無法辨識(原本第 "
                    + string.Join("、", r.BadNumbers.Take(10)) + (r.BadNumbers.Count > 10 ? "…" : "")
                    + " 行),已留在上面,請修正後再匯入。2FA 金鑰只會有英文字母和數字 2–7,至少 16 碼。";
                box.Text = string.Join("\r\n", r.BadLines);
            };
            box.Focus();
            w.ShowDialog();
        }

        static string ReadText(string path)
        {
            byte[] raw = File.ReadAllBytes(path);
            using (var r = new StreamReader(new MemoryStream(raw), new UTF8Encoding(false, true), true))
            {
                try { return r.ReadToEnd(); }
                catch (DecoderFallbackException) { return Encoding.Default.GetString(raw); }
            }
        }

        void ShowEdit(Account a)
        {
            var panel = new StackPanel { Margin = new Thickness(18) };
            Func<string, string, TextBox> field = (label, value) =>
            {
                panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
                var t = new TextBox { Text = value, Height = 32, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
                panel.Children.Add(t);
                return t;
            };
            TextBox user = field("帳號", a.User), pass = field("密碼", a.Password), key = field("2FA 金鑰", a.Key),
                created = field("建立時間(例:2026-01-31 09:30)", a.CreatedText);
            var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xB3, 0x36, 0x1E)), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(error);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            Button ok = Btn("儲存", true), cancel = Btn("取消", false);
            ok.IsDefault = true; cancel.IsCancel = true;
            row.Children.Add(cancel); row.Children.Add(ok);
            panel.Children.Add(row);
            Window w = Dialog("編輯帳號", 480, panel);
            ok.Click += delegate
            {
                string u = user.Text.Trim();
                DateTime time;
                if (u.Length == 0 || pass.Text.Length == 0) { error.Text = "帳號和密碼不能空白"; return; }
                if (store.Items.Any(x => x != a && string.Equals(x.User, u, StringComparison.OrdinalIgnoreCase))) { error.Text = "已經有這個帳號"; return; }
                if (!Totp.IsValidKey(key.Text)) { error.Text = "2FA 金鑰只能有英文字母和數字 2–7,至少 16 碼"; return; }
                if (!DateTime.TryParse(created.Text, CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) { error.Text = "建立時間格式不對"; return; }
                a.User = u; a.Password = pass.Text; a.Key = key.Text;
                if (created.Text != a.CreatedText) a.Created = time;
                bool saved = Save();
                Refresh();
                if (saved) Say("已儲存 " + u);
                w.Close();
            };
            w.ShowDialog();
        }

        void Export()
        {
            if (store.Items.Count == 0) { Say("沒有帳號可以匯出"); return; }
            if (MessageBox.Show(Window, "備份檔是沒有加密的文字檔,拿到檔案的人就能登入這些帳號。請存放在安全的地方。\n\n要繼續嗎?", "匯出備份",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "文字檔 (*.txt)|*.txt", FileName = "GPT帳號備份-" + DateTime.Now.ToString("yyyyMMdd") + ".txt" };
            if (d.ShowDialog(Window) != true) return;
            try
            {
                File.WriteAllLines(d.FileName, store.Items.Select(a => a.User + "----" + a.Password + "----" + a.Key), new UTF8Encoding(true));
                Say("已匯出 " + store.Items.Count + " 個帳號");
            }
            catch (Exception ex) { MessageBox.Show(Window, "匯出失敗:" + ex.Message, "GPT 管理器", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (new Mutex(true, @"Local\GptManager-SingleInstance", out first))
            {
                if (!first) { MessageBox.Show("GPT 管理器已經開啟了。", "GPT 管理器"); return; }
                try
                {
                    var store = new Store(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "GPT管理器", "accounts.dat"));
                    store.Load();
                    var view = new MainView(store);
                    if (store.LoadWarning != null)
                        view.Window.Loaded += delegate { MessageBox.Show(view.Window, store.LoadWarning, "GPT 管理器", MessageBoxButton.OK, MessageBoxImage.Warning); };
                    new Application().Run(view.Window);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("程式發生錯誤:\n" + ex.Message, "GPT 管理器", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }
}
