using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Account2FA
{
    /// <summary>標準 TOTP(RFC 6238):SHA1、30 秒、6 位數。</summary>
    public static class Totp
    {
        public const int Period = 30;
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        public static string NormalizeKey(string key)
        {
            return Regex.Replace(key ?? "", @"\s", "").TrimEnd('=').ToUpperInvariant();
        }

        public static bool IsValidKey(string key)
        {
            return Regex.IsMatch(NormalizeKey(key), "^[A-Z2-7]{16,}$");
        }

        static byte[] Decode(string key)
        {
            var bytes = new List<byte>();
            int buffer = 0, bits = 0;
            foreach (char c in key)
            {
                buffer = ((buffer << 5) | Alphabet.IndexOf(c)) & 0xFFFF;
                bits += 5;
                if (bits >= 8)
                {
                    bits -= 8;
                    bytes.Add((byte)(buffer >> bits));
                }
            }
            return bytes.ToArray();
        }

        public static long UnixNow()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        public static string Compute(string key, long step)
        {
            byte[] msg = BitConverter.GetBytes(step);
            if (BitConverter.IsLittleEndian) Array.Reverse(msg);
            byte[] hash;
            using (var hmac = new HMACSHA1(Decode(NormalizeKey(key)))) hash = hmac.ComputeHash(msg);
            int o = hash[hash.Length - 1] & 0x0F;
            int n = ((hash[o] & 0x7F) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
            return (n % 1000000).ToString("D6");
        }
    }

    public class Account : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        void Changed(string name)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }

        string user, password, key, code = "";
        DateTime created;
        bool reveal;
        int number, left = Totp.Period;
        long step = -1;

        public string User { get { return user; } set { user = value; Changed("User"); } }
        public string Password { get { return password; } set { password = value; Changed("Password"); Changed("PasswordText"); } }
        public string Key { get { return key; } set { key = Totp.NormalizeKey(value); step = -1; } }
        public DateTime Created { get { return created; } set { created = value; Changed("CreatedText"); } }
        public bool Reveal { get { return reveal; } set { reveal = value; Changed("PasswordText"); Changed("RevealText"); } }
        public int Number { get { return number; } set { if (number != value) { number = value; Changed("Number"); } } }

        public string PasswordText { get { return reveal ? password : "••••••••"; } }
        public string RevealText { get { return reveal ? "隱藏" : "顯示"; } }
        public string CreatedText { get { return created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); } }
        public string Code { get { return code; } }
        public string CodeText { get { return code.Length == 6 ? code.Substring(0, 3) + " " + code.Substring(3) : code; } }
        public int Left { get { return left; } }
        public string LeftText { get { return left + " 秒"; } }
        public bool Expiring { get { return left <= 5; } }

        public void Tick(long now)
        {
            long s = now / Totp.Period;
            if (s != step)
            {
                step = s;
                code = Totp.Compute(key, s);
                Changed("CodeText");
            }
            int l = Totp.Period - (int)(now % Totp.Period);
            if (l != left)
            {
                left = l;
                Changed("Left"); Changed("LeftText"); Changed("Expiring");
            }
        }
    }

    public static class Parser
    {
        /// <summary>解析一行「帳號-密碼-2FA」。也接受 ----、|、Tab 分隔。</summary>
        public static bool TryParse(string line, out string user, out string pass, out string key)
        {
            user = pass = key = null;
            line = (line ?? "").Trim().Trim('\uFEFF');
            foreach (string sep in new[] { "----", "\t", "|" })
            {
                string[] p = line.Split(new[] { sep }, StringSplitOptions.None);
                if (p.Length >= 3 && Totp.IsValidKey(p[p.Length - 1]))
                    return Finish(p[0], string.Join(sep, p.Skip(1).Take(p.Length - 2)), p[p.Length - 1], out user, out pass, out key);
            }

            // 單一「-」:金鑰一定不含「-」,所以取最後一段;帳號是 email 時,
            // 從網域的「.xxx」之後才找分隔,避免信箱本身的「-」被切斷。密碼可含「-」。
            int last = line.LastIndexOf('-');
            if (last <= 0 || !Totp.IsValidKey(line.Substring(last + 1))) return false;
            string head = line.Substring(0, last);
            Match m = Regex.Match(head, @"^([^\s@]+@[^\s@]+?\.[A-Za-z]{2,}(?:\.[A-Za-z]{2,})*)\s*-(.+)$");
            if (!m.Success) m = Regex.Match(head, @"^([^-]+)-(.+)$");
            if (!m.Success) return false;
            return Finish(m.Groups[1].Value, m.Groups[2].Value, line.Substring(last + 1), out user, out pass, out key);
        }

        static bool Finish(string u, string p, string k, out string user, out string pass, out string key)
        {
            user = u.Trim(); pass = p.Trim(); key = Totp.NormalizeKey(k);
            return user.Length > 0 && pass.Length > 0;
        }
    }

    public class ImportResult
    {
        public int Added, Updated;
        public List<string> BadLines = new List<string>();
        public List<int> BadNumbers = new List<int>();
    }

    /// <summary>帳號資料,以 Windows DPAPI 加密,只有同一個 Windows 使用者能解開。</summary>
    public class Store
    {
        readonly string path;
        public readonly List<Account> Items = new List<Account>();
        public string LoadWarning;

        public Store(string path) { this.path = path; }

        /// <summary>第一次開新版時,把舊版的資料複製過來;舊檔保留不動。</summary>
        public static void Migrate(string oldPath, string newPath)
        {
            if (File.Exists(newPath) || !File.Exists(oldPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(newPath));
            string tmp = newPath + ".tmp";
            File.Copy(oldPath, tmp, true);
            File.Move(tmp, newPath);
        }

        public void Load()
        {
            if (!File.Exists(path)) return;
            try
            {
                string text = Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
                var loaded = new List<Account>();
                foreach (string line in text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] f = line.Split('\t');
                    loaded.Add(new Account
                    {
                        User = Un64(f[0]), Password = Un64(f[1]), Key = Un64(f[2]),
                        Created = new DateTime(long.Parse(f[3], CultureInfo.InvariantCulture))
                    });
                }
                Items.AddRange(loaded);
            }
            catch (Exception ex)
            {
                // 讀不出來時保留原檔,避免之後存檔把它蓋掉
                string keep = path + ".無法讀取-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Copy(path, keep);
                LoadWarning = "無法讀取帳號資料:" + ex.Message + "\n\n原檔已保留在:\n" + keep;
            }
        }

        public void Save()
        {
            var sb = new StringBuilder();
            foreach (Account a in Items)
                sb.Append(To64(a.User)).Append('\t').Append(To64(a.Password)).Append('\t').Append(To64(a.Key))
                  .Append('\t').Append(a.Created.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(sb.ToString()), null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        public ImportResult Import(string text)
        {
            var r = new ImportResult();
            var index = new Dictionary<string, Account>(StringComparer.OrdinalIgnoreCase);
            foreach (Account a in Items) index[a.User] = a;
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length == 0) continue;
                string u, p, k;
                if (!Parser.TryParse(lines[i], out u, out p, out k))
                {
                    r.BadLines.Add(lines[i]);
                    r.BadNumbers.Add(i + 1);
                    continue;
                }
                Account old;
                if (index.TryGetValue(u, out old)) { old.Password = p; old.Key = k; r.Updated++; }
                else
                {
                    var a = new Account { User = u, Password = p, Key = k, Created = DateTime.Now };
                    Items.Add(a); index[u] = a; r.Added++;
                }
            }
            return r;
        }

        static string To64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }
        static string Un64(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
    }
}
