using System;
using System.Collections.Generic;
using System.Globalization;

namespace GoldTicker
{
    /// <summary>单个分时数据点（分钟级）。</summary>
    internal sealed class TrendPoint
    {
        public int MinuteOfDay; // 0..1440（1440 表示 24:00 整点）
        public double Price;
    }

    /// <summary>某品种“今日（日历日 0 点 → 24 点）”的分时走势数据。</summary>
    internal sealed class IntradayTrend
    {
        public GoldInstrument Instrument;
        public List<TrendPoint> Points; // 按时间升序
        public double PrevClose;        // 昨收/昨结（基准线）
        public double High;
        public double Low;
        public string SourceName;
        public DateTime FetchedAt;
    }

    /// <summary>共享的数值格式化工具（悬浮窗与走势图窗口共用）。</summary>
    internal static class Fmt
    {
        public static string Price(GoldInstrument inst, double price)
        {
            string prefix = AppConfig.GetInstrumentCurrencyPrefix(inst);
            if (price >= 1000.0)
            {
                return prefix + price.ToString("N2", CultureInfo.InvariantCulture);
            }
            return prefix + price.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static string Percent(double pct)
        {
            if (pct > 0.0001) return "+" + pct.ToString("0.00", CultureInfo.InvariantCulture) + "%";
            if (pct < -0.0001) return pct.ToString("0.00", CultureInfo.InvariantCulture) + "%";
            return "0.00%";
        }

        public static string Change(double chg)
        {
            if (chg > 0.0001) return "+" + chg.ToString("0.00", CultureInfo.InvariantCulture);
            if (chg < -0.0001) return chg.ToString("0.00", CultureInfo.InvariantCulture);
            return "0.00";
        }

        /// <summary>坐标轴刻度价格：按量程自适应小数位数，保证窄栏放得下。</summary>
        public static string Axis(double v, double range)
        {
            if (range >= 100.0) return v.ToString("0", CultureInfo.InvariantCulture);
            if (range >= 10.0) return v.ToString("0.0", CultureInfo.InvariantCulture);
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
