using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GoldTicker
{
    internal enum DataHealth
    {
        Connecting = 0,
        Live = 1,
        Fallback = 2,
        Offline = 3
    }

    internal sealed class GoldQuote
    {
        public GoldInstrument Instrument;
        public double Price;
        public double Change;
        public double ChangePercent;
        public double High;
        public double Low;
        public double PrevClose;
        public int TickDirection; // +1 up, -1 down, 0 flat
        public bool IsValid;

        public GoldQuote Clone()
        {
            GoldQuote copy = new GoldQuote();
            copy.Instrument = Instrument;
            copy.Price = Price;
            copy.Change = Change;
            copy.ChangePercent = ChangePercent;
            copy.High = High;
            copy.Low = Low;
            copy.PrevClose = PrevClose;
            copy.TickDirection = TickDirection;
            copy.IsValid = IsValid;
            return copy;
        }
    }

    internal sealed class GoldSnapshot
    {
        public GoldQuote[] Quotes; // indexed by (int)GoldInstrument (0..5)
        public double UsdCnh;
        public string SourceName;
        public DataHealth Health;
        public DateTime UpdatedAt;
        public string LastError;

        public GoldSnapshot()
        {
            Quotes = new GoldQuote[6];
            for (int i = 0; i < Quotes.Length; i++)
            {
                GoldQuote q = new GoldQuote();
                q.Instrument = (GoldInstrument)i;
                Quotes[i] = q;
            }
            UsdCnh = 0;
            SourceName = "";
            Health = DataHealth.Connecting;
            UpdatedAt = DateTime.MinValue;
            LastError = "";
        }

        public GoldQuote GetQuote(GoldInstrument inst)
        {
            int idx = (int)inst;
            if (idx < 0 || idx >= Quotes.Length) idx = 0;
            return Quotes[idx];
        }
    }

    internal sealed class GoldDataService : IDisposable
    {
        private const double GramsPerTroyOunce = 31.1034768;
        private const int MaxResponseBytes = 65536;

        internal const string EastmoneyUrl =
            "https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&fields=f2,f3,f4,f12,f14,f15,f16,f17,f18&secids=118.AU9999,118.AUTD,113.aum,122.XAU,101.GC00Y,133.USDCNH";

        internal const string SinaUrl =
            "https://hq.sinajs.cn/list=hf_XAU,hf_GC,gds_AU9999,gds_AUTD,nf_AU0,fx_susdcnh";

        internal const string GoldApiUrl =
            "https://api.gold-api.com/price/XAU";

        // 分时走势（分钟级，ndays=1 = 最近一个交易日；按日历日过滤即得“今日 0 点 → 24 点”）
        // fields1 需保留全集才能返回 preClose/prePrice（昨收基准线）
        internal const string EastmoneyTrendUrlFormat =
            "https://push2his.eastmoney.com/api/qt/stock/trends2/get?secid={0}&fields1=f1,f2,f3,f4,f5,f6,f7,f8,f9,f10,f11,f12,f13&fields2=f51,f52,f53&iscr=0&ndays=1";

        private IntPtr _session;
        private IntPtr _sessionNoProxy; // 直连会话（分时接口代理链路抖动时的兜底）
        private bool _wsaInitialized;
        private GoldSnapshot _lastSnapshot;
        private bool _disposed;

        public GoldDataService()
        {
            _lastSnapshot = new GoldSnapshot();
            InitWinsock();
            InitWinHttpSession();
        }

        private void InitWinsock()
        {
            try
            {
                NativeMethods.WSAData wsaData;
                if (NativeMethods.WSAStartup(0x0202, out wsaData) == 0)
                {
                    _wsaInitialized = true;
                }
            }
            catch
            {
                _wsaInitialized = false;
            }
        }

        private void InitWinHttpSession()
        {
            _session = OpenSession(NativeMethods.WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY);
            if (_session == IntPtr.Zero)
            {
                _session = OpenSession(NativeMethods.WINHTTP_ACCESS_TYPE_DEFAULT_PROXY);
            }
            // 直连会话：绕过系统代理，用于分时接口兜底
            _sessionNoProxy = OpenSession(NativeMethods.WINHTTP_ACCESS_TYPE_NO_PROXY);
        }

        private IntPtr OpenSession(uint accessType)
        {
            IntPtr session = NativeMethods.WinHttpOpen(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) GoldTicker/1.0",
                accessType,
                null,
                null,
                0);

            if (session != IntPtr.Zero)
            {
                NativeMethods.WinHttpSetTimeouts(session, 3000, 4000, 4000, 5000);

                uint protocols = NativeMethods.WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2 |
                                 NativeMethods.WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_3;
                if (!NativeMethods.WinHttpSetOption(
                    session,
                    NativeMethods.WINHTTP_OPTION_SECURE_PROTOCOLS,
                    ref protocols,
                    4))
                {
                    protocols = NativeMethods.WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2;
                    NativeMethods.WinHttpSetOption(
                        session,
                        NativeMethods.WINHTTP_OPTION_SECURE_PROTOCOLS,
                        ref protocols,
                        4);
                }
            }
            return session;
        }

        public GoldSnapshot FetchLatest()
        {
            GoldSnapshot result = FetchEastmoney();
            if (result != null)
            {
                return CommitSnapshot(result);
            }

            result = FetchSina();
            if (result != null)
            {
                return CommitSnapshot(result);
            }

            result = FetchGoldApi();
            if (result != null)
            {
                return CommitSnapshot(result);
            }

            GoldSnapshot offline = ClonePreviousQuotes();
            offline.Health = DataHealth.Offline;
            offline.SourceName = _lastSnapshot != null ? _lastSnapshot.SourceName : "";
            offline.UpdatedAt = _lastSnapshot != null ? _lastSnapshot.UpdatedAt : DateTime.MinValue;
            offline.LastError = "网络异常，正在重试...";
            return offline;
        }

        public GoldSnapshot FetchEastmoney()
        {
            string err;
            string body = HttpGetText(EastmoneyUrl, null, out err);
            if (string.IsNullOrEmpty(body))
            {
                return null;
            }
            return ParseEastmoney(body);
        }

        public GoldSnapshot FetchSina()
        {
            string err;
            string body = HttpGetText(SinaUrl, "Referer: https://finance.sina.com.cn/\r\n", out err);
            if (string.IsNullOrEmpty(body))
            {
                return null;
            }
            return ParseSina(body);
        }

        public GoldSnapshot FetchGoldApi()
        {
            string err;
            string body = HttpGetText(GoldApiUrl, null, out err);
            if (string.IsNullOrEmpty(body))
            {
                return null;
            }
            return ParseGoldApi(body);
        }

        /// <summary>最近一次成功快照中的美元离岸汇率（供“国际折算”品种换算分时用）。</summary>
        public double LatestUsdCnh
        {
            get
            {
                GoldSnapshot s = _lastSnapshot;
                return s != null ? s.UsdCnh : 0;
            }
        }

        /// <summary>
        /// 抓取指定品种的今日分时走势（东方财富 trends2 接口，分钟级）。
        /// “国际折算”品种取 XAU 分时并按最新汇率折算为人民币/克。
        /// </summary>
        public IntradayTrend FetchIntradayTrend(GoldInstrument inst, out string error)
        {
            error = null;
            string url = string.Format(
                CultureInfo.InvariantCulture,
                EastmoneyTrendUrlFormat,
                GetEastmoneySecid(inst));

            // 分时接口偶发链路重置（尤其系统代理场景），依次尝试：代理 → 直连 → 代理
            string body = null;
            IntPtr[] sessions = new IntPtr[] { _session, _sessionNoProxy, _session };
            for (int attempt = 0; attempt < sessions.Length; attempt++)
            {
                IntPtr session = sessions[attempt];
                if (session == IntPtr.Zero) continue;
                body = HttpGetTextOnSession(session, url, null, out error);
                if (!string.IsNullOrEmpty(body)) break;
            }
            if (string.IsNullOrEmpty(body))
            {
                if (string.IsNullOrEmpty(error)) error = "分时接口返回为空";
                return null;
            }

            double fx = 0;
            if (inst == GoldInstrument.XauCnyGram)
            {
                fx = LatestUsdCnh;
                if (fx <= 0)
                {
                    error = "美元汇率未就绪，无法折算";
                    return null;
                }
            }

            IntradayTrend trend = ParseTrendResponse(body, inst, fx);
            if (trend == null)
            {
                error = "分时数据解析失败";
            }
            return trend;
        }

        private static string GetEastmoneySecid(GoldInstrument inst)
        {
            switch (inst)
            {
                case GoldInstrument.Au9999: return "118.AU9999";
                case GoldInstrument.AuTd: return "118.AUTD";
                case GoldInstrument.ShfeAu: return "113.aum";
                case GoldInstrument.XauUsd: return "122.XAU";
                case GoldInstrument.ComexGc: return "101.GC00Y";
                case GoldInstrument.XauCnyGram: return "122.XAU"; // 本地折算
                default: return "118.AU9999";
            }
        }

        private IntradayTrend ParseTrendResponse(string json, GoldInstrument inst, double fxToRmb)
        {
            int dataIdx = json.IndexOf("\"data\":", StringComparison.Ordinal);
            if (dataIdx < 0) return null;
            string dataSection = json.Substring(dataIdx);

            double prevClose;
            if (!ExtractJsonDouble(dataSection, "preClose", out prevClose) || prevClose <= 0)
            {
                if (!ExtractJsonDouble(dataSection, "prePrice", out prevClose) || prevClose <= 0)
                {
                    prevClose = 0;
                }
            }

            int trendsIdx = dataSection.IndexOf("\"trends\":[", StringComparison.Ordinal);
            if (trendsIdx < 0) return null;

            // 只保留日历日 = 今天的点（夜盘 20:00 后属于次一交易日，由明日展示）
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            List<TrendPoint> points = new List<TrendPoint>(1024);
            double minPrice = double.MaxValue;
            double maxPrice = double.MinValue;

            int pos = trendsIdx + "\"trends\":[".Length;
            while (pos < dataSection.Length)
            {
                int q1 = dataSection.IndexOf('"', pos);
                if (q1 < 0) break;
                int q2 = dataSection.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                string entry = dataSection.Substring(q1 + 1, q2 - q1 - 1);
                pos = q2 + 1;

                // 格式: "yyyy-MM-dd HH:mm,open,price[,high,low,...]"（fields2=f51,f52,f53）
                if (entry.Length < 17 || !entry.StartsWith(today, StringComparison.Ordinal)) continue;
                int sp = entry.IndexOf(' ');
                int c1 = entry.IndexOf(',', sp);
                if (sp <= 0 || c1 <= sp) continue;
                int c2 = entry.IndexOf(',', c1 + 1);
                string priceTok = c2 > c1 ? entry.Substring(c1 + 1, c2 - c1 - 1) : entry.Substring(c1 + 1);

                double price;
                if (!double.TryParse(priceTok, NumberStyles.Float, CultureInfo.InvariantCulture, out price) || price <= 0)
                {
                    continue;
                }

                string hm = entry.Substring(sp + 1, c1 - sp - 1); // HH:mm
                int colon = hm.IndexOf(':');
                int hh;
                int mm;
                if (colon <= 0 ||
                    !int.TryParse(hm.Substring(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out hh) ||
                    !int.TryParse(hm.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out mm))
                {
                    continue;
                }

                if (fxToRmb > 0)
                {
                    price = Math.Round(price * fxToRmb / GramsPerTroyOunce, 2);
                }

                TrendPoint p = new TrendPoint();
                p.MinuteOfDay = hh * 60 + mm;
                p.Price = price;
                points.Add(p);

                if (price < minPrice) minPrice = price;
                if (price > maxPrice) maxPrice = price;
            }

            if (points.Count == 0 && prevClose <= 0) return null;

            IntradayTrend t = new IntradayTrend();
            t.Instrument = inst;
            t.Points = points;
            t.PrevClose = (fxToRmb > 0 && prevClose > 0)
                ? Math.Round(prevClose * fxToRmb / GramsPerTroyOunce, 2)
                : prevClose;
            t.High = points.Count > 0 ? maxPrice : 0;
            t.Low = points.Count > 0 ? minPrice : 0;
            t.SourceName = fxToRmb > 0 ? "东方财富·折算" : "东方财富";
            t.FetchedAt = DateTime.Now;
            return t;
        }

        private GoldSnapshot CommitSnapshot(GoldSnapshot next)
        {
            GoldSnapshot prev = _lastSnapshot;
            if (prev != null && next.UsdCnh <= 0 && prev.UsdCnh > 0)
            {
                next.UsdCnh = prev.UsdCnh;
            }

            EnsureConvertedRmbQuote(next);

            if (prev != null)
            {
                for (int i = 0; i < next.Quotes.Length; i++)
                {
                    GoldQuote nq = next.Quotes[i];
                    GoldQuote pq = prev.Quotes[i];
                    if (!nq.IsValid && pq.IsValid)
                    {
                        next.Quotes[i] = pq.Clone();
                        next.Quotes[i].TickDirection = 0;
                    }
                    else if (nq.IsValid && pq.IsValid)
                    {
                        if (nq.Price > pq.Price + 0.0001) nq.TickDirection = 1;
                        else if (nq.Price < pq.Price - 0.0001) nq.TickDirection = -1;
                        else nq.TickDirection = 0;
                    }
                }
            }

            _lastSnapshot = next;
            return next;
        }

        private GoldSnapshot ClonePreviousQuotes()
        {
            GoldSnapshot copy = new GoldSnapshot();
            if (_lastSnapshot != null)
            {
                for (int i = 0; i < copy.Quotes.Length; i++)
                {
                    copy.Quotes[i] = _lastSnapshot.Quotes[i].Clone();
                    copy.Quotes[i].TickDirection = 0;
                }
                copy.UsdCnh = _lastSnapshot.UsdCnh;
            }
            return copy;
        }

        private static void EnsureConvertedRmbQuote(GoldSnapshot snap)
        {
            GoldQuote xau = snap.GetQuote(GoldInstrument.XauUsd);
            if (!xau.IsValid || snap.UsdCnh <= 0)
            {
                return;
            }

            GoldQuote conv = snap.GetQuote(GoldInstrument.XauCnyGram);
            double price = xau.Price * snap.UsdCnh / GramsPerTroyOunce;
            conv.Price = Math.Round(price, 2);
            conv.IsValid = conv.Price > 0;

            if (xau.PrevClose > 0)
            {
                double prevRmb = xau.PrevClose * snap.UsdCnh / GramsPerTroyOunce;
                conv.PrevClose = Math.Round(prevRmb, 2);
                conv.Change = Math.Round(conv.Price - conv.PrevClose, 2);
                conv.ChangePercent = prevRmb > 0 ? Math.Round((conv.Price - conv.PrevClose) / prevRmb * 100.0, 2) : 0;
            }
            else
            {
                conv.ChangePercent = xau.ChangePercent;
                conv.Change = Math.Round(conv.Price * (xau.ChangePercent / 100.0), 2);
            }

            if (xau.High > 0) conv.High = Math.Round(xau.High * snap.UsdCnh / GramsPerTroyOunce, 2);
            if (xau.Low > 0) conv.Low = Math.Round(xau.Low * snap.UsdCnh / GramsPerTroyOunce, 2);
        }

        // Strict URL validation: allow http/https only; resolve host and reject localhost, loopback, private, and reserved IPs.
        internal bool ValidatePublicHttpUrl(
            string url,
            out bool isHttps,
            out string host,
            out ushort port,
            out string pathAndQuery,
            out string error)
        {
            isHttps = false;
            host = null;
            port = 0;
            pathAndQuery = "/";
            error = null;

            if (string.IsNullOrEmpty(url))
            {
                error = "Empty URL";
                return false;
            }

            for (int i = 0; i < url.Length; i++)
            {
                char c = url[i];
                if (c <= 0x20 || c == 0x7F)
                {
                    error = "Invalid control or whitespace character in URL";
                    return false;
                }
            }

            int schemeSep = url.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep <= 0)
            {
                error = "Missing URL scheme";
                return false;
            }

            string scheme = url.Substring(0, schemeSep).ToLowerInvariant();
            if (scheme == "https")
            {
                isHttps = true;
                port = 443;
            }
            else if (scheme == "http")
            {
                isHttps = false;
                port = 80;
            }
            else
            {
                error = "Blocked non-HTTP scheme: " + scheme;
                return false;
            }

            int authorityStart = schemeSep + 3;
            int pathStart = url.IndexOfAny(new char[] { '/', '?', '#' }, authorityStart);
            string authority;
            if (pathStart < 0)
            {
                authority = url.Substring(authorityStart);
                pathAndQuery = "/";
            }
            else
            {
                authority = url.Substring(authorityStart, pathStart - authorityStart);
                int frag = url.IndexOf('#', pathStart);
                pathAndQuery = frag >= 0 ? url.Substring(pathStart, frag - pathStart) : url.Substring(pathStart);
                if (pathAndQuery.Length == 0 || pathAndQuery[0] != '/')
                {
                    pathAndQuery = "/" + pathAndQuery;
                }
            }

            if (string.IsNullOrEmpty(authority) || authority.IndexOf('@') >= 0)
            {
                error = "Invalid authority or userinfo disallowed";
                return false;
            }

            if (authority[0] == '[')
            {
                int closeBracket = authority.IndexOf(']');
                if (closeBracket <= 1)
                {
                    error = "Malformed IPv6 host";
                    return false;
                }
                host = authority.Substring(1, closeBracket - 1);
                if (closeBracket + 1 < authority.Length)
                {
                    if (authority[closeBracket + 1] != ':')
                    {
                        error = "Malformed IPv6 port";
                        return false;
                    }
                    ushort parsedPort;
                    if (!ushort.TryParse(authority.Substring(closeBracket + 2), NumberStyles.None, CultureInfo.InvariantCulture, out parsedPort) || parsedPort == 0)
                    {
                        error = "Invalid port";
                        return false;
                    }
                    port = parsedPort;
                }
            }
            else
            {
                int colon = authority.LastIndexOf(':');
                if (colon >= 0)
                {
                    host = authority.Substring(0, colon);
                    ushort parsedPort;
                    if (!ushort.TryParse(authority.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out parsedPort) || parsedPort == 0)
                    {
                        error = "Invalid port";
                        return false;
                    }
                    port = parsedPort;
                }
                else
                {
                    host = authority;
                }
            }

            host = host.TrimEnd('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(host))
            {
                error = "Empty host";
                return false;
            }

            if (IsForbiddenHostName(host))
            {
                error = "Blocked local or reserved hostname: " + host;
                return false;
            }

            if (!ResolveAndVerifyPublicHost(host, out error))
            {
                return false;
            }

            return true;
        }

        private static bool IsForbiddenHostName(string lowerHost)
        {
            if (lowerHost == "localhost" ||
                lowerHost == "localhost.localdomain" ||
                lowerHost == "ip6-localhost" ||
                lowerHost == "ip6-loopback" ||
                lowerHost == "broadcasthost" ||
                lowerHost.EndsWith(".localhost", StringComparison.Ordinal) ||
                lowerHost.EndsWith(".local", StringComparison.Ordinal) ||
                lowerHost.EndsWith(".internal", StringComparison.Ordinal) ||
                lowerHost.EndsWith(".home.arpa", StringComparison.Ordinal))
            {
                return true;
            }
            return false;
        }

        private bool ResolveAndVerifyPublicHost(string host, out string error)
        {
            error = null;
            if (!_wsaInitialized)
            {
                InitWinsock();
            }

            NativeMethods.ADDRINFOW hints = new NativeMethods.ADDRINFOW();
            hints.ai_family = NativeMethods.AF_UNSPEC;
            hints.ai_socktype = NativeMethods.SOCK_STREAM;

            IntPtr resultPtr;
            int rc = NativeMethods.GetAddrInfoW(host, null, ref hints, out resultPtr);
            if (rc != 0 || resultPtr == IntPtr.Zero)
            {
                error = "DNS resolution failed for host: " + host;
                return false;
            }

            try
            {
                int addrCount = 0;
                IntPtr curr = resultPtr;
                while (curr != IntPtr.Zero)
                {
                    NativeMethods.ADDRINFOW info = (NativeMethods.ADDRINFOW)Marshal.PtrToStructure(curr, typeof(NativeMethods.ADDRINFOW));
                    if (info.ai_addr != IntPtr.Zero)
                    {
                        if (info.ai_family == NativeMethods.AF_INET)
                        {
                            byte[] ipv4 = new byte[4];
                            Marshal.Copy(new IntPtr(info.ai_addr.ToInt64() + 4), ipv4, 0, 4);
                            addrCount++;
                            if (IsBlockedIpv4(ipv4))
                            {
                                error = string.Format("Blocked private/loopback/reserved IPv4: {0}.{1}.{2}.{3}", ipv4[0], ipv4[1], ipv4[2], ipv4[3]);
                                return false;
                            }
                        }
                        else if (info.ai_family == NativeMethods.AF_INET6)
                        {
                            byte[] ipv6 = new byte[16];
                            Marshal.Copy(new IntPtr(info.ai_addr.ToInt64() + 8), ipv6, 0, 16);
                            addrCount++;
                            if (IsBlockedIpv6(ipv6))
                            {
                                error = "Blocked private/loopback/reserved IPv6 address";
                                return false;
                            }
                        }
                    }
                    curr = info.ai_next;
                }

                if (addrCount == 0)
                {
                    error = "No IP addresses resolved for host: " + host;
                    return false;
                }
            }
            finally
            {
                NativeMethods.FreeAddrInfoW(resultPtr);
            }

            return true;
        }

        private static bool IsBlockedIpv4(byte[] ip)
        {
            byte a = ip[0];
            byte b = ip[1];
            byte c = ip[2];

            // 0.0.0.0/8 (unspecified / current network)
            if (a == 0) return true;
            // 10.0.0.0/8 (RFC1918 private)
            if (a == 10) return true;
            // 100.64.0.0/10 (RFC6598 CGNAT)
            if (a == 100 && b >= 64 && b <= 127) return true;
            // 127.0.0.0/8 (loopback)
            if (a == 127) return true;
            // 169.254.0.0/16 (link-local / metadata)
            if (a == 169 && b == 254) return true;
            // 172.16.0.0/12 (RFC1918 private)
            if (a == 172 && b >= 16 && b <= 31) return true;
            // 192.0.0.0/24 (IETF protocol assignments)
            if (a == 192 && b == 0 && c == 0) return true;
            // 192.0.2.0/24 (TEST-NET-1)
            if (a == 192 && b == 0 && c == 2) return true;
            // 192.168.0.0/16 (RFC1918 private)
            if (a == 192 && b == 168) return true;
            // 198.18.0.0/15 (benchmarking)
            if (a == 198 && (b == 18 || b == 19)) return true;
            // 198.51.100.0/24 (TEST-NET-2)
            if (a == 198 && b == 51 && c == 100) return true;
            // 203.0.113.0/24 (TEST-NET-3)
            if (a == 203 && b == 0 && c == 113) return true;
            // 224.0.0.0/4 (multicast) and 240.0.0.0/4 (reserved + 255.255.255.255)
            if (a >= 224) return true;

            return false;
        }

        private static bool IsBlockedIpv6(byte[] ip)
        {
            bool allZero = true;
            for (int i = 0; i < 16; i++)
            {
                if (ip[i] != 0)
                {
                    allZero = false;
                    break;
                }
            }
            if (allZero) return true; // ::

            bool isLoopback = true;
            for (int i = 0; i < 15; i++)
            {
                if (ip[i] != 0) { isLoopback = false; break; }
            }
            if (isLoopback && ip[15] == 1) return true; // ::1

            // ::ffff:0:0/96 IPv4-mapped
            bool isV4Mapped = true;
            for (int i = 0; i < 10; i++)
            {
                if (ip[i] != 0) { isV4Mapped = false; break; }
            }
            if (isV4Mapped && ip[10] == 0xFF && ip[11] == 0xFF)
            {
                byte[] v4 = new byte[] { ip[12], ip[13], ip[14], ip[15] };
                return IsBlockedIpv4(v4);
            }

            // 64:ff9b::/96 NAT64
            if (ip[0] == 0x00 && ip[1] == 0x64 && ip[2] == 0xFF && ip[3] == 0x9B)
            {
                bool midZero = true;
                for (int i = 4; i < 12; i++)
                {
                    if (ip[i] != 0) { midZero = false; break; }
                }
                if (midZero)
                {
                    byte[] v4 = new byte[] { ip[12], ip[13], ip[14], ip[15] };
                    return IsBlockedIpv4(v4);
                }
            }

            // fc00::/7 (Unique local / private)
            if ((ip[0] & 0xFE) == 0xFC) return true;
            // fe80::/10 (Link-local) and fec0::/10 (Site-local)
            if (ip[0] == 0xFE && ((ip[1] & 0xC0) == 0x80 || (ip[1] & 0xC0) == 0xC0)) return true;
            // ff00::/8 (Multicast)
            if (ip[0] == 0xFF) return true;
            // 2001:db8::/32 (Documentation)
            if (ip[0] == 0x20 && ip[1] == 0x01 && ip[2] == 0x0D && ip[3] == 0xB8) return true;
            // 100::/64 (Discard-only)
            if (ip[0] == 0x01 && ip[1] == 0x00 && ip[2] == 0 && ip[3] == 0 && ip[4] == 0 && ip[5] == 0 && ip[6] == 0 && ip[7] == 0) return true;

            return false;
        }

        private string HttpGetText(string url, string extraHeaders, out string error)
        {
            return HttpGetTextOnSession(_session, url, extraHeaders, out error);
        }

        private string HttpGetTextOnSession(IntPtr session, string url, string extraHeaders, out string error)
        {
            error = null;
            if (session == IntPtr.Zero)
            {
                error = "WinHTTP session unavailable";
                return null;
            }

            bool isHttps;
            string host;
            ushort port;
            string pathAndQuery;
            if (!ValidatePublicHttpUrl(url, out isHttps, out host, out port, out pathAndQuery, out error))
            {
                return null;
            }

            IntPtr hConnect = IntPtr.Zero;
            IntPtr hRequest = IntPtr.Zero;
            try
            {
                hConnect = NativeMethods.WinHttpConnect(session, host, port, 0);
                if (hConnect == IntPtr.Zero)
                {
                    error = "WinHttpConnect failed";
                    return null;
                }

                uint flags = isHttps ? NativeMethods.WINHTTP_FLAG_SECURE : 0;
                hRequest = NativeMethods.WinHttpOpenRequest(hConnect, "GET", pathAndQuery, null, null, IntPtr.Zero, flags);
                if (hRequest == IntPtr.Zero)
                {
                    error = "WinHttpOpenRequest failed";
                    return null;
                }

                // Prevent silent redirects to untrusted or internal hosts
                uint noRedirect = NativeMethods.WINHTTP_OPTION_REDIRECT_POLICY_NEVER;
                NativeMethods.WinHttpSetOption(hRequest, NativeMethods.WINHTTP_OPTION_REDIRECT_POLICY, ref noRedirect, 4);

                string headers = "Accept: application/json, text/plain, */*\r\nCache-Control: no-cache\r\n";
                if (!string.IsNullOrEmpty(extraHeaders))
                {
                    headers = headers + extraHeaders;
                }
                NativeMethods.WinHttpAddRequestHeaders(
                    hRequest,
                    headers,
                    (uint)headers.Length,
                    NativeMethods.WINHTTP_ADDREQ_FLAG_ADD | NativeMethods.WINHTTP_ADDREQ_FLAG_REPLACE);

                if (!NativeMethods.WinHttpSendRequest(hRequest, null, 0, IntPtr.Zero, 0, 0, IntPtr.Zero))
                {
                    error = "WinHttpSendRequest failed";
                    return null;
                }

                if (!NativeMethods.WinHttpReceiveResponse(hRequest, IntPtr.Zero))
                {
                    error = "WinHttpReceiveResponse failed";
                    return null;
                }

                uint statusCode = 0;
                uint statusSize = 4;
                if (!NativeMethods.WinHttpQueryHeaders(
                    hRequest,
                    NativeMethods.WINHTTP_QUERY_STATUS_CODE | NativeMethods.WINHTTP_QUERY_FLAG_NUMBER,
                    null,
                    ref statusCode,
                    ref statusSize,
                    IntPtr.Zero) || statusCode != 200)
                {
                    error = "HTTP status " + statusCode.ToString(CultureInfo.InvariantCulture);
                    return null;
                }

                // 每次请求使用独立缓冲，允许行情与走势图并发抓取
                byte[] buffer = new byte[16384];
                List<byte> allBytes = new List<byte>(2048);
                while (true)
                {
                    uint avail;
                    if (!NativeMethods.WinHttpQueryDataAvailable(hRequest, out avail) || avail == 0)
                    {
                        break;
                    }

                    uint toRead = avail > (uint)buffer.Length ? (uint)buffer.Length : avail;
                    uint read;
                    if (!NativeMethods.WinHttpReadData(hRequest, buffer, toRead, out read) || read == 0)
                    {
                        break;
                    }

                    if (allBytes.Count + (int)read > MaxResponseBytes)
                    {
                        int allow = MaxResponseBytes - allBytes.Count;
                        for (int i = 0; i < allow; i++) allBytes.Add(buffer[i]);
                        break;
                    }

                    for (int i = 0; i < (int)read; i++)
                    {
                        allBytes.Add(buffer[i]);
                    }
                }

                if (allBytes.Count == 0)
                {
                    error = "Empty response";
                    return null;
                }

                return Encoding.UTF8.GetString(allBytes.ToArray());
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
            finally
            {
                if (hRequest != IntPtr.Zero) NativeMethods.WinHttpCloseHandle(hRequest);
                if (hConnect != IntPtr.Zero) NativeMethods.WinHttpCloseHandle(hConnect);
            }
        }

        private GoldSnapshot ParseEastmoney(string json)
        {
            int diffIdx = json.IndexOf("\"diff\"", StringComparison.Ordinal);
            if (diffIdx < 0) return null;
            int arrStart = json.IndexOf('[', diffIdx);
            if (arrStart < 0) return null;

            GoldSnapshot snap = new GoldSnapshot();
            snap.SourceName = "东方财富";
            snap.Health = DataHealth.Live;
            snap.UpdatedAt = DateTime.Now;

            int validCount = 0;
            int pos = arrStart + 1;
            while (pos < json.Length)
            {
                int objStart = json.IndexOf('{', pos);
                if (objStart < 0) break;
                int objEnd = json.IndexOf('}', objStart);
                if (objEnd < 0) break;

                string obj = json.Substring(objStart + 1, objEnd - objStart - 1);
                pos = objEnd + 1;

                string code = ExtractJsonString(obj, "f12");
                if (string.IsNullOrEmpty(code)) continue;

                double last;
                double pct;
                double chg;
                double high;
                double low;
                double prev;

                bool hasLast = ExtractJsonDouble(obj, "f2", out last) && last > 0;
                bool hasPrev = ExtractJsonDouble(obj, "f18", out prev) && prev > 0;
                if (!hasLast && hasPrev)
                {
                    last = prev;
                    hasLast = true;
                    pct = 0;
                    chg = 0;
                }
                else
                {
                    if (!ExtractJsonDouble(obj, "f3", out pct)) pct = 0;
                    if (!ExtractJsonDouble(obj, "f4", out chg)) chg = hasPrev ? Math.Round(last - prev, 2) : 0;
                }

                if (!ExtractJsonDouble(obj, "f15", out high)) high = 0;
                if (!ExtractJsonDouble(obj, "f16", out low)) low = 0;

                if (!hasLast) continue;

                if (string.Equals(code, "USDCNH", StringComparison.OrdinalIgnoreCase))
                {
                    snap.UsdCnh = last;
                    continue;
                }

                GoldInstrument inst;
                if (!TryMapEastmoneyCode(code, out inst))
                {
                    continue;
                }

                GoldQuote q = snap.GetQuote(inst);
                q.Price = last;
                q.ChangePercent = pct;
                q.Change = chg;
                q.High = high;
                q.Low = low;
                q.PrevClose = hasPrev ? prev : 0;
                q.IsValid = true;
                validCount++;
            }

            return validCount > 0 ? snap : null;
        }

        private static bool TryMapEastmoneyCode(string code, out GoldInstrument inst)
        {
            if (string.Equals(code, "AU9999", StringComparison.OrdinalIgnoreCase)) { inst = GoldInstrument.Au9999; return true; }
            if (string.Equals(code, "AUTD", StringComparison.OrdinalIgnoreCase)) { inst = GoldInstrument.AuTd; return true; }
            if (string.Equals(code, "aum", StringComparison.OrdinalIgnoreCase)) { inst = GoldInstrument.ShfeAu; return true; }
            if (string.Equals(code, "XAU", StringComparison.OrdinalIgnoreCase)) { inst = GoldInstrument.XauUsd; return true; }
            if (string.Equals(code, "GC00Y", StringComparison.OrdinalIgnoreCase)) { inst = GoldInstrument.ComexGc; return true; }
            inst = GoldInstrument.Au9999;
            return false;
        }

        private GoldSnapshot ParseSina(string text)
        {
            GoldSnapshot snap = new GoldSnapshot();
            snap.SourceName = "新浪财经";
            snap.Health = DataHealth.Fallback;
            snap.UpdatedAt = DateTime.Now;

            int validCount = 0;
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int q1 = line.IndexOf('"');
                int q2 = line.LastIndexOf('"');
                if (q1 < 0 || q2 <= q1 + 1) continue;

                string payload = line.Substring(q1 + 1, q2 - q1 - 1);
                string[] parts = payload.Split(',');

                if (line.IndexOf("hq_str_gds_AU9999", StringComparison.Ordinal) >= 0 && parts.Length >= 8)
                {
                    if (FillSinaStandardQuote(snap.GetQuote(GoldInstrument.Au9999), parts, 0, 7, 4, 5)) validCount++;
                }
                else if (line.IndexOf("hq_str_gds_AUTD", StringComparison.Ordinal) >= 0 && parts.Length >= 8)
                {
                    if (FillSinaStandardQuote(snap.GetQuote(GoldInstrument.AuTd), parts, 0, 7, 4, 5)) validCount++;
                }
                else if (line.IndexOf("hq_str_hf_XAU", StringComparison.Ordinal) >= 0 && parts.Length >= 8)
                {
                    if (FillSinaStandardQuote(snap.GetQuote(GoldInstrument.XauUsd), parts, 0, 7, 4, 5)) validCount++;
                }
                else if (line.IndexOf("hq_str_hf_GC", StringComparison.Ordinal) >= 0 && parts.Length >= 8)
                {
                    if (FillSinaStandardQuote(snap.GetQuote(GoldInstrument.ComexGc), parts, 0, 7, 4, 5)) validCount++;
                }
                else if (line.IndexOf("hq_str_nf_AU0", StringComparison.Ordinal) >= 0 && parts.Length >= 11)
                {
                    double last = ParseDoubleSafe(parts[8]);
                    if (last <= 0) last = ParseDoubleSafe(parts[5]);
                    double prev = ParseDoubleSafe(parts[10]);
                    if (prev <= 0) prev = ParseDoubleSafe(parts[5]);
                    if (last > 0)
                    {
                        GoldQuote q = snap.GetQuote(GoldInstrument.ShfeAu);
                        q.Price = last;
                        q.PrevClose = prev;
                        q.High = ParseDoubleSafe(parts[3]);
                        q.Low = ParseDoubleSafe(parts[4]);
                        if (prev > 0)
                        {
                            q.Change = Math.Round(last - prev, 2);
                            q.ChangePercent = Math.Round((last - prev) / prev * 100.0, 2);
                        }
                        q.IsValid = true;
                        validCount++;
                    }
                }
                else if (line.IndexOf("hq_str_fx_susdcnh", StringComparison.Ordinal) >= 0 && parts.Length >= 9)
                {
                    double fx = ParseDoubleSafe(parts[8]);
                    if (fx <= 0) fx = ParseDoubleSafe(parts[1]);
                    if (fx > 0) snap.UsdCnh = fx;
                }
            }

            return validCount > 0 ? snap : null;
        }

        private static bool FillSinaStandardQuote(GoldQuote q, string[] parts, int lastIdx, int prevIdx, int highIdx, int lowIdx)
        {
            double last = ParseDoubleSafe(parts[lastIdx]);
            double prev = ParseDoubleSafe(parts[prevIdx]);
            if (last <= 0 && prev > 0) last = prev;
            if (last <= 0) return false;

            q.Price = Math.Round(last, 2);
            q.PrevClose = prev;
            q.High = ParseDoubleSafe(parts[highIdx]);
            q.Low = ParseDoubleSafe(parts[lowIdx]);
            if (prev > 0)
            {
                q.Change = Math.Round(q.Price - prev, 2);
                q.ChangePercent = Math.Round((q.Price - prev) / prev * 100.0, 2);
            }
            q.IsValid = true;
            return true;
        }

        private GoldSnapshot ParseGoldApi(string json)
        {
            double price;
            if (!ExtractJsonDouble(json, "price", out price) || price <= 0)
            {
                return null;
            }

            GoldSnapshot snap = new GoldSnapshot();
            snap.SourceName = "Gold-API";
            snap.Health = DataHealth.Fallback;
            snap.UpdatedAt = DateTime.Now;

            GoldQuote xau = snap.GetQuote(GoldInstrument.XauUsd);
            xau.Price = Math.Round(price, 2);
            xau.IsValid = true;
            return snap;
        }

        private static string ExtractJsonString(string obj, string key)
        {
            string needle = "\"" + key + "\":";
            int idx = obj.IndexOf(needle, StringComparison.Ordinal);
            if (idx < 0) return null;
            int p = idx + needle.Length;
            while (p < obj.Length && (obj[p] == ' ' || obj[p] == '\t')) p++;
            if (p >= obj.Length || obj[p] != '"') return null;
            p++;
            int end = obj.IndexOf('"', p);
            if (end < 0) return null;
            return obj.Substring(p, end - p);
        }

        private static bool ExtractJsonDouble(string obj, string key, out double value)
        {
            value = 0;
            string needle = "\"" + key + "\":";
            int idx = obj.IndexOf(needle, StringComparison.Ordinal);
            if (idx < 0) return false;
            int p = idx + needle.Length;
            while (p < obj.Length && (obj[p] == ' ' || obj[p] == '\t')) p++;
            if (p >= obj.Length || obj[p] == '"') return false;

            int start = p;
            while (p < obj.Length)
            {
                char c = obj[p];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                {
                    p++;
                }
                else
                {
                    break;
                }
            }
            if (p <= start) return false;

            string token = obj.Substring(start, p - start);
            return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static double ParseDoubleSafe(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            double v;
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_session != IntPtr.Zero)
            {
                NativeMethods.WinHttpCloseHandle(_session);
                _session = IntPtr.Zero;
            }
            if (_sessionNoProxy != IntPtr.Zero)
            {
                NativeMethods.WinHttpCloseHandle(_sessionNoProxy);
                _sessionNoProxy = IntPtr.Zero;
            }
        }
    }
}
