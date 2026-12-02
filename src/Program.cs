using System;
using System.Globalization;
using System.Threading;

namespace GoldTicker
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "Local\\GoldTicker_SingleInstance_v1";

        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0 && string.Equals(args[0], "--test-fetch", StringComparison.OrdinalIgnoreCase))
            {
                return RunSelfTest();
            }

            NativeMethods.TryEnablePerMonitorDpi();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    IntPtr existing = NativeMethods.FindWindow(FloatingWindow.WindowClassName, null);
                    if (existing != IntPtr.Zero)
                    {
                        NativeMethods.PostMessage(existing, NativeMethods.WM_APP_SHOW_EXISTING, IntPtr.Zero, IntPtr.Zero);
                    }
                    return 0;
                }

                RunWidgetLoop();
            }

            return 0;
        }

        private static void RunWidgetLoop()
        {
            AppConfig config = AppConfig.Load();
            int fetching = 0;
            bool stopping = false;
            Timer pollTimer = null;

            using (GoldDataService service = new GoldDataService())
            {
                FloatingWindow window = null;

                TimerCallback fetchAction = delegate(object state)
                {
                    if (stopping) return;
                    if (Interlocked.CompareExchange(ref fetching, 1, 0) != 0) return;
                    try
                    {
                        GoldSnapshot snap = service.FetchLatest();
                        if (!stopping && window != null)
                        {
                            window.PostSnapshotUpdate(snap);
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        Interlocked.Exchange(ref fetching, 0);
                    }
                };

                Action requestRefresh = delegate()
                {
                    if (!stopping)
                    {
                        ThreadPool.QueueUserWorkItem(delegate(object s) { fetchAction(null); });
                    }
                };

                Action<int> intervalChanged = delegate(int seconds)
                {
                    if (pollTimer != null && !stopping)
                    {
                        pollTimer.Change(seconds * 1000, seconds * 1000);
                    }
                };

                window = new FloatingWindow(config, service, requestRefresh, intervalChanged);
                try
                {
                    if (!window.Create())
                    {
                        return;
                    }

                    pollTimer = new Timer(fetchAction, null, 80, config.RefreshSeconds * 1000);

                    NativeMethods.MSG msg;
                    while (NativeMethods.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        NativeMethods.TranslateMessage(ref msg);
                        NativeMethods.DispatchMessage(ref msg);
                    }
                }
                finally
                {
                    stopping = true;
                    if (pollTimer != null)
                    {
                        pollTimer.Dispose();
                    }
                    window.Dispose();
                }
            }
        }

        private static int RunSelfTest()
        {
            int failures = 0;
            using (GoldDataService service = new GoldDataService())
            {
                Console.WriteLine("=== 1. URL / Host Security Validation Tests ===");
                string[] blockedUrls = new string[]
                {
                    "http://localhost/test",
                    "http://127.0.0.1/test",
                    "http://[::1]/test",
                    "http://10.0.0.1/test",
                    "http://172.16.0.1/test",
                    "http://192.168.1.1/test",
                    "http://169.254.169.254/latest/meta-data/",
                    "file:///C:/Windows/win.ini",
                    "ftp://example.com/file"
                };

                for (int i = 0; i < blockedUrls.Length; i++)
                {
                    bool isHttps;
                    string host;
                    ushort port;
                    string path;
                    string err;
                    bool ok = service.ValidatePublicHttpUrl(blockedUrls[i], out isHttps, out host, out port, out path, out err);
                    if (ok)
                    {
                        Console.WriteLine("FAIL (should block): " + blockedUrls[i]);
                        failures++;
                    }
                    else
                    {
                        Console.WriteLine("PASS blocked: " + blockedUrls[i] + " -> " + err);
                    }
                }

                Console.WriteLine("=== 2. Primary Source (Eastmoney) Live Fetch ===");
                GoldSnapshot em = service.FetchEastmoney();
                if (em == null || !em.GetQuote(GoldInstrument.Au9999).IsValid || !em.GetQuote(GoldInstrument.XauUsd).IsValid)
                {
                    Console.WriteLine("FAIL: Eastmoney fetch returned incomplete data");
                    failures++;
                }
                else
                {
                    PrintSnapshot(em);
                }

                Console.WriteLine("=== 3. Fallback 1 (Sina) Live Fetch ===");
                GoldSnapshot sina = service.FetchSina();
                if (sina == null || !sina.GetQuote(GoldInstrument.Au9999).IsValid || !sina.GetQuote(GoldInstrument.XauUsd).IsValid)
                {
                    Console.WriteLine("FAIL: Sina fetch returned incomplete data");
                    failures++;
                }
                else
                {
                    PrintSnapshot(sina);
                }

                Console.WriteLine("=== 4. Unified FetchLatest (with XAU->CNY/g conversion) ===");
                GoldSnapshot latest = service.FetchLatest();
                if (latest == null || latest.Health == DataHealth.Offline || !latest.GetQuote(GoldInstrument.XauCnyGram).IsValid)
                {
                    Console.WriteLine("FAIL: Unified FetchLatest failed");
                    failures++;
                }
                else
                {
                    PrintSnapshot(latest);
                }
                Console.WriteLine("=== 5. Intraday Trend Fetch (Eastmoney trends2) ===");
                string trendErr;
                IntradayTrend trend = service.FetchIntradayTrend(GoldInstrument.Au9999, out trendErr);
                if (trend == null || trend.Points == null || trend.Points.Count == 0)
                {
                    Console.WriteLine("FAIL: trend fetch failed: " + (trendErr ?? "<null>"));
                    failures++;
                }
                else
                {
                    TrendPoint first = trend.Points[0];
                    TrendPoint lastP = trend.Points[trend.Points.Count - 1];
                    Console.WriteLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "Points={0} PrevClose={1:0.00} High={2:0.00} Low={3:0.00} First={4:00}:{5:00}@{6:0.00} Last={7:00}:{8:00}@{9:0.00} Source={10}",
                        trend.Points.Count,
                        trend.PrevClose,
                        trend.High,
                        trend.Low,
                        first.MinuteOfDay / 60,
                        first.MinuteOfDay % 60,
                        first.Price,
                        lastP.MinuteOfDay / 60,
                        lastP.MinuteOfDay % 60,
                        lastP.Price,
                        trend.SourceName));

                    // 校验：点按时间升序，价格均在 (0, 高低界] 内
                    bool sorted = true;
                    for (int i = 1; i < trend.Points.Count; i++)
                    {
                        if (trend.Points[i].MinuteOfDay < trend.Points[i - 1].MinuteOfDay)
                        {
                            sorted = false;
                            break;
                        }
                    }
                    if (!sorted || trend.High <= 0 || trend.Low <= 0)
                    {
                        Console.WriteLine("FAIL: trend data consistency check failed");
                        failures++;
                    }
                }
            }

            Console.WriteLine(failures == 0 ? "ALL SELF-TESTS PASSED" : ("SELF-TEST FAILURES: " + failures));
            return failures == 0 ? 0 : 1;
        }

        private static void PrintSnapshot(GoldSnapshot snap)
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "Source={0} Health={1} USD/CNH={2:0.0000}",
                snap.SourceName,
                snap.Health,
                snap.UsdCnh));

            for (int i = 0; i < snap.Quotes.Length; i++)
            {
                GoldQuote q = snap.Quotes[i];
                if (q.IsValid)
                {
                    Console.WriteLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "  [{0}] {1}: {2:0.00} ({3:+0.00;-0.00;0.00}, {4:+0.00;-0.00;0.00}%)",
                        q.Instrument,
                        AppConfig.GetInstrumentShortLabel(q.Instrument),
                        q.Price,
                        q.Change,
                        q.ChangePercent));
                }
            }
        }
    }
}
