using System;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace GoldTicker
{
    internal enum GoldInstrument
    {
        Au9999 = 0,     // 上海黄金交易所 黄金9999 (元/克)
        AuTd = 1,       // 上海黄金交易所 黄金T+D (元/克)
        ShfeAu = 2,     // 上期所 沪金主连 (元/克)
        XauUsd = 3,     // 国际现货 伦敦金 (美元/盎司)
        XauCnyGram = 4, // 国际现货折算 人民币/克 (24h)
        ComexGc = 5     // COMEX 纽约黄金期货 (美元/盎司)
    }

    internal enum WidgetTheme
    {
        DarkFrost = 0,  // 深色磨砂
        BlackGold = 1,  // 黑金典雅
        LightClean = 2  // 浅色简约
    }

    internal sealed class AppConfig
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "GoldTicker";

        public int WindowX;
        public int WindowY;
        public bool HasSavedPosition;
        public GoldInstrument PrimaryInstrument;
        public bool CompactMode;
        public WidgetTheme Theme;
        public bool RedUpGreenDown;
        public byte Opacity;            // 128..255
        public int RefreshSeconds;      // 3, 5, 10, 30
        public bool AlwaysOnTop;
        public bool ClickThrough;
        public bool ShowTrendChart;    // 今日分时走势图窗口
        public double HoldGrams;       // 持有黄金克数，<=0 表示未设置

        public AppConfig()
        {
            WindowX = -1;
            WindowY = -1;
            HasSavedPosition = false;
            PrimaryInstrument = GoldInstrument.Au9999;
            CompactMode = false;
            Theme = WidgetTheme.DarkFrost;
            RedUpGreenDown = true;
            Opacity = 235; // ~92%
            RefreshSeconds = 5;
            AlwaysOnTop = true;
            ClickThrough = false;
            ShowTrendChart = true;
            HoldGrams = 0;
        }

        public static string GetConfigPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(appData))
            {
                appData = AppDomain.CurrentDomain.BaseDirectory;
            }
            return Path.Combine(Path.Combine(appData, "GoldTicker"), "config.ini");
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            string path = GetConfigPath();
            if (!File.Exists(path))
            {
                return cfg;
            }

            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                    {
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    int iv;
                    bool bv;
                    double dv;

                    if (key == "WindowX" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                    {
                        cfg.WindowX = iv;
                        cfg.HasSavedPosition = true;
                    }
                    else if (key == "WindowY" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                    {
                        cfg.WindowY = iv;
                        cfg.HasSavedPosition = true;
                    }
                    else if (key == "PrimaryInstrument" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                    {
                        if (iv >= 0 && iv <= 5) cfg.PrimaryInstrument = (GoldInstrument)iv;
                    }
                    else if (key == "CompactMode" && bool.TryParse(val, out bv))
                    {
                        cfg.CompactMode = bv;
                    }
                    else if (key == "Theme" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                    {
                        if (iv >= 0 && iv <= 2) cfg.Theme = (WidgetTheme)iv;
                    }
                    else if (key == "RedUpGreenDown" && bool.TryParse(val, out bv))
                    {
                        cfg.RedUpGreenDown = bv;
                    }
                    else if (key == "Opacity" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                    {
                        if (iv < 110) iv = 110;
                        if (iv > 255) iv = 255;
                        cfg.Opacity = (byte)iv;
                    }
                    else if (key == "RefreshSeconds" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                    {
                        if (iv == 3 || iv == 5 || iv == 10 || iv == 30) cfg.RefreshSeconds = iv;
                    }
                    else if (key == "AlwaysOnTop" && bool.TryParse(val, out bv))
                    {
                        cfg.AlwaysOnTop = bv;
                    }
                    else if (key == "ClickThrough" && bool.TryParse(val, out bv))
                    {
                        cfg.ClickThrough = bv;
                    }
                    else if (key == "ShowTrendChart" && bool.TryParse(val, out bv))
                    {
                        cfg.ShowTrendChart = bv;
                    }
                    else if (key == "HoldGrams" && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                    {
                        if (dv < 0) dv = 0;
                        cfg.HoldGrams = dv;
                    }
                }
            }
            catch
            {
            }

            return cfg;
        }

        public void Save()
        {
            try
            {
                string path = GetConfigPath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                StringBuilder sb = new StringBuilder(256);
                sb.AppendLine("# GoldTicker Configuration");
                if (HasSavedPosition)
                {
                    sb.Append("WindowX=").AppendLine(WindowX.ToString(CultureInfo.InvariantCulture));
                    sb.Append("WindowY=").AppendLine(WindowY.ToString(CultureInfo.InvariantCulture));
                }
                sb.Append("PrimaryInstrument=").AppendLine(((int)PrimaryInstrument).ToString(CultureInfo.InvariantCulture));
                sb.Append("CompactMode=").AppendLine(CompactMode ? "true" : "false");
                sb.Append("Theme=").AppendLine(((int)Theme).ToString(CultureInfo.InvariantCulture));
                sb.Append("RedUpGreenDown=").AppendLine(RedUpGreenDown ? "true" : "false");
                sb.Append("Opacity=").AppendLine(Opacity.ToString(CultureInfo.InvariantCulture));
                sb.Append("RefreshSeconds=").AppendLine(RefreshSeconds.ToString(CultureInfo.InvariantCulture));
                sb.Append("AlwaysOnTop=").AppendLine(AlwaysOnTop ? "true" : "false");
                sb.Append("ClickThrough=").AppendLine(ClickThrough ? "true" : "false");
                sb.Append("ShowTrendChart=").AppendLine(ShowTrendChart ? "true" : "false");
                sb.Append("HoldGrams=").AppendLine(HoldGrams.ToString("0.###", CultureInfo.InvariantCulture));

                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return false;
                    if (enable)
                    {
                        string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        if (string.IsNullOrEmpty(exePath)) return false;
                        key.SetValue(AutoStartValueName, "\"" + exePath + "\"");
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string GetInstrumentShortLabel(GoldInstrument inst)
        {
            switch (inst)
            {
                case GoldInstrument.Au9999: return "黄金9999";
                case GoldInstrument.AuTd: return "黄金T+D";
                case GoldInstrument.ShfeAu: return "沪金主连";
                case GoldInstrument.XauUsd: return "伦敦金";
                case GoldInstrument.XauCnyGram: return "国际折算";
                case GoldInstrument.ComexGc: return "COMEX金";
                default: return "黄金9999";
            }
        }

        public static string GetInstrumentUnit(GoldInstrument inst)
        {
            switch (inst)
            {
                case GoldInstrument.XauUsd:
                case GoldInstrument.ComexGc:
                    return "$/oz";
                default:
                    return "¥/g";
            }
        }

        public static string GetInstrumentCurrencyPrefix(GoldInstrument inst)
        {
            switch (inst)
            {
                case GoldInstrument.XauUsd:
                case GoldInstrument.ComexGc:
                    return "$";
                default:
                    return "¥";
            }
        }

        public static GoldInstrument GetSecondaryInstrument(GoldInstrument primary)
        {
            switch (primary)
            {
                case GoldInstrument.XauUsd:
                case GoldInstrument.ComexGc:
                    return GoldInstrument.Au9999;
                default:
                    return GoldInstrument.XauUsd;
            }
        }
    }
}
