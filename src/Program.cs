using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EpsonL5190Tool
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    // ------------------------------------------------------------------ PROFİLLER
    public class Profile
    {
        public string Name;
        public int Rkey;
        public string Wkey;
        public int[] MainOids;
        public double MainDivider;
        public int[] BorderlessOids;
        public double BorderlessDivider;
        public Dictionary<int, int> ResetMap = new Dictionary<int, int>();

        public Profile(string name, int rkey, string wkey, int[] mainOids, double mainDiv,
                       int[] borderOids, double borderDiv, int[] resetPairs)
        {
            Name = name; Rkey = rkey; Wkey = wkey;
            MainOids = mainOids; MainDivider = mainDiv;
            BorderlessOids = borderOids; BorderlessDivider = borderDiv;
            if (resetPairs != null)
                for (int i = 0; i + 1 < resetPairs.Length; i += 2) ResetMap[resetPairs[i]] = resetPairs[i + 1];
        }
    }

    // ------------------------------------------------------------------ FORM
    public class MainForm : Form
    {
        readonly TextBox txtIp = new TextBox { Text = "192.168.1.50", Width = 110 };
        readonly TextBox txtCommunity = new TextBox { Text = "public", Width = 60 };
        readonly ComboBox cmbVer = new ComboBox { Width = 80, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly TextBox txtRkey = new TextBox { Text = "0797", Width = 60 };
        readonly TextBox txtWkey = new TextBox { Width = 80 };
        readonly TextBox txtLog = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9) };

        static readonly List<Profile> Profiles = BuildProfiles();
        Profile _profile;
        EpsonStatus _status;

        public MainForm()
        {
            Text = "Epson L5190 / L-serisi WiFi Bakım Aracı — v0.5.0 + EWR 1.6.2";
            Width = 1060; Height = 700;
            StartPosition = FormStartPosition.CenterScreen;

            cmbVer.Items.AddRange(new object[] { "SNMP v1", "SNMP v2c" });
            cmbVer.SelectedIndex = 0;

            var row1 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6), WrapContents = false };
            row1.Controls.Add(Lbl("Yazıcı IP:"));
            row1.Controls.Add(txtIp);
            row1.Controls.Add(Lbl("Community:"));
            row1.Controls.Add(txtCommunity);
            row1.Controls.Add(cmbVer);
            row1.Controls.Add(Btn("Ağda Ara (UDP)", async (s, e) => await DiscoverAsync()));
            row1.Controls.Add(Btn("Alt Ağ Tara (/24)", async (s, e) => await ScanSubnetAsync()));
            row1.Controls.Add(Btn("Oku (Durum)", async (s, e) => await ReadStatusAsync()));

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6), WrapContents = false };
            row2.Controls.Add(Lbl("rkey (hex):"));
            row2.Controls.Add(txtRkey);
            row2.Controls.Add(Lbl("wkey:"));
            row2.Controls.Add(txtWkey);
            row2.Controls.Add(Btn("Profil Algıla", async (s, e) => await DetectProfileAsync()));
            row2.Controls.Add(Btn("Atık Oku", async (s, e) => await ReadWasteAsync()));
            row2.Controls.Add(Btn("Atık Sıfırla (%0)", async (s, e) => await ResetWasteAsync()));
            row2.Controls.Add(Btn("Geçici Sıfırla (rw)", async (s, e) => await TempResetAsync()));

            var row3 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6), WrapContents = false };
            row3.Controls.Add(Btn("Kafa Temizle (Normal)", async (s, e) => await CleanAsync(0, "Normal temizlik")));
            row3.Controls.Add(Btn("HARD CLEAN (Power Clean)", async (s, e) => await CleanAsync(1, "Power Clean (hard clean)")));
            row3.Controls.Add(Btn("Yeniden Başlat", async (s, e) => await RestartAsync()));
            row3.Controls.Add(Btn("Port Tara", async (s, e) => await ProbePortsAsync()));
            row3.Controls.Add(Btn("OID Tara (Epson MIB)", async (s, e) => await WalkOidsAsync()));
            row3.Controls.Add(Btn("WIC Reset Başlat", (s, e) => LaunchWic()));

            var row4 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6), WrapContents = false };
            row4.Controls.Add(Lbl("EWR 1.6.2:"));
            row4.Controls.Add(Btn("EWR Durum (Salt Okunur)", (s, e) => LaunchEwr(false)));
            row4.Controls.Add(Btn("EWR Atık Sıfırla", (s, e) => LaunchEwr(true)));

            Controls.Add(txtLog);
            Controls.Add(row4);
            Controls.Add(row3);
            Controls.Add(row2);
            Controls.Add(row1);

            Log("Epson L5190 WiFi Bakım Aracı v0.5.0 + EWR 1.6.2 hazır.");
            Log("EWR motoru ayrı süreç olarak paketlenmiştir; kendi veritabanı, yedekleme ve read-back doğrulamasını kullanır.");
            Log("EWR ağ yazma işlemi firmware tarafından engellenirse USB bağlantısı gerektirebilir.");
            Log("L5190 rkey varsayılanı: 0x0797. wkey doğrulanmadığı için L5190 EEPROM yazımı kilitlidir.");
            Log("Not: Atık/kenarlıksız ped sıfırlama yalnızca SNMP kontrol kanalı açıksa çalışır;");
            Log("     yeni firmware'de (L3250/L3260/L5190 vb.) kanal kilitliyse USB + WIC Reset gerekir.");
            Log("     Kafa temizleme (0x84) ve durum okuma çoğu modelde WiFi'dan çalışır.");
        }

        // ---------------------------------------------------------- yardımcılar
        static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Padding = new Padding(0, 7, 0, 0) }; }
        static Button Btn(string t, EventHandler h) { var b = new Button { Text = t, AutoSize = true, Height = 28 }; b.Click += h; return b; }
        int VerIndex() { return cmbVer.SelectedIndex == 1 ? 1 : 0; }
        EpsonCtrl MakeCtrl() { return new EpsonCtrl(txtIp.Text.Trim(), txtCommunity.Text.Trim(), VerIndex()); }

        void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), s); return; }
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
        }

        static string DecodeText(byte[] b)
        {
            if (b == null) return "(yanıt yok)";
            string s = Encoding.GetEncoding("ISO-8859-1").GetString(b);
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(c >= 32 && c < 127 ? c : (c == '\r' || c == '\n' ? c : '.'));
            return sb.ToString().Trim();
        }

        static List<int> SortedKeys(Dictionary<int, int> d) { var l = new List<int>(d.Keys); l.Sort(); return l; }

        static List<Profile> BuildProfiles()
        {
            var list = new List<Profile>();
            // L5190 / L4160 / L3150 ailesi (Maribaya) — ana atık 48,49,47 ; kenarlıksız 50,51,47
            list.Add(new Profile("L5190 / L4160 / L3150 ailesi", 0x0797, "Maribaya",
                new int[] { 48, 49, 47 }, 63.46, new int[] { 50, 51, 47 }, 34.16,
                new int[] { 48, 0, 49, 0, 47, 0, 52, 0, 53, 0, 54, 94, 50, 0, 51, 0, 55, 94, 28, 0 }));
            // ET-2400/2800/2810/4800 ailesi (Maribaya, rkey 0x364A)
            list.Add(new Profile("ET-2400/2800/2810/4800 ailesi", 0x364A, "Maribaya",
                new int[] { 48, 49, 47 }, 63.46, new int[] { 50, 51, 47 }, 34.16,
                new int[] { 48, 0, 49, 0, 47, 0, 52, 0, 53, 0, 54, 94, 50, 0, 51, 0, 55, 94, 28, 0, 252, 0, 253, 0, 254, 0, 255, 94 }));
            list.Add(new Profile("L355", 0x0941, "Wakatobi",
                new int[] { 24, 25, 30 }, 65.0, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L365", 0x0282, "Gerbera*",
                new int[] { 24, 25 }, 62.07, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L366", 0x0282, "Gerbera*",
                new int[] { 24, 25, 30 }, 62.0625, new int[] { 26, 27, 34 }, 24.20,
                new int[] { 24, 0, 25, 0, 30, 0, 26, 0, 27, 0, 34, 0, 28, 0, 29, 0, 49, 0, 46, 94, 47, 94 }));
            list.Add(new Profile("L405", 0x0395, "Maninjau",
                new int[] { 24, 25, 30 }, 62.07, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L3060 / L396 / ET-2610", 0x0395, "Maninjau",
                new int[] { 24, 25, 30 }, 62.07, new int[] { 26, 27, 34 }, 24.2,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94, 26, 0, 27, 0, 34, 0, 47, 94 }));
            list.Add(new Profile("L130/L220/L310/L360/L565", 0x0282, "Hfscfsb+",
                new int[] { 24, 25, 30 }, 62.07, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L455", 0x0169, "Hb{bojb+",
                new int[] { 24, 25, 30 }, 62.07, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L475 / ET-2550", 0x0144, "Hb{bojb+",
                new int[] { 24, 25, 30 }, 62.07, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L575 / ET-4500", 0x0144, "Hfscfsb+",
                new int[] { 24, 25, 30 }, 62.07, null, 0,
                new int[] { 24, 0, 25, 0, 30, 0, 28, 0, 29, 0, 46, 94 }));
            list.Add(new Profile("L805", 0x0143, "Nfoubxbj",
                new int[] { 28, 29 }, 62.07, null, 0,
                new int[] { 28, 0, 29, 0, 30, 0, 31, 0, 32, 0, 33, 0, 258, 0, 259, 0, 260, 0, 261, 0 }));
            return list;
        }

        // ---------------------------------------------------------- ağ keşfi
        async Task DiscoverAsync()
        {
            string comm = txtCommunity.Text.Trim(); int ver = VerIndex();
            Log("UDP broadcast SNMP taraması yapılıyor...");
            var found = await Task.Run(() => Snmp.BroadcastDiscover(comm, ver, 3000));
            if (found.Count == 0) { Log("Broadcast yanıtı yok. 'Alt Ağ Tara' butonunu deneyin."); return; }
            foreach (var kv in found) Log("  " + kv.Key + "  ->  " + kv.Value);
            if (txtIp.Text.Trim() == "192.168.1.50" || txtIp.Text.Trim().Length == 0) txtIp.Text = found[0].Key;
        }

        async Task ScanSubnetAsync()
        {
            string comm = txtCommunity.Text.Trim(); int ver = VerIndex();
            Log("Alt ağ taraması (/24) başlıyor, birkaç saniye sürebilir...");
            var found = await Task.Run(() => Snmp.ScanSubnetAsync(comm, ver));
            if (found.Count == 0) { Log("Yazıcı bulunamadı."); return; }
            foreach (var kv in found) Log("  " + kv.Key + "  ->  " + kv.Value);
            txtIp.Text = found[0].Key;
        }

        // ---------------------------------------------------------- durum
        async Task ReadStatusAsync()
        {
            string ip = txtIp.Text.Trim();
            if (ip.Length == 0) { Log("IP girin."); return; }
            EpsonCtrl ctrl = MakeCtrl();
            Log("== Durum okunuyor: " + ip + " ==");
            byte[] resp = await Task.Run(() => ctrl.Status());
            if (resp == null)
            {
                Log("EPSON-CTRL (st) yanıtı yok — SNMP kontrol kanalı bu yazıcıda kapalı olabilir.");
                SnmpValue name = await Task.Run(() => Snmp.GetAuto(ip, txtCommunity.Text.Trim(), VerIndex(), "1.3.6.1.2.1.1.5.0"));
                if (name.Ok) Log("SNMP sysName: " + name.Text);
                return;
            }
            EpsonStatus st = EpsonStatus.Parse(resp);
            _status = st;
            Log("Durum        : " + EpsonStatus.StateName(st.State));
            Log("Hata         : " + EpsonStatus.ErrorName(st.Error));
            Log("Seri No      : " + (st.Serial.Length > 0 ? st.Serial : "(yok)"));
            Log("Bakım kutusu : " + EpsonStatus.MaintName(st.MaintBox));
            foreach (int[] ink in st.Inks) Log("  Mürekkep renk#" + ink[0] + " : " + EpsonStatus.InkName(ink[1]));
        }

        // ---------------------------------------------------------- profil
        bool TryParseManual(out int rk, out string wks)
        {
            rk = 0; wks = "";
            string r = txtRkey.Text.Trim().Replace("0x", "").Replace("0X", "");
            string w = txtWkey.Text.Trim();
            if (r.Length == 0 || w.Length == 0) return false;
            try { rk = int.Parse(r, NumberStyles.HexNumber, CultureInfo.InvariantCulture); } catch { return false; }
            wks = w;
            return true;
        }

        async Task<bool> EnsureProfileAsync(EpsonCtrl ctrl)
        {
            if (_profile != null) return true;
            int rk; string wks;
            if (TryParseManual(out rk, out wks))
            {
                _profile = new Profile("Manuel", rk, wks, new int[] { 48, 49, 47 }, 63.46,
                    new int[] { 50, 51, 47 }, 34.16,
                    new int[] { 48, 0, 49, 0, 47, 0, 52, 0, 53, 0, 54, 94, 50, 0, 51, 0, 55, 94, 28, 0 });
                Log("Manuel profil: rkey=0x" + rk.ToString("X4") + " wkey=" + wks);
                return true;
            }
            Log("Profil algılanıyor...");
            foreach (Profile p in Profiles)
            {
                byte[] r = await Task.Run(() => ctrl.ReadEeprom(p.Rkey, p.MainOids[0]));
                EepromVal ev = EepromParser.Parse(r, p.MainOids[0]);
                if (ev.Ok)
                {
                    _profile = p;
                    txtRkey.Text = p.Rkey.ToString("X4");
                    if (p.Name.StartsWith("L5190", StringComparison.OrdinalIgnoreCase))
                    {
                        txtWkey.Clear();
                        Log("Profil bulundu: " + p.Name + " (rkey=0x" + p.Rkey.ToString("X4") + ")");
                        Log("wkey: doğrulanmamış. Kaynak profildeki aday anahtar güvenilir kabul edilmiyor; EEPROM yazma/sıfırlama kilitli.");
                    }
                    else
                    {
                        Log("Profil bulundu: " + p.Name + " (rkey=0x" + p.Rkey.ToString("X4") + ")");
                    }
                    return true;
                }
            }
            Log("Uygun profil bulunamadı (SNMP kontrol kanalı kapalı veya model listede yok).");
            return false;
        }

        async Task DetectProfileAsync()
        {
            _profile = null;
            EpsonCtrl ctrl = MakeCtrl();
            await EnsureProfileAsync(ctrl);
        }

        // ---------------------------------------------------------- atık sayaç
        async Task ReadWasteAsync()
        {
            EpsonCtrl ctrl = MakeCtrl();
            if (!await EnsureProfileAsync(ctrl)) return;
            Profile p = _profile;
            var vals = new Dictionary<int, int>();
            foreach (int a in SortedKeys(p.ResetMap))
            {
                byte[] r = await Task.Run(() => ctrl.ReadEeprom(p.Rkey, a));
                EepromVal ev = EepromParser.Parse(r, a);
                if (!ev.Ok) { Log("  0x" + a.ToString("X2") + " okunamadı"); continue; }
                vals[a] = ev.Value;
            }
            if (vals.Count == 0) { Log("Hiçbir hücre okunamadı."); return; }
            if (vals.ContainsKey(p.MainOids[0]) && vals.ContainsKey(p.MainOids[1]))
            {
                int raw = vals[p.MainOids[0]] | (vals[p.MainOids[1]] << 8);
                Log("Ana atık sayacı: " + raw + " ham" + (p.MainDivider > 0 ? "  (~" + Math.Round(raw / p.MainDivider, 1) + "%)" : ""));
            }
            if (p.BorderlessOids != null && vals.ContainsKey(p.BorderlessOids[0]) && vals.ContainsKey(p.BorderlessOids[1]))
            {
                int braw = vals[p.BorderlessOids[0]] | (vals[p.BorderlessOids[1]] << 8);
                Log("Kenarlıksız ped sayacı: " + braw + " ham" + (p.BorderlessDivider > 0 ? "  (~" + Math.Round(braw / p.BorderlessDivider, 1) + "%)" : ""));
            }
            foreach (var kv in vals) Log("  0x" + kv.Key.ToString("X2") + " = " + kv.Value);
        }

        async Task ResetWasteAsync()
        {
            EpsonCtrl ctrl = MakeCtrl();
            if (!await EnsureProfileAsync(ctrl)) return;
            Profile p = _profile;
            if (p.Name.StartsWith("L5190", StringComparison.OrdinalIgnoreCase))
            {
                Log("GÜVENLİK ENGELİ: L5190 için rkey=0x0797 ile EEPROM okuma kullanılabilir; wkey doğrulanmadı. Sayaç sıfırlama/yazma başlatılmadı.");
                Log("Maribaya değeri yalnızca eski kaynakta bulunan adaydır; gerçek L5190 firmware yazma anahtarı olduğu kanıtlanmamıştır.");
                return;
            }
            List<int> addresses = SortedKeys(p.ResetMap);
            var snapshot = new Dictionary<int, int>();

            foreach (int address in addresses)
            {
                EepromVal current = EepromParser.Parse(
                    await Task.Run(() => ctrl.ReadEeprom(p.Rkey, address)), address);
                if (!current.Ok)
                {
                    Log("Ön kontrol başarısız: 0x" + address.ToString("X2") +
                        " okunamadı. Hiçbir EEPROM yazımı yapılmadı.");
                    return;
                }
                snapshot[address] = current.Value;
            }

            string summary = string.Join(Environment.NewLine,
                snapshot.OrderBy(kv => kv.Key).Select(kv =>
                    "0x" + kv.Key.ToString("X2") + " = " + kv.Value));
            string warning = "EEPROM sayaç hücreleri sıfırlanacak. Profil: " + p.Name +
                " (rkey=0x" + p.Rkey.ToString("X4") + ").\n\n" +
                "DİKKAT: L5190 profili ilişkili modellerden türetilmiş varsayımdır; bu firmware için kesin doğrulanmış değildir.\n" +
                "Sayaç sıfırlamak fiziksel atık mürekkep pedini temizlemez/değiştirmez. Ped bakımı yapılmadıysa devam etmeyin.\n\n" +
                "Mevcut EEPROM değerleri yedeklendi:\n" + summary + "\n\nDevam edilsin mi?";
            if (MessageBox.Show(this, warning, "Yıkıcı EEPROM işlemi",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                Log("Sayaç sıfırlama kullanıcı tarafından iptal edildi.");
                return;
            }

            var attempted = new List<int>();
            foreach (int address in addresses)
            {
                int target = p.ResetMap[address];
                attempted.Add(address);
                byte[] writeResponse = await Task.Run(() =>
                    ctrl.WriteEeprom(p.Rkey, p.Wkey, address, target));
                EepromVal check = EepromParser.Parse(
                    await Task.Run(() => ctrl.ReadEeprom(p.Rkey, address)), address);
                if (check.Ok && check.Value == target)
                {
                    Log("0x" + address.ToString("X2") + " yazıldı ve geri okumayla doğrulandı.");
                    continue;
                }

                Log("0x" + address.ToString("X2") + " doğrulanamadı. Yazma yanıtı (ACK olabilir): " + DecodeText(writeResponse));
                Log(check.Ok
                    ? "EEPROM geri okuma: 0x" + check.Value.ToString("X2") + " (beklenen 0x" + target.ToString("X2") + ")."
                    : "EEPROM geri okuma parse edilemedi; yazma başarılı sayılmadı.");
                Log("Kısmi yazım algılandı; denenmiş hücreler önceki değerlerine döndürülüyor.");
                int rollbackOk = 0, rollbackFail = 0;
                foreach (int rollbackAddress in attempted.AsEnumerable().Reverse())
                {
                    int oldValue = snapshot[rollbackAddress];
                    await Task.Run(() => ctrl.WriteEeprom(p.Rkey, p.Wkey, rollbackAddress, oldValue));
                    EepromVal rollbackCheck = EepromParser.Parse(
                        await Task.Run(() => ctrl.ReadEeprom(p.Rkey, rollbackAddress)), rollbackAddress);
                    if (rollbackCheck.Ok && rollbackCheck.Value == oldValue) rollbackOk++;
                    else rollbackFail++;
                }
                Log("Geri alma: " + rollbackOk + " başarılı, " + rollbackFail +
                    " doğrulanamadı. Servis kontrolü gerekebilir.");
                _profile = null;
                return;
            }

            Log("Sayaç sıfırlama doğrulandı: " + addresses.Count + "/" + addresses.Count + " hücre.");
            Log("Not: Fiziksel ped bakımı yapılmış olmalı. Yazıcıyı kapatıp 10 sn sonra açın.");
            _profile = null;
        }

        async Task TempResetAsync()
        {
            EpsonCtrl ctrl = MakeCtrl();
            string serial = _status != null ? _status.Serial : "";
            if (serial.Length == 0)
            {
                EpsonStatus st = EpsonStatus.Parse(await Task.Run(() => ctrl.Status()));
                serial = st.Serial; _status = st;
            }
            if (serial.Length == 0) { Log("Seri numarası okunamadı; geçici sıfırlama yapılamaz."); return; }
            byte[] resp = await Task.Run(() => ctrl.TempReset(serial));
            Log("Geçici sıfırlama (rw) yanıtı: " + DecodeText(resp));
        }

        // ---------------------------------------------------------- kafa temizleme
        async Task CleanAsync(byte level, string label)
        {
            EpsonCtrl ctrl = MakeCtrl();
            if (!await EnsureProfileAsync(ctrl)) return;
            if (level != 0)
            {
                if (MessageBox.Show(this,
                    "Power Clean (hard clean) çok mürekkep harcar ve atık pedi hızla doldurur.\n" +
                    "Normal temizlik yetmediyse kullanın. Devam edilsin mi?",
                    "Onay", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            byte[] resp = await Task.Run(() => ctrl.Clean(_profile.Rkey, level));
            Log(label + " komutu gönderildi (action 0x84, level " + level + "). Yanıt: " + DecodeText(resp));
            Log("Temizlik izleniyor...");
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(3000);
                byte[] s = await Task.Run(() => ctrl.Status());
                if (s == null) { Log("  (durum yanıtı yok)"); continue; }
                EpsonStatus st = EpsonStatus.Parse(s);
                Log("  durum: " + EpsonStatus.StateName(st.State));
                if (st.State == 4) { Log("Temizlik tamamlandı (Idle)."); break; }
            }
        }

        async Task RestartAsync()
        {
            EpsonCtrl ctrl = MakeCtrl();
            if (!await EnsureProfileAsync(ctrl)) return;
            byte[] resp = await Task.Run(() => ctrl.Restart(_profile.Rkey));
            Log("Yeniden başlatma komutu: " + DecodeText(resp));
        }

        // ---------------------------------------------------------- port / OID / WIC
        async Task ProbePortsAsync()
        {
            string ip = txtIp.Text.Trim();
            int[] ports = { 80, 161, 427, 515, 631, 3289, 9100 };
            Log("== Port taraması: " + ip + " ==");
            foreach (int p in ports)
            {
                bool open = await Task.Run(() => Snmp.TcpOpen(ip, p, 700));
                Log("TCP " + p.ToString().PadRight(5) + ": " + (open ? "AÇIK" : "kapalı"));
            }
        }

        async Task WalkOidsAsync()
        {
            string ip = txtIp.Text.Trim(); string comm = txtCommunity.Text.Trim(); int ver = VerIndex();
            Log("== OID taraması ==");
            string[] roots = { "1.3.6.1.4.1.1248.1.2.2.1.1.1.1", "1.3.6.1.2.1.43.11.1.1" };
            foreach (string root in roots)
            {
                Log("-- " + root);
                var rows = await Task.Run(() => Snmp.Walk(ip, comm, ver, root, 40));
                if (rows.Count == 0) { Log("   (yanıt yok)"); continue; }
                foreach (var kv in rows)
                {
                    string val = kv.Value.Raw != null ? DecodeText(kv.Value.Raw) : (kv.Value.Text ?? kv.Value.Int.ToString());
                    Log("   " + kv.Key + " = " + val);
                }
            }
        }

        string EnsureEwrRuntime()
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EpsonL5190Tool", "EWR-1.6.2");
            Directory.CreateDirectory(directory);

            ExtractEmbeddedResource("EpsonL5190Tool.EWR.ewr.exe", Path.Combine(directory, "ewr.exe"));
            ExtractEmbeddedResource("EpsonL5190Tool.EWR.database.json", Path.Combine(directory, "database.json"));
            ExtractEmbeddedResource("EpsonL5190Tool.EWR.LICENSE-EWR.txt", Path.Combine(directory, "LICENSE-EWR.txt"));
            return directory;
        }

        static void ExtractEmbeddedResource(string resourceName, string destination)
        {
            var assembly = typeof(MainForm).Assembly;
            using (Stream source = assembly.GetManifestResourceStream(resourceName))
            {
                if (source == null) throw new FileNotFoundException("Gömülü kaynak bulunamadı: " + resourceName);
                bool write = !File.Exists(destination) || new FileInfo(destination).Length != source.Length;
                if (!write) return;
                source.Position = 0;
                using (var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                    source.CopyTo(target);
            }
        }

        void LaunchEwr(bool reset)
        {
            string ip = txtIp.Text.Trim();
            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed))
            {
                MessageBox.Show("Önce geçerli yazıcı IP adresini gir.", "EWR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string ewrDirectory;
            string exe;
            try
            {
                ewrDirectory = EnsureEwrRuntime();
                exe = Path.Combine(ewrDirectory, "ewr.exe");
            }
            catch (Exception ex)
            {
                MessageBox.Show("EWR bileşenleri çıkarılamadı: " + ex.Message, "EWR", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Log("EWR hazırlama hatası: " + ex.Message);
                return;
            }

            if (reset)
            {
                DialogResult answer = MessageBox.Show(
                    "EWR, Epson L5190 atık ped sayaçlarını sıfırlamayı deneyecek. Fiziksel atık pedlerinin temizlendiğini/değiştirildiğini doğruladın mı?\r\n\r\nEWR önce mevcut değerleri okuyup yedek alır ve yazma sonrası geri okuma yapar. Ağ üzerinden yazma firmware tarafından engellenirse işlem durur; USB gerekebilir.\r\n\r\nDevam edilsin mi?",
                    "EWR — Atık Sayaç Sıfırlama Uyarısı",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) return;
            }

            string args = reset
                ? "--model L5190 --ip " + ip + " --no-update"
                : "--status --model L5190 --ip " + ip + " --no-update";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = ewrDirectory,
                    UseShellExecute = true
                };
                Process.Start(psi);
                Log(reset
                    ? "EWR 1.6.2 atık sıfırlama oturumu başlatıldı. EWR konsolundaki model/status kontrolünü ve son onayı dikkatle tamamla."
                    : "EWR 1.6.2 salt-okunur durum oturumu başlatıldı.");
            }
            catch (Exception ex)
            {
                Log("EWR başlatma hatası: " + ex.Message);
                MessageBox.Show(ex.Message, "EWR başlatma hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void LaunchWic()
        {
            string[] paths = {
                @"C:\Program Files (x86)\WIC Reset Utility\WicReset.exe",
                @"C:\Program Files\WIC Reset Utility\WicReset.exe",
                @"C:\Program Files (x86)\WIC\WicReset.exe",
                @"C:\Program Files\WIC\WicReset.exe"
            };
            foreach (string p in paths)
            {
                if (File.Exists(p)) { try { Process.Start(p); Log("WIC Reset başlatıldı: " + p); return; } catch (Exception ex) { Log("Başlatılamadı: " + ex.Message); } }
            }
            Log("WIC Reset Utility kurulu değil. İndirme sayfası açılıyor: https://wic.support/");
            try { Process.Start("https://wic.support/"); } catch { }
        }
    }

    // ------------------------------------------------------------------ EPSON-CTRL
    public class EepromVal { public bool Ok; public int Addr; public int Value; public string Text; }

    public static class EepromParser
    {
        public static EepromVal Parse(byte[] resp, int expectAddr)
        {
            var r = new EepromVal();
            if (resp == null) return r;
            string s = Encoding.GetEncoding("ISO-8859-1").GetString(resp);
            r.Text = s;
            int i = s.IndexOf("EE:");
            if (i < 0 || i + 9 > s.Length) return r;
            string hex = s.Substring(i + 3, 6);
            int addr, val;
            if (!int.TryParse(hex.Substring(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out addr)) return r;
            if (!int.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val)) return r;
            r.Addr = addr; r.Value = val;
            r.Ok = (addr == expectAddr);
            return r;
        }
    }

    public class EpsonCtrl
    {
        public const string OID_CTRL = "1.3.6.1.4.1.1248.1.2.2.44.1.1.2.1";
        public string Ip; public string Community; public int Version;

        public EpsonCtrl(string ip, string community, int version) { Ip = ip; Community = community; Version = version; }

        public byte[] Send(byte[] frame)
        {
            string oid = OID_CTRL;
            for (int i = 0; i < frame.Length; i++) oid += "." + frame[i].ToString();
            SnmpValue v = Snmp.GetAuto(Ip, Community, Version, oid);
            if (!v.Ok) return null;
            if (v.Raw != null) return v.Raw;
            return v.Text != null ? Encoding.GetEncoding("ISO-8859-1").GetBytes(v.Text) : null;
        }

        public static byte[] Frame(string cmd, byte[] payload)
        {
            byte[] c = Encoding.ASCII.GetBytes(cmd);
            byte[] r = new byte[c.Length + 2 + payload.Length];
            Array.Copy(c, 0, r, 0, c.Length);
            r[c.Length] = (byte)(payload.Length & 0xFF);
            r[c.Length + 1] = (byte)((payload.Length >> 8) & 0xFF);
            Array.Copy(payload, 0, r, c.Length + 2, payload.Length);
            return r;
        }

        public static byte[] Factory(int rkey, byte action, byte[] extra)
        {
            int n = extra == null ? 0 : extra.Length;
            byte[] payload = new byte[5 + n];
            payload[0] = (byte)(rkey & 0xFF);
            payload[1] = (byte)((rkey >> 8) & 0xFF);
            payload[2] = action;
            payload[3] = (byte)(action ^ 0xFF);
            payload[4] = (byte)(((action >> 1) & 0x7F) | ((action << 7) & 0x80));
            if (n > 0) Array.Copy(extra, 0, payload, 5, n);
            return Frame("||", payload);
        }

        public byte[] Status() { return Send(Frame("st", new byte[] { 1 })); }

        public byte[] ReadEeprom(int rkey, int addr)
        {
            return Send(Factory(rkey, 0x41, new byte[] { (byte)(addr & 0xFF), (byte)((addr >> 8) & 0xFF) }));
        }

        public byte[] WriteEeprom(int rkey, string wkey, int addr, int val)
        {
            byte[] w = Encoding.GetEncoding("ISO-8859-1").GetBytes(wkey.PadRight(8, '\0').Substring(0, 8));
            byte[] extra = new byte[3 + w.Length];
            extra[0] = (byte)(addr & 0xFF);
            extra[1] = (byte)((addr >> 8) & 0xFF);
            extra[2] = (byte)(val & 0xFF);
            Array.Copy(w, 0, extra, 3, w.Length);
            return Send(Factory(rkey, 0x42, extra));
        }

        public byte[] Clean(int rkey, byte level) { return Send(Factory(rkey, 0x84, new byte[] { level })); }
        public byte[] Restart(int rkey) { return Send(Factory(rkey, 0x21, new byte[0])); }

        public byte[] TempReset(string serial)
        {
            byte[] sha;
            using (var h = SHA1.Create()) sha = h.ComputeHash(Encoding.ASCII.GetBytes(serial));
            byte[] payload = new byte[1 + sha.Length];
            payload[0] = 0;
            Array.Copy(sha, 0, payload, 1, sha.Length);
            return Send(Frame("rw", payload));
        }
    }

    // ------------------------------------------------------------------ DURUM AYRIŞTIRICI
    public class EpsonStatus
    {
        public int State = -1;
        public int Error = -1;
        public string Serial = "";
        public int MaintBox = -1;
        public List<int[]> Inks = new List<int[]>();

        public static EpsonStatus Parse(byte[] resp)
        {
            var st = new EpsonStatus();
            if (resp == null) return st;
            string s = Encoding.GetEncoding("ISO-8859-1").GetString(resp);
            int idx = s.IndexOf("@BDC ST2");
            if (idx < 0) return st;
            int start = idx + 9;
            if (start + 2 > resp.Length) return st;
            int len = resp[start] | (resp[start + 1] << 8);
            int i = start + 2;
            int end = Math.Min(resp.Length, start + 2 + len);
            while (i + 2 <= end)
            {
                int header = resp[i++];
                int plen = resp[i++];
                if (i + plen > end) plen = end - i;
                byte[] data = new byte[plen];
                Array.Copy(resp, i, data, 0, plen);
                i += plen;
                switch (header)
                {
                    case 0x01: if (plen > 0) st.State = data[0]; break;
                    case 0x02: if (plen > 0) st.Error = data[0]; break;
                    case 0x0D: if (plen > 0) st.MaintBox = data[0]; break;
                    case 0x0F:
                        if (plen > 0)
                        {
                            int esz = data[0];
                            if (esz > 0)
                                for (int k = 1; k + esz <= plen; k += esz)
                                    st.Inks.Add(new int[] { data[k + 1], data[k + 2] });
                        }
                        break;
                    case 0x40: st.Serial = Encoding.ASCII.GetString(data).Trim('\0', ' '); break;
                }
            }
            return st;
        }

        public static string StateName(int s)
        {
            switch (s)
            {
                case 0x00: return "Hata";
                case 0x01: return "Kendi kendine baskı";
                case 0x02: return "Meşgul";
                case 0x03: return "Bekliyor";
                case 0x04: return "Hazır (Idle)";
                case 0x05: return "Duraklatıldı";
                case 0x06: return "Mürekkep kurutma";
                case 0x07: return "Temizlik yapıyor";
                case 0x08: return "Fabrika sevkiyatı";
                case 0x09: return "Motor kapalı";
                case 0x0A: return "Kapanıyor";
                case 0x0B: return "Kağıt bekleniyor";
                case 0x0C: return "Kağıt hazırlanıyor";
                default: return "Bilinmiyor (" + s + ")";
            }
        }

        public static string ErrorName(int e)
        {
            switch (e)
            {
                case -1: return "Yok";
                case 0x00: return "Kritik hata";
                case 0x01: return "Arayüz hatası";
                case 0x04: return "Kağıt sıkışması";
                case 0x05: return "Mürekkep bitti";
                case 0x06: return "Kağıt yok";
                case 0x0A: return "Kağıt boyutu uyuşmazlığı";
                case 0x0C: return "Kağıt yolu hatası";
                case 0x10: return "SERVİS GEREKLİ — Atık mürekkep pedi dolu (E-11)";
                case 0x12: return "Çift kağıt besleme";
                case 0x1A: return "Mürekkep kapağı açık";
                case 0x22: return "Bakım kutusu yok";
                case 0x25: return "Kapak açık";
                case 0x29: return "Tepsi yok";
                case 0x33: return "İlk mürekkep dolumu yapılmadı";
                default: return "Kod 0x" + e.ToString("X2");
            }
        }

        public static string MaintName(int m)
        {
            switch (m) { case 0: return "Dolu değil"; case 1: return "Az kaldı"; case 2: return "DOLU"; case -1: return "bilinmiyor"; default: return m.ToString(); }
        }

        public static string InkName(int lvl)
        {
            if (lvl == 110) return "kartuş yok";
            if (lvl == 105) return "bilinmiyor";
            if (lvl < 0 || lvl > 100) return "hata (" + lvl + ")";
            if (lvl == 0) return "BOŞ";
            return lvl + "%";
        }
    }

    // ------------------------------------------------------------------ SNMP
    public class SnmpValue
    {
        public bool Ok;
        public byte Tag;
        public byte[] Raw;
        public string Text;
        public long Int;
        public string Error;
    }

    public static class Snmp
    {
        static int _reqId = 1000;

        public static SnmpValue GetAuto(string ip, string community, int version, string oid)
        {
            SnmpValue v = Get(ip, community, version, oid);
            if (v.Ok) return v;
            return Get(ip, community, version == 0 ? 1 : 0, oid);
        }

        public static SnmpValue Get(string ip, string community, int version, string oid)
        {
            var res = new SnmpValue();
            try
            {
                byte[] req = BuildRequest(community, version, 0xA0, oid, Interlocked.Increment(ref _reqId));
                byte[] resp = UdpExchange(ip, 161, req, 1500);
                if (resp == null) { res.Error = "zaman aşımı"; return res; }
                List<KeyValuePair<string, SnmpValue>> list = Parse(resp);
                if (list.Count == 0) { res.Error = "boş yanıt"; return res; }
                return list[0].Value;
            }
            catch (Exception ex) { res.Error = ex.Message; return res; }
        }

        public static List<KeyValuePair<string, SnmpValue>> GetNext(string ip, string community, int version, string oid)
        {
            try
            {
                byte[] req = BuildRequest(community, version, 0xA1, oid, Interlocked.Increment(ref _reqId));
                byte[] resp = UdpExchange(ip, 161, req, 1500);
                if (resp == null) return new List<KeyValuePair<string, SnmpValue>>();
                return Parse(resp);
            }
            catch { return new List<KeyValuePair<string, SnmpValue>>(); }
        }

        public static List<KeyValuePair<string, SnmpValue>> Walk(string ip, string community, int version, string rootOid, int max)
        {
            var res = new List<KeyValuePair<string, SnmpValue>>();
            string cur = rootOid;
            for (int i = 0; i < max; i++)
            {
                var r = GetNext(ip, community, version, cur);
                if (r.Count == 0) break;
                var vb = r[0];
                if (!vb.Value.Ok) break;
                if (!vb.Key.StartsWith(rootOid + ".")) break;
                if (vb.Key == cur) break;
                res.Add(vb);
                cur = vb.Key;
            }
            return res;
        }

        public static bool TcpOpen(string ip, int port, int timeoutMs)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(ip, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        static async Task<bool> TcpOpenAsync(string host, int port, int timeoutMs)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    Task t = c.ConnectAsync(host, port);
                    Task w = Task.Delay(timeoutMs);
                    if (await Task.WhenAny(t, w) != t) return false;
                    return c.Connected;
                }
            }
            catch { return false; }
        }

        public static List<string> LocalIPs()
        {
            var ips = new List<string>();
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("192.0.2.1", 1);
                    ips.Add(((IPEndPoint)s.LocalEndPoint).Address.ToString());
                }
            }
            catch { }
            try
            {
                foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
                    string s2 = ip.ToString();
                    if (s2.StartsWith("127.") || s2.StartsWith("169.254.")) continue;
                    if (!ips.Contains(s2)) ips.Add(s2);
                }
            }
            catch { }
            return ips;
        }

        public static List<KeyValuePair<string, string>> BroadcastDiscover(string community, int version, int waitMs)
        {
            var found = new List<KeyValuePair<string, string>>();
            var targets = new List<IPAddress>();
            targets.Add(IPAddress.Broadcast);
            foreach (string ip in LocalIPs())
            {
                try
                {
                    string b = ip.Substring(0, ip.LastIndexOf('.') + 1) + "255";
                    IPAddress a = IPAddress.Parse(b);
                    if (!targets.Contains(a)) targets.Add(a);
                }
                catch { }
            }
            byte[] req = BuildRequest(community, version, 0xA0, "1.3.6.1.2.1.1.5.0", Interlocked.Increment(ref _reqId));
            using (var udp = new UdpClient())
            {
                udp.EnableBroadcast = true;
                udp.Client.ReceiveTimeout = 300;
                foreach (IPAddress a in targets) { try { udp.Send(req, req.Length, new IPEndPoint(a, 161)); } catch { } }
                DateTime end = DateTime.Now.AddMilliseconds(waitMs);
                while (DateTime.Now < end)
                {
                    try
                    {
                        var ep = new IPEndPoint(IPAddress.Any, 0);
                        byte[] resp = udp.Receive(ref ep);
                        string ip = ep.Address.ToString();
                        bool dup = false;
                        foreach (var f in found) if (f.Key == ip) dup = true;
                        if (dup) continue;
                        var list = Parse(resp);
                        string name = list.Count > 0 ? list[0].Value.Text : "";
                        found.Add(new KeyValuePair<string, string>(ip, name));
                    }
                    catch (SocketException) { }
                    catch { }
                }
            }
            return found;
        }

        public static async Task<List<KeyValuePair<string, string>>> ScanSubnetAsync(string community, int version)
        {
            var ips = LocalIPs();
            var candidates = new List<string>();
            foreach (var ip in ips)
            {
                int dot = ip.LastIndexOf('.');
                if (dot < 0) continue;
                string prefix = ip.Substring(0, dot + 1);
                for (int i = 1; i <= 254; i++)
                {
                    string h = prefix + i;
                    if (h != ip && !candidates.Contains(h)) candidates.Add(h);
                }
            }
            var open = new List<string>();
            using (var sem = new SemaphoreSlim(128))
            {
                var tasks = new List<Task>();
                foreach (var h in candidates)
                {
                    string host = h;
                    tasks.Add(Task.Run(async () =>
                    {
                        await sem.WaitAsync();
                        try
                        {
                            if (await TcpOpenAsync(host, 9100, 400) || await TcpOpenAsync(host, 515, 400) || await TcpOpenAsync(host, 631, 400))
                                lock (open) open.Add(host);
                        }
                        finally { sem.Release(); }
                    }));
                }
                await Task.WhenAll(tasks);
            }
            var res = new List<KeyValuePair<string, string>>();
            foreach (var h in open)
            {
                SnmpValue v = GetAuto(h, community, version, "1.3.6.1.2.1.1.5.0");
                res.Add(new KeyValuePair<string, string>(h, v.Ok ? v.Text : "?"));
            }
            return res;
        }

        static byte[] UdpExchange(string ip, int port, byte[] req, int timeoutMs)
        {
            try
            {
                using (var udp = new UdpClient())
                {
                    udp.Client.ReceiveTimeout = timeoutMs;
                    udp.Send(req, req.Length, ip, port);
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    return udp.Receive(ref ep);
                }
            }
            catch { return null; }
        }

        // ---------- BER / SNMP ----------
        static byte[] Len(int n)
        {
            if (n < 128) return new byte[] { (byte)n };
            var b = new List<byte>();
            while (n > 0) { b.Insert(0, (byte)(n & 0xFF)); n >>= 8; }
            b.Insert(0, (byte)(0x80 | b.Count));
            return b.ToArray();
        }

        static byte[] Tlv(byte tag, byte[] val)
        {
            byte[] l = Len(val.Length);
            byte[] r = new byte[1 + l.Length + val.Length];
            r[0] = tag;
            Array.Copy(l, 0, r, 1, l.Length);
            Array.Copy(val, 0, r, 1 + l.Length, val.Length);
            return r;
        }

        static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            foreach (var p in parts) total += p.Length;
            byte[] r = new byte[total];
            int o = 0;
            foreach (var p in parts) { Array.Copy(p, 0, r, o, p.Length); o += p.Length; }
            return r;
        }

        static byte[] EncInt(int v)
        {
            if (v == 0) return Tlv(0x02, new byte[] { 0 });
            var b = new List<byte>();
            int x = v;
            while (x != 0) { b.Insert(0, (byte)(x & 0xFF)); x >>= 8; }
            if ((b[0] & 0x80) != 0) b.Insert(0, 0);
            return Tlv(0x02, b.ToArray());
        }

        static byte[] EncOid(string oid)
        {
            string[] p = oid.Split('.');
            var r = new List<byte>();
            r.Add((byte)(40 * int.Parse(p[0]) + int.Parse(p[1])));
            for (int i = 2; i < p.Length; i++)
            {
                int v = int.Parse(p[i]);
                var t = new List<byte>();
                t.Add((byte)(v & 0x7F));
                v >>= 7;
                while (v > 0) { t.Insert(0, (byte)((v & 0x7F) | 0x80)); v >>= 7; }
                r.AddRange(t);
            }
            return Tlv(0x06, r.ToArray());
        }

        static byte[] BuildRequest(string community, int version, byte pduTag, string oid, int reqId)
        {
            byte[] varbind = Tlv(0x30, Concat(EncOid(oid), Tlv(0x05, new byte[0])));
            byte[] vbl = Tlv(0x30, varbind);
            byte[] pdu = Tlv(pduTag, Concat(EncInt(reqId), EncInt(0), EncInt(0), vbl));
            byte[] msg = Concat(EncInt(version), Tlv(0x04, Encoding.ASCII.GetBytes(community)), pdu);
            return Tlv(0x30, msg);
        }

        static void ReadTlv(byte[] d, ref int pos, out byte tag, out byte[] value)
        {
            if (d == null || pos < 0 || pos >= d.Length)
                throw new FormatException("BER: eksik tag.");
            tag = d[pos++];
            if (pos >= d.Length) throw new FormatException("BER: eksik length.");
            int first = d[pos++];
            int len;
            if ((first & 0x80) == 0) len = first;
            else
            {
                int count = first & 0x7F;
                if (count == 0 || count > 4 || count > d.Length - pos)
                    throw new FormatException("BER: geçersiz uzunluk alanı.");
                len = 0;
                for (int i = 0; i < count; i++)
                {
                    if (len > (int.MaxValue >> 8))
                        throw new FormatException("BER: uzunluk taşması.");
                    len = (len << 8) | d[pos++];
                }
            }
            if (len < 0 || len > d.Length - pos)
                throw new FormatException("BER: TLV veri sınırını aşıyor.");
            value = new byte[len];
            Buffer.BlockCopy(d, pos, value, 0, len);
            pos += len;
        }

        static string DecOid(byte[] b)
        {
            var sb = new StringBuilder();
            sb.Append(b[0] / 40).Append('.').Append(b[0] % 40);
            long v = 0;
            for (int i = 1; i < b.Length; i++)
            {
                v = (v << 7) | (uint)(b[i] & 0x7F);
                if ((b[i] & 0x80) == 0) { sb.Append('.').Append(v); v = 0; }
            }
            return sb.ToString();
        }

        static SnmpValue DecVal(byte tag, byte[] b)
        {
            var v = new SnmpValue { Tag = tag };
            switch (tag)
            {
                case 0x02:
                    { long x = (b.Length > 0 && (b[0] & 0x80) != 0) ? -1 : 0; foreach (byte c in b) x = (x << 8) | c; v.Int = x; v.Ok = true; break; }
                case 0x04:
                case 0x44:
                    v.Raw = b; v.Text = Encoding.GetEncoding("ISO-8859-1").GetString(b); v.Ok = true; break;
                case 0x05: case 0x80: case 0x81: case 0x82:
                    v.Ok = false; break;
                case 0x06: v.Text = DecOid(b); v.Ok = true; break;
                case 0x41: v.Text = b.Length == 4 ? new IPAddress(b).ToString() : BitConverter.ToString(b); v.Ok = true; break;
                case 0x42: case 0x43: case 0x46: case 0x47:
                    { ulong x = 0; foreach (byte c in b) x = (x << 8) | c; v.Int = (long)x; v.Ok = true; break; }
                default: v.Raw = b; v.Text = BitConverter.ToString(b); v.Ok = true; break;
            }
            return v;
        }

        static List<KeyValuePair<string, SnmpValue>> Parse(byte[] data)
        {
            var res = new List<KeyValuePair<string, SnmpValue>>();
            int pos = 0; byte t; byte[] body;
            ReadTlv(data, ref pos, out t, out body);
            int p = 0; byte[] tmp;
            ReadTlv(body, ref p, out t, out tmp);       // version
            ReadTlv(body, ref p, out t, out tmp);       // community
            ReadTlv(body, ref p, out t, out body);      // PDU
            int q = 0;
            ReadTlv(body, ref q, out t, out tmp);       // reqId
            ReadTlv(body, ref q, out t, out tmp);       // error-status
            ReadTlv(body, ref q, out t, out tmp);       // error-index
            byte[] vbl;
            ReadTlv(body, ref q, out t, out vbl);
            int v = 0;
            while (v < vbl.Length)
            {
                byte[] vb;
                ReadTlv(vbl, ref v, out t, out vb);
                int w = 0;
                byte[] oidB;
                ReadTlv(vb, ref w, out t, out oidB);
                byte tag; byte[] valB;
                ReadTlv(vb, ref w, out tag, out valB);
                res.Add(new KeyValuePair<string, SnmpValue>(DecOid(oidB), DecVal(tag, valB)));
            }
            return res;
        }
    }
}
