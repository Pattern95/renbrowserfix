using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YouTubeFixNativeHost
{
    internal sealed class StrategyDef
    {
        public string Id;
        public string Title;
        public string[] Args;
    }

    internal sealed class ProbeResult
    {
        public string label;
        public string host;
        public bool ok;
        public int ms;
        public string detail;
    }

    internal static class Program
    {
        private static readonly string NativeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        private static readonly string ExtDir = Directory.GetParent(NativeDir).FullName;
        private static readonly string RootDir = Directory.GetParent(ExtDir).FullName;
        private static readonly string CiadpiExe = Path.Combine(RootDir, "byedpi", "ciadpi.exe");
        private static readonly string UsqueExe = Path.Combine(RootDir, "tg_tunnel", "usque", "usque.exe");
        private static readonly string UsqueConfig = Path.Combine(RootDir, "tg_tunnel", "usque", "config.json");
        private static readonly string ListsDir = Path.Combine(RootDir, "lists");
        private static readonly string HostListFile = Path.Combine(ListsDir, "youtube_domains.txt");
        private static readonly string DiscordListFile = Path.Combine(ListsDir, "discord_domains.txt");
        private static readonly string TelegramListFile = Path.Combine(ListsDir, "telegram_domains.txt");
        private static readonly string CustomListFile = Path.Combine(ListsDir, "custom_domains.txt");
        private static readonly string SavedStrategyFile = Path.Combine(NativeDir, "best_ext_strategy.json");
        private static readonly string SavedTgTunnelFile = Path.Combine(NativeDir, "best_tg_tunnel.json");
        private static readonly string IspCacheFile = Path.Combine(NativeDir, "isp_cache.json");
        private static readonly string VersionFile = Path.Combine(RootDir, "version.json");
        private static readonly string LogFile = Path.Combine(NativeDir, "native_host.log");
        private const string FallbackAppVersion = "1.5.0";

        private static readonly Tuple<string, string>[] TestTargets = new[]
        {
            Tuple.Create("YouTube Web", "www.youtube.com"),
            Tuple.Create("YouTube API", "youtubei.googleapis.com"),
            Tuple.Create("Thumbnails", "i.ytimg.com"),
            Tuple.Create("Goodline GGC rr1", "rr1---sn-xapbiu-3xws.googlevideo.com"),
            Tuple.Create("Goodline GGC rr2", "rr2---sn-xapbiu-3xws.googlevideo.com"),
            Tuple.Create("External CDN", "rr1---sn-4g5ednsd.googlevideo.com"),
            Tuple.Create("Discord Web", "discord.com"),
            Tuple.Create("Discord GW", "gateway.discord.gg"),
            Tuple.Create("Discord CDN", "cdn.discordapp.com")
        };

        private static readonly StrategyDef[] Strategies = new[]
        {
            new StrategyDef
            {
                Id = "auto_split1_dis1s",
                Title = "Авто-видео (Split + Disorder 1+s + Fallback)",
                Args = new[] {
                    "-T", "1", "-u", "600", "-L", "3", "-b", "65536",
                    "-s", "1", "-d", "1+s", "-r", "1+s", "-A", "t,r,s",
                    "-f", "-1", "-t", "5", "-n", "vk.com", "-s", "1+s", "-r", "1+s", "-A", "t,r,s",
                    "-o", "1", "-s", "1+s", "-r", "1+s", "-A", "t,r,s"
                }
            },
            new StrategyDef
            {
                Id = "auto_split1_dis3s",
                Title = "Авто-видео (Split + Disorder 3+s + Fallback)",
                Args = new[] {
                    "-T", "1", "-u", "600", "-L", "3", "-b", "65536",
                    "-s", "1", "-d", "3+s", "-r", "1+s", "-A", "t,r,s",
                    "-f", "-1", "-t", "5", "-n", "vk.com", "-s", "1+s", "-r", "1+s", "-A", "t,r,s",
                    "-o", "1", "-d", "1+s", "-r", "1+s", "-A", "t,r,s"
                }
            },
            new StrategyDef
            {
                Id = "auto_disorder_httpmod",
                Title = "Авто-подбор (Disorder + HTTP Mod + Fallback)",
                Args = new[] {
                    "-T", "1", "-u", "600", "-L", "3", "-b", "65536",
                    "-s", "1", "-d", "3+s", "-M", "h,d", "-r", "1+s", "-A", "t,r,s",
                    "-s", "1", "-d", "1+s", "-r", "1+s", "-A", "t,r,s",
                    "-f", "-1", "-t", "5", "-n", "vk.com", "-s", "1+s", "-r", "1+s", "-A", "t,r,s"
                }
            },
            new StrategyDef
            {
                Id = "split1_dis1s_tls",
                Title = "Split + Disorder 1+s + TLS Record",
                Args = new[] { "-b", "65536", "-s", "1", "-d", "1+s", "-r", "1+s" }
            },
            new StrategyDef
            {
                Id = "fake_ttl5_n_split",
                Title = "Fake TTL=5 (vk.com) + Split + Fallback",
                Args = new[] {
                    "-T", "1", "-u", "600", "-L", "3", "-b", "65536",
                    "-f", "-1", "-t", "5", "-n", "vk.com", "-s", "1+s", "-r", "1+s", "-A", "t,r,s",
                    "-s", "1", "-d", "1+s", "-r", "1+s", "-A", "t,r,s"
                }
            },
            new StrategyDef
            {
                Id = "oob_sni_split",
                Title = "OOB + SNI Split + TLS Record",
                Args = new[] { "-b", "65536", "-o", "1", "-s", "1+s", "-r", "1+s" }
            }
        };

        private static readonly Tuple<string, string>[] TelegramTestTargets = new[]
        {
            Tuple.Create("Telegram Web", "web.telegram.org"),
            Tuple.Create("Telegram t.me", "t.me"),
            Tuple.Create("Telegram DC1", "pluto.web.telegram.org"),
            Tuple.Create("Telegram DC2", "venus.web.telegram.org")
        };

        private static readonly ConcurrentDictionary<string, Tuple<string[], DateTime>> DnsCache =
            new ConcurrentDictionary<string, Tuple<string[], DateTime>>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string[]> StaleDnsCache =
            new ConcurrentDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        private static readonly object StateLock = new object();
        private static readonly object CiadpiWatchLock = new object();
        private static readonly object LogLock = new object();
        private static Process _ciadpiProc;
        private static Process _usqueProc;
        private static int _socksPort;
        private static TcpListener _httpListener;
        private static CancellationTokenSource _proxyCts;
        private static int _proxyPort;
        private static string _strategyId;
        private static string _strategyTitle;
        private static string[] _activeArgs;
        private static string _tgProxyHost;
        private static int _tgProxyPort;
        private static string _activeTgHost;
        private static int _activeTgPort;
        private static string _tgTunnelId;
        private static string _tgTunnelTitle;
        private static int _tgAvgMs;
        private static string _dnsMode = "auto";
        private static string _tgMode = "auto";
        private static bool _enableTelegram = true;
        private static string _customRoute = "auto";
        private static string _ispName;
        private static string _ispDomain;
        private static string _ispIcon;
        private static DateTime _ispCheckedAt = DateTime.MinValue;
        private static readonly object IspLock = new object();
        private static HashSet<string> _tgDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static HashSet<string> _customDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Tuple<bool, DateTime>> _customRouteCache =
            new ConcurrentDictionary<string, Tuple<bool, DateTime>>(StringComparer.OrdinalIgnoreCase);

        private static void Log(string msg)
        {
            try
            {
                lock (LogLock)
                {
                    File.AppendAllText(LogFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static IEnumerable<string> ReadDomainFile(string path)
        {
            if (!File.Exists(path)) return new string[0];
            return File.ReadAllLines(path, Encoding.UTF8)
                .Select(l => l.Trim().ToLowerInvariant())
                .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith("#"));
        }

        private static string NormalizeDomain(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim().ToLowerInvariant();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            int q = s.IndexOf('?');
            if (q >= 0) s = s.Substring(0, q);
            if (s.StartsWith("*.")) s = s.Substring(2);
            else if (s.StartsWith(".")) s = s.Substring(1);
            int col = s.LastIndexOf(':');
            if (col > 0)
            {
                int dummy;
                if (int.TryParse(s.Substring(col + 1), out dummy)) s = s.Substring(0, col);
            }
            s = s.Trim();
            if (string.IsNullOrEmpty(s) || s.Contains(" ") || (!s.Contains(".") && s != "localhost")) return null;
            return s;
        }

        private static string[] LoadCustomDomains()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in ReadDomainFile(CustomListFile))
            {
                string norm = NormalizeDomain(d);
                if (norm != null) set.Add(norm);
            }
            _customDomains = set;
            return set.ToArray();
        }

        private static void SaveCustomDomains(IEnumerable<string> rawList)
        {
            var list = new List<string>();
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rawList != null)
            {
                foreach (var item in rawList)
                {
                    string norm = NormalizeDomain(item);
                    if (norm != null && set.Add(norm)) list.Add(norm);
                }
            }
            _customDomains = set;
            _customRouteCache.Clear();
            try
            {
                Directory.CreateDirectory(ListsDir);
                File.WriteAllLines(CustomListFile, list.ToArray(), new UTF8Encoding(false));
            }
            catch { }
        }

        private static readonly Tuple<string[], string, string>[] IspRules = new[]
        {
            Tuple.Create(new[] { "39927", "e-light", "goodline", "good line" }, "Goodline", "goodline.info"),
            Tuple.Create(new[] { "12389", "rostelecom", "rtcomm", "onlime", "ncnet", "rt.ru" }, "Rostelecom", "rt.ru"),
            Tuple.Create(new[] { "er-telecom", "dom.ru", "erth", "interzet" }, "Dom.ru", "dom.ru"),
            Tuple.Create(new[] { "mts", "mgts", "mobile telesystems" }, "MTS", "mts.ru"),
            Tuple.Create(new[] { "vimpelcom", "beeline", "corbina" }, "Beeline", "beeline.ru"),
            Tuple.Create(new[] { "megafon", "netbynet", "wifire" }, "MegaFon", "megafon.ru"),
            Tuple.Create(new[] { "tele2", "t2 mobile", "t2.ru" }, "T2", "t2.ru"),
            Tuple.Create(new[] { "transtel", "ttk" }, "TTK", "ttk.ru"),
            Tuple.Create(new[] { "sibirskie seti", "sibset" }, "Sibset", "sibset.ru"),
            Tuple.Create(new[] { "yota", "scartel" }, "Yota", "yota.ru"),
            Tuple.Create(new[] { "novotelecom", "2090000" }, "Novotelecom", "2090000.ru"),
            Tuple.Create(new[] { "akado" }, "AKADO", "akado.ru"),
            Tuple.Create(new[] { "skynet", "sknt.ru" }, "SkyNet", "sknt.ru"),
            Tuple.Create(new[] { "ufanet" }, "Ufanet", "ufanet.ru"),
            Tuple.Create(new[] { "sevstar" }, "SevStar", "sevstar.net")
        };

        private static string HttpGetStringDirect(string url, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Proxy = null;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "RenBrowserFix/1.4";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch { return null; }
        }

        private static string DetectImageMime(byte[] bytes, string contentType)
        {
            if (bytes == null || bytes.Length < 16 || bytes.Length > 180000) return null;
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                return "image/png";
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00)
                return "image/x-icon";
            if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
                return "image/gif";
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
                return "image/jpeg";
            if (!string.IsNullOrEmpty(contentType))
            {
                string ct = contentType.Split(';')[0].Trim().ToLowerInvariant();
                if (ct.StartsWith("image/")) return ct;
            }
            return null;
        }

        private static string FetchFaviconDataUrl(string domain)
        {
            if (string.IsNullOrEmpty(domain)) return null;
            string[] candidates = new[]
            {
                "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(domain) + "&sz=32",
                "https://icons.duckduckgo.com/ip3/" + Uri.EscapeDataString(domain) + ".ico",
                "https://" + domain + "/favicon.ico"
            };
            foreach (var url in candidates)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Proxy = null;
                    req.Timeout = 2500;
                    req.ReadWriteTimeout = 2500;
                    req.UserAgent = "RenBrowserFix/1.4";
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var stream = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        var buf = new byte[4096];
                        int n;
                        while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > 180000) break;
                        }
                        byte[] data = ms.ToArray();
                        string mime = DetectImageMime(data, resp.ContentType);
                        if (!string.IsNullOrEmpty(mime))
                        {
                            return "data:" + mime + ";base64," + Convert.ToBase64String(data);
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private static string ExtractRootDomain(string hostname)
        {
            if (string.IsNullOrEmpty(hostname)) return null;
            string h = hostname.Trim().TrimEnd('.').ToLowerInvariant();
            var parts = h.Split('.');
            if (parts.Length < 2) return null;
            return parts[parts.Length - 2] + "." + parts[parts.Length - 1];
        }

        private static string CleanOrgName(string org)
        {
            if (string.IsNullOrEmpty(org)) return null;
            string s = org.Trim();
            if (s.StartsWith("AS", StringComparison.OrdinalIgnoreCase))
            {
                int sp = s.IndexOf(' ');
                if (sp > 2 && sp < 10)
                {
                    bool digits = true;
                    for (int i = 2; i < sp; i++) if (!char.IsDigit(s[i])) { digits = false; break; }
                    if (digits) s = s.Substring(sp + 1).Trim();
                }
            }
            string[] suffixes = new[] { " Ltd.", " Ltd", " LLC", " PJSC", " JSC", " OJSC", " PAO", " OAO", " ZAO", " OOO", " Inc.", " Inc" };
            foreach (var suf in suffixes)
            {
                if (s.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - suf.Length).Trim();
                }
            }
            return s.TrimEnd(',', '.', ' ');
        }

        private static void EnsureIspDetected()
        {
            lock (IspLock)
            {
                if (_ispCheckedAt != DateTime.MinValue && (DateTime.UtcNow - _ispCheckedAt).TotalMinutes < 30 && !string.IsNullOrEmpty(_ispName))
                {
                    return;
                }

                // Load cached ISP as fallback before querying network
                if (string.IsNullOrEmpty(_ispName) && File.Exists(IspCacheFile))
                {
                    try
                    {
                        var ser0 = new JavaScriptSerializer();
                        var cached = ser0.Deserialize<Dictionary<string, object>>(File.ReadAllText(IspCacheFile, Encoding.UTF8));
                        if (cached != null)
                        {
                            object oName, oDom, oIcon;
                            if (cached.TryGetValue("ispName", out oName) && oName != null) _ispName = Convert.ToString(oName);
                            if (cached.TryGetValue("ispDomain", out oDom) && oDom != null) _ispDomain = Convert.ToString(oDom);
                            if (cached.TryGetValue("ispIcon", out oIcon) && oIcon != null) _ispIcon = Convert.ToString(oIcon);
                        }
                    }
                    catch { }
                }

                string org = null, hostname = null, ispRaw = null, domHint = null, ip = null;
                string rawIpInfo = HttpGetStringDirect("https://ipinfo.io/json", 2800);
                if (!string.IsNullOrEmpty(rawIpInfo))
                {
                    try
                    {
                        var ser = new JavaScriptSerializer();
                        var d = ser.Deserialize<Dictionary<string, object>>(rawIpInfo);
                        if (d != null)
                        {
                            object v;
                            if (d.TryGetValue("ip", out v) && v != null) ip = Convert.ToString(v);
                            if (d.TryGetValue("org", out v) && v != null) org = Convert.ToString(v);
                            if (d.TryGetValue("hostname", out v) && v != null) hostname = Convert.ToString(v);
                        }
                    }
                    catch { }
                }

                if (string.IsNullOrEmpty(org))
                {
                    string rawIpWho = HttpGetStringDirect("https://ipwho.is/", 2800);
                    if (!string.IsNullOrEmpty(rawIpWho))
                    {
                        try
                        {
                            var ser = new JavaScriptSerializer();
                            var d = ser.Deserialize<Dictionary<string, object>>(rawIpWho);
                            object connObj;
                            if (d != null && d.TryGetValue("connection", out connObj))
                            {
                                var c = connObj as Dictionary<string, object>;
                                if (c != null)
                                {
                                    object v;
                                    if (c.TryGetValue("isp", out v) && v != null) ispRaw = Convert.ToString(v);
                                    if (c.TryGetValue("org", out v) && v != null) org = Convert.ToString(v);
                                    if (c.TryGetValue("domain", out v) && v != null) domHint = Convert.ToString(v);
                                }
                            }
                            object ipObj;
                            if (d != null && d.TryGetValue("ip", out ipObj) && ipObj != null) ip = Convert.ToString(ipObj);
                        }
                        catch { }
                    }
                }

                string combined = ((org ?? "") + " " + (ispRaw ?? "") + " " + (hostname ?? "") + " " + (domHint ?? "")).ToLowerInvariant();
                if (!string.IsNullOrEmpty(combined.Trim()))
                {
                    string matchedName = null, matchedDom = null;
                    foreach (var rule in IspRules)
                    {
                        foreach (var kw in rule.Item1)
                        {
                            if (combined.Contains(kw))
                            {
                                matchedName = rule.Item2;
                                matchedDom = rule.Item3;
                                break;
                            }
                        }
                        if (matchedName != null) break;
                    }

                    if (matchedName == null)
                    {
                        matchedName = CleanOrgName(!string.IsNullOrEmpty(ispRaw) ? ispRaw : org);
                        matchedDom = !string.IsNullOrEmpty(domHint) ? domHint.Trim().ToLowerInvariant() : ExtractRootDomain(hostname);
                    }

                    if (!string.IsNullOrEmpty(matchedName))
                    {
                        bool domainChanged = !string.Equals(_ispDomain, matchedDom, StringComparison.OrdinalIgnoreCase);
                        _ispName = matchedName;
                        _ispDomain = matchedDom;
                        if (string.IsNullOrEmpty(_ispIcon) || domainChanged)
                        {
                            _ispIcon = FetchFaviconDataUrl(_ispDomain);
                        }
                        _ispCheckedAt = DateTime.UtcNow;
                        Log("Detected ISP: " + _ispName + " (" + (_ispDomain ?? "no-domain") + ", ip=" + (ip ?? "?") + ", icon=" + (!string.IsNullOrEmpty(_ispIcon) ? "yes" : "no") + ")");
                        try
                        {
                            var serSave = new JavaScriptSerializer();
                            File.WriteAllText(IspCacheFile, serSave.Serialize(new Dictionary<string, object>
                            {
                                { "ip", ip ?? "" },
                                { "ispName", _ispName ?? "" },
                                { "ispDomain", _ispDomain ?? "" },
                                { "ispIcon", _ispIcon ?? "" }
                            }), Encoding.UTF8);
                        }
                        catch { }
                    }
                }
            }
        }

        private static string[] LoadDomains()
        {
            try
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in ReadDomainFile(HostListFile)) set.Add(d);
                foreach (var d in ReadDomainFile(DiscordListFile)) set.Add(d);
                var tgSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (_enableTelegram)
                {
                    foreach (var d in ReadDomainFile(TelegramListFile))
                    {
                        set.Add(d);
                        tgSet.Add(d);
                    }
                }
                _tgDomains = tgSet;
                foreach (var d in LoadCustomDomains()) set.Add(d);
                if (set.Count > 0) return set.ToArray();
            }
            catch { }
            if (_enableTelegram)
            {
                return new[] { "youtube.com", "googlevideo.com", "ytimg.com", "ggpht.com", "youtu.be", "youtubei.googleapis.com", "discord.com", "gateway.discord.gg", "cdn.discordapp.com", "discordapp.com", "discordapp.net", "discord.gg", "web.telegram.org", "t.me", "telegram.org" };
            }
            return new[] { "youtube.com", "googlevideo.com", "ytimg.com", "ggpht.com", "youtu.be", "youtubei.googleapis.com", "discord.com", "gateway.discord.gg", "cdn.discordapp.com", "discordapp.com", "discordapp.net", "discord.gg" };
        }

        private static bool IsCustomHost(string host)
        {
            if (string.IsNullOrEmpty(host) || _customDomains.Count == 0) return false;
            string h = host.Trim().ToLowerInvariant();
            foreach (var d in _customDomains)
            {
                if (h == d || h.EndsWith("." + d)) return true;
            }
            return false;
        }

        private static bool IsTelegramHost(string host)
        {
            if (!_enableTelegram || string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            foreach (var d in _tgDomains)
            {
                if (h == d || h.EndsWith("." + d)) return true;
            }
            return h == "telegram.org" || h.EndsWith(".telegram.org") || h == "t.me" || h.EndsWith(".t.me") || h == "telegram.me" || h == "telegra.ph";
        }

        private static void SetTelegramProxy(string raw)
        {
            _tgProxyHost = null;
            _tgProxyPort = 0;
            if (string.IsNullOrWhiteSpace(raw)) return;
            string s = raw.Trim();
            if (s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(9);
            else if (s.StartsWith("socks://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            int col = s.LastIndexOf(':');
            int p;
            if (col > 0 && int.TryParse(s.Substring(col + 1), out p) && p > 0 && p <= 65535)
            {
                _tgProxyHost = s.Substring(0, col).Trim();
                _tgProxyPort = p;
            }
        }

        private static string[] QueryUdpA(string host, string dnsServer, int timeoutMs = 950)
        {
            var labels = host.Trim('.').Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (labels.Length == 0) return new string[0];

            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using (var ms = new MemoryStream())
                    {
                        var txid = new byte[2];
                        new Random(Guid.NewGuid().GetHashCode()).NextBytes(txid);
                        ms.Write(txid, 0, 2);
                        ms.Write(new byte[] { 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, 0, 10);
                        foreach (var lbl in labels)
                        {
                            var b = Encoding.ASCII.GetBytes(lbl);
                            ms.WriteByte((byte)b.Length);
                            ms.Write(b, 0, b.Length);
                        }
                        ms.WriteByte(0x00);
                        ms.Write(new byte[] { 0x00, 0x01, 0x00, 0x01 }, 0, 4);
                        var pkt = ms.ToArray();

                        using (var udp = new UdpClient())
                        {
                            udp.Client.ReceiveTimeout = timeoutMs;
                            udp.Client.SendTimeout = timeoutMs;
                            udp.Send(pkt, pkt.Length, dnsServer, 53);
                            var ep = new IPEndPoint(IPAddress.Any, 0);
                            var resp = udp.Receive(ref ep);
                            if (resp.Length < 12 || resp[0] != txid[0] || resp[1] != txid[1]) continue;
                            int ancount = (resp[6] << 8) | resp[7];
                            if (ancount == 0) return new string[0];

                            int idx = 12;
                            while (idx < resp.Length)
                            {
                                int ln = resp[idx++];
                                if (ln == 0) break;
                                if ((ln & 0xC0) == 0xC0) { idx++; break; }
                                idx += ln;
                            }
                            idx += 4;

                            var ips = new List<string>();
                            for (int i = 0; i < ancount && idx + 12 <= resp.Length; i++)
                            {
                                if ((resp[idx] & 0xC0) == 0xC0) idx += 2;
                                else
                                {
                                    while (idx < resp.Length && resp[idx] != 0) idx += 1 + resp[idx];
                                    idx++;
                                }
                                if (idx + 10 > resp.Length) break;
                                int rtype = (resp[idx] << 8) | resp[idx + 1];
                                int rdlen = (resp[idx + 8] << 8) | resp[idx + 9];
                                idx += 10;
                                if (rtype == 1 && rdlen == 4 && idx + 4 <= resp.Length)
                                {
                                    ips.Add(new IPAddress(new[] { resp[idx], resp[idx + 1], resp[idx + 2], resp[idx + 3] }).ToString());
                                }
                                idx += rdlen;
                            }
                            if (ips.Count > 0) return ips.ToArray();
                        }
                    }
                }
                catch { }
            }
            return new string[0];
        }

        private static string[] ResolveIpv4List(string host)
        {
            IPAddress parsed;
            if (IPAddress.TryParse(host, out parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
            {
                return new[] { host };
            }

            Tuple<string[], DateTime> cached;
            if (DnsCache.TryGetValue(host, out cached) && cached.Item2 > DateTime.UtcNow)
            {
                return cached.Item1;
            }

            string[] ips = new string[0];
            if (_dnsMode == "8.8.8.8") ips = QueryUdpA(host, "8.8.8.8");
            else if (_dnsMode == "1.1.1.1") ips = QueryUdpA(host, "1.1.1.1");
            else if (_dnsMode == "9.9.9.9") ips = QueryUdpA(host, "9.9.9.9");
            else if (_dnsMode != "system")
            {
                ips = QueryUdpA(host, "8.8.8.8");
                if (ips.Length == 0) ips = QueryUdpA(host, "1.1.1.1");
                if (ips.Length == 0) ips = QueryUdpA(host, "9.9.9.9");
            }
            if (ips.Length == 0)
            {
                try
                {
                    ips = Dns.GetHostAddresses(host)
                        .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                        .Select(a => a.ToString())
                        .ToArray();
                }
                catch { }
            }
            if (ips.Length == 0)
            {
                string[] stale;
                if (StaleDnsCache.TryGetValue(host, out stale) && stale.Length > 0)
                {
                    return stale;
                }
                throw new Exception("DNS resolve failed for " + host);
            }

            DnsCache[host] = Tuple.Create(ips, DateTime.UtcNow.AddSeconds(300));
            StaleDnsCache[host] = ips;
            return ips;
        }

        private static int PickFreePort(int preferred)
        {
            try
            {
                var l1 = new TcpListener(IPAddress.Loopback, preferred);
                l1.Start();
                l1.Stop();
                return preferred;
            }
            catch
            {
                var l2 = new TcpListener(IPAddress.Loopback, 0);
                l2.Start();
                int p = ((IPEndPoint)l2.LocalEndpoint).Port;
                l2.Stop();
                return p;
            }
        }

        private static bool WaitPort(int port, int timeoutMs = 4000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try
                {
                    using (var c = new TcpClient())
                    {
                        var ar = c.BeginConnect(IPAddress.Loopback, port, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(250) && c.Connected)
                        {
                            c.EndConnect(ar);
                            return true;
                        }
                    }
                }
                catch { }
                Thread.Sleep(80);
            }
            return false;
        }

        private static TcpClient OpenViaSocks5To(string proxyHost, int proxyPort, string targetIp, int targetPort, int timeoutMs = 5000)
        {
            var client = new TcpClient();
            client.NoDelay = true;
            client.ReceiveTimeout = timeoutMs;
            client.SendTimeout = timeoutMs;
            var ar = client.BeginConnect(proxyHost, proxyPort, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
            {
                client.Close();
                throw new TimeoutException("SOCKS5 connect timeout");
            }
            client.EndConnect(ar);

            var stream = client.GetStream();
            stream.Write(new byte[] { 0x05, 0x01, 0x00 }, 0, 3);
            var greet = ReadExact(stream, 2);
            if (greet[0] != 0x05 || greet[1] != 0x00)
            {
                client.Close();
                throw new IOException("SOCKS5 greeting rejected");
            }

            var ipBytes = IPAddress.Parse(targetIp).GetAddressBytes();
            var req = new byte[10];
            req[0] = 0x05;
            req[1] = 0x01;
            req[2] = 0x00;
            req[3] = 0x01;
            Buffer.BlockCopy(ipBytes, 0, req, 4, 4);
            req[8] = (byte)((targetPort >> 8) & 0xFF);
            req[9] = (byte)(targetPort & 0xFF);
            stream.Write(req, 0, req.Length);

            var rep = ReadExact(stream, 4);
            if (rep[1] != 0x00)
            {
                client.Close();
                throw new IOException("SOCKS5 connect error " + rep[1]);
            }
            if (rep[3] == 0x01) ReadExact(stream, 6);
            else if (rep[3] == 0x03) { int ln = ReadExact(stream, 1)[0]; ReadExact(stream, ln + 2); }
            else if (rep[3] == 0x04) ReadExact(stream, 18);

            client.ReceiveTimeout = 0;
            client.SendTimeout = 0;
            return client;
        }

        private static async Task<byte[]> ReadExactAsync(Stream s, int count, CancellationToken ct)
        {
            var buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = await s.ReadAsync(buf, off, count - off, ct).ConfigureAwait(false);
                if (n <= 0) throw new EndOfStreamException("Unexpected EOF");
                off += n;
            }
            return buf;
        }

        private static async Task<TcpClient> OpenViaSocks5ToAsync(string proxyHost, int proxyPort, string targetIp, int targetPort, int timeoutMs, CancellationToken ct)
        {
            var client = new TcpClient();
            client.NoDelay = true;
            client.ReceiveBufferSize = 65536;
            client.SendBufferSize = 65536;
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(timeoutMs);
                    var connTask = client.ConnectAsync(proxyHost, proxyPort);
                    var delayTask = Task.Delay(timeoutMs, cts.Token);
                    var done = await Task.WhenAny(connTask, delayTask).ConfigureAwait(false);
                    if (done != connTask) throw new TimeoutException("SOCKS5 connect timeout");
                    await connTask.ConfigureAwait(false);

                    var stream = client.GetStream();
                    await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, 0, 3, cts.Token).ConfigureAwait(false);
                    var greet = await ReadExactAsync(stream, 2, cts.Token).ConfigureAwait(false);
                    if (greet[0] != 0x05 || greet[1] != 0x00) throw new IOException("SOCKS5 greeting rejected");

                    var ipBytes = IPAddress.Parse(targetIp).GetAddressBytes();
                    var req = new byte[10];
                    req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x01;
                    Buffer.BlockCopy(ipBytes, 0, req, 4, 4);
                    req[8] = (byte)((targetPort >> 8) & 0xFF);
                    req[9] = (byte)(targetPort & 0xFF);
                    await stream.WriteAsync(req, 0, req.Length, cts.Token).ConfigureAwait(false);

                    var rep = await ReadExactAsync(stream, 4, cts.Token).ConfigureAwait(false);
                    if (rep[1] != 0x00) throw new IOException("SOCKS5 connect error " + rep[1]);
                    if (rep[3] == 0x01) await ReadExactAsync(stream, 6, cts.Token).ConfigureAwait(false);
                    else if (rep[3] == 0x03)
                    {
                        int ln = (await ReadExactAsync(stream, 1, cts.Token).ConfigureAwait(false))[0];
                        await ReadExactAsync(stream, ln + 2, cts.Token).ConfigureAwait(false);
                    }
                    else if (rep[3] == 0x04) await ReadExactAsync(stream, 18, cts.Token).ConfigureAwait(false);

                    return client;
                }
            }
            catch
            {
                try { client.Close(); } catch { }
                throw;
            }
        }

        private static TcpClient OpenViaSocks5(int socksPort, string targetIp, int targetPort, int timeoutMs = 4000)
        {
            return OpenViaSocks5To("127.0.0.1", socksPort, targetIp, targetPort, timeoutMs);
        }

        private static bool IsPortListening(string host, int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(host, port, null, null);
                    if (ar.AsyncWaitHandle.WaitOne(200) && c.Connected)
                    {
                        c.EndConnect(ar);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool EnsureUsqueConfig()
        {
            if (!File.Exists(UsqueExe)) return false;
            if (File.Exists(UsqueConfig)) return true;
            try
            {
                var p = Process.Start(new ProcessStartInfo
                {
                    FileName = UsqueExe,
                    Arguments = "-c \"" + UsqueConfig + "\" register --accept-tos",
                    WorkingDirectory = Path.GetDirectoryName(UsqueExe),
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                if (p != null)
                {
                    p.WaitForExit(15000);
                    return File.Exists(UsqueConfig);
                }
            }
            catch (Exception ex) { Log("usque register error: " + ex.Message); }
            return false;
        }

        private static Process SpawnUsque(int port, bool http2)
        {
            string h2Flag = http2 ? "--http2 " : "";
            return Process.Start(new ProcessStartInfo
            {
                FileName = UsqueExe,
                Arguments = "-c \"" + UsqueConfig + "\" socks --always-reconnect -S -b 127.0.0.1 -p " + port + " " + h2Flag + "-d 8.8.8.8 -d 1.1.1.1",
                WorkingDirectory = Path.GetDirectoryName(UsqueExe),
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }

        private static void StopUsque()
        {
            if (_usqueProc != null)
            {
                try { if (!_usqueProc.HasExited) { _usqueProc.Kill(); _usqueProc.WaitForExit(2000); } } catch { }
                try { _usqueProc.Dispose(); } catch { }
                _usqueProc = null;
            }
        }

        private static ProbeResult ProbeTelegramHostViaSocks(string proxyHost, int proxyPort, string label, string host, int timeoutMs = 3500)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                string ip = ResolveIpv4List(host)[0];
                using (var tcp = OpenViaSocks5To(proxyHost, proxyPort, ip, 443, timeoutMs))
                {
                    tcp.ReceiveTimeout = timeoutMs;
                    tcp.SendTimeout = timeoutMs;
                    using (var ssl = new SslStream(tcp.GetStream(), false, (sender, cert, chain, errors) => true))
                    {
                        var protos = System.Security.Authentication.SslProtocols.Tls12 | (System.Security.Authentication.SslProtocols)12288;
                        ssl.AuthenticateAsClient(host, null, protos, false);
                        sw.Stop();
                        string protoTag = ssl.SslProtocol.ToString();
                        return new ProbeResult { label = label, host = host, ok = true, ms = (int)sw.ElapsedMilliseconds, detail = protoTag };
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                string err = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                return new ProbeResult { label = label, host = host, ok = false, ms = (int)sw.ElapsedMilliseconds, detail = err };
            }
        }

        private static ProbeResult[] RunTelegramProbes(string proxyHost, int proxyPort, bool needsLazyWarmup = false, bool failFastOnWarmup = false)
        {
            if (needsLazyWarmup)
            {
                bool warmed = false;
                string[] warmHosts = new[] { "t.me", "pluto.web.telegram.org" };
                for (int w = 0; w < warmHosts.Length; w++)
                {
                    var warm = ProbeTelegramHostViaSocks(proxyHost, proxyPort, "Warmup", warmHosts[w], 2200);
                    if (warm.ok) { warmed = true; break; }
                    Thread.Sleep(250);
                }
                if (!warmed && failFastOnWarmup)
                {
                    return new ProbeResult[0];
                }
            }
            var tasks = TelegramTestTargets.Select(t => Task.Run(() => ProbeTelegramHostViaSocks(proxyHost, proxyPort, t.Item1, t.Item2, 3200))).ToArray();
            Task.WaitAll(tasks);
            return tasks.Select(t => t.Result).ToArray();
        }

        private static ProbeResult[] SetupBestTelegramTunnel(bool forceRetune = false)
        {
            StopUsque();
            _activeTgHost = null;
            _activeTgPort = 0;
            _tgTunnelId = null;
            _tgTunnelTitle = null;
            _tgAvgMs = 0;

            if (!_enableTelegram)
            {
                _tgTunnelId = "disabled";
                _tgTunnelTitle = "Отключён";
                _tgAvgMs = 0;
                Log("Telegram tunnel disabled by user setting");
                return new ProbeResult[0];
            }

            // 1. User-supplied custom SOCKS5 takes explicit precedence (or when tgMode == custom)
            if ((_tgMode == "custom" || _tgMode == "auto") && !string.IsNullOrEmpty(_tgProxyHost) && _tgProxyPort > 0)
            {
                var probes = RunTelegramProbes(_tgProxyHost, _tgProxyPort);
                int okCnt = probes.Count(p => p.ok);
                _activeTgHost = _tgProxyHost;
                _activeTgPort = _tgProxyPort;
                _tgTunnelId = "custom";
                _tgTunnelTitle = "SOCKS5 " + _tgProxyHost + ":" + _tgProxyPort;
                _tgAvgMs = okCnt > 0 ? (int)probes.Where(p => p.ok).Average(p => p.ms) : 0;
                return probes.Where(p => p.host == "web.telegram.org" || p.host == "t.me").ToArray();
            }

            string effectiveMode = (_tgMode == "custom" && (string.IsNullOrEmpty(_tgProxyHost) || _tgProxyPort <= 0))
                ? "auto"
                : _tgMode;

            // Prewarm Telegram DNS
            var dnsTasks = TelegramTestTargets.Select(t => Task.Run(() => { try { ResolveIpv4List(t.Item2); } catch { } })).ToArray();
            Task.WaitAll(dnsTasks);

            string savedTgId = null;
            if (!forceRetune && effectiveMode == "auto" && File.Exists(SavedTgTunnelFile))
            {
                try
                {
                    var ser0 = new JavaScriptSerializer();
                    var saved = ser0.Deserialize<Dictionary<string, object>>(File.ReadAllText(SavedTgTunnelFile, Encoding.UTF8));
                    object tidObj;
                    if (saved != null && saved.TryGetValue("id", out tidObj) && tidObj != null)
                        savedTgId = Convert.ToString(tidObj);
                }
                catch { }
            }

            string bestId = null;
            string bestTitle = null;
            string bestHost = null;
            int bestPort = 0;
            Process bestUsqueProc = null;
            ProbeResult[] bestProbes = new ProbeResult[0];
            var bestScore = Tuple.Create(-1, -999999);

            // Ordered candidate IDs: saved candidate first on fast reconnect
            var candidateOrder = new List<string>();
            if (effectiveMode == "auto")
            {
                if (!string.IsNullOrEmpty(savedTgId)) candidateOrder.Add(savedTgId);
                foreach (var cid in new[] { "nova_1370", "usque_h3", "usque_h2" })
                {
                    if (!candidateOrder.Contains(cid)) candidateOrder.Add(cid);
                }
            }
            else
            {
                candidateOrder.Add(effectiveMode);
            }

            bool hasUsqueCfg = EnsureUsqueConfig();
            foreach (var candId in candidateOrder)
            {
                if (candId == "nova_1370")
                {
                    if (!IsPortListening("127.0.0.1", 1370)) continue;
                    Log("Testing Telegram candidate: nova_1370");
                    var probes = RunTelegramProbes("127.0.0.1", 1370);
                    int okCnt = probes.Count(p => p.ok);
                    int totMs = probes.Where(p => p.ok).Sum(p => p.ms);
                    Log("Result nova_1370: " + okCnt + "/" + TelegramTestTargets.Length + " totMs=" + totMs);
                    if (okCnt > bestScore.Item1 || (okCnt == bestScore.Item1 && -totMs > bestScore.Item2))
                    {
                        if (bestUsqueProc != null) { try { if (!bestUsqueProc.HasExited) bestUsqueProc.Kill(); bestUsqueProc.Dispose(); } catch { } bestUsqueProc = null; }
                        bestScore = Tuple.Create(okCnt, -totMs);
                        bestId = "nova_1370";
                        bestTitle = "Nova SOCKS5 (127.0.0.1:1370)";
                        bestHost = "127.0.0.1";
                        bestPort = 1370;
                        bestProbes = probes;
                    }
                    if (!forceRetune && candId == savedTgId && okCnt >= 1)
                    {
                        Log("Fast-start Telegram: reused saved nova_1370");
                        break;
                    }
                }
                else if ((candId == "usque_h3" || candId == "usque_h2") && hasUsqueCfg)
                {
                    if (effectiveMode == "auto" && candId == "usque_h2" && bestScore.Item1 >= TelegramTestTargets.Length)
                    {
                        continue;
                    }
                    bool isH2 = candId == "usque_h2";
                    string title = isH2 ? "Встроенный WARP HTTP/2" : "Встроенный WARP HTTP/3";
                    int testPort = PickFreePort(18086);
                    Process up = null;
                    bool kept = false;
                    try
                    {
                        Log("Testing Telegram candidate: " + candId);
                        up = SpawnUsque(testPort, isH2);
                        if (!WaitPort(testPort, 4000)) continue;
                        var probes = RunTelegramProbes("127.0.0.1", testPort, true, effectiveMode == "auto");
                        if (probes.Length == 0)
                        {
                            Log("Result " + candId + ": warmup failed (skipped)");
                            continue;
                        }
                        int okCnt = probes.Count(p => p.ok);
                        int totMs = probes.Where(p => p.ok).Sum(p => p.ms);
                        Log("Result " + candId + ": " + okCnt + "/" + TelegramTestTargets.Length + " totMs=" + totMs);
                        if (okCnt > bestScore.Item1 || (okCnt == bestScore.Item1 && -totMs > bestScore.Item2))
                        {
                            if (bestUsqueProc != null) { try { if (!bestUsqueProc.HasExited) bestUsqueProc.Kill(); bestUsqueProc.Dispose(); } catch { } bestUsqueProc = null; }
                            bestScore = Tuple.Create(okCnt, -totMs);
                            bestId = candId;
                            bestTitle = title;
                            bestHost = "127.0.0.1";
                            bestPort = testPort;
                            bestProbes = probes;
                            bestUsqueProc = up;
                            kept = true;
                        }
                        if (!forceRetune && candId == savedTgId && okCnt >= 1)
                        {
                            Log("Fast-start Telegram: reused saved " + candId);
                            break;
                        }
                    }
                    catch (Exception ex) { Log("Telegram test " + candId + " err: " + ex.Message); }
                    finally
                    {
                        if (!kept && up != null) { try { if (!up.HasExited) { up.Kill(); up.WaitForExit(1500); } } catch { } try { up.Dispose(); } catch { } }
                    }
                }
            }

            _usqueProc = bestUsqueProc;
            _activeTgHost = bestHost;
            _activeTgPort = bestPort;
            _tgTunnelId = bestId;
            _tgTunnelTitle = bestTitle ?? "Недоступен";
            int passed = bestProbes.Count(p => p.ok);
            _tgAvgMs = passed > 0 ? (int)bestProbes.Where(p => p.ok).Average(p => p.ms) : 0;

            if (!string.IsNullOrEmpty(bestId) && passed >= 1)
            {
                try
                {
                    var serSave = new JavaScriptSerializer();
                    File.WriteAllText(SavedTgTunnelFile, serSave.Serialize(new Dictionary<string, object> {
                        { "id", bestId }, { "title", _tgTunnelTitle }
                    }), Encoding.UTF8);
                }
                catch { }
            }

            // Show at least Telegram Web & t.me in popup list
            return bestProbes.Where(p => p.host == "web.telegram.org" || p.host == "t.me").ToArray();
        }

        private static ProbeResult ProbeCustomHost(string host, int localSocksPort)
        {
            if (_customRoute == "tunnel")
            {
                if (string.IsNullOrEmpty(_activeTgHost) || _activeTgPort <= 0)
                    return new ProbeResult { label = host, host = host, ok = false, ms = 0, detail = "Туннель не активен" };
                var r = ProbeTelegramHostViaSocks(_activeTgHost, _activeTgPort, host, host, 3000);
                if (r.ok) r.detail = "Туннель";
                return r;
            }

            if (_customRoute == "byedpi")
            {
                var r = ProbeTelegramHostViaSocks("127.0.0.1", localSocksPort, host, host, 2500);
                if (r.ok) r.detail = "ByeDPI";
                return r;
            }

            // Auto: try ByeDPI first; if unavailable/blocked, try WARP/SOCKS5 tunnel and cache decision
            var rBye = ProbeTelegramHostViaSocks("127.0.0.1", localSocksPort, host, host, 2200);
            if (rBye.ok)
            {
                _customRouteCache[host] = Tuple.Create(false, DateTime.UtcNow.AddMinutes(10));
                rBye.detail = "ByeDPI";
                return rBye;
            }

            if (!string.IsNullOrEmpty(_activeTgHost) && _activeTgPort > 0)
            {
                var rTun = ProbeTelegramHostViaSocks(_activeTgHost, _activeTgPort, host, host, 3000);
                if (rTun.ok)
                {
                    _customRouteCache[host] = Tuple.Create(true, DateTime.UtcNow.AddMinutes(10));
                    rTun.detail = "WARP/SOCKS5";
                    return rTun;
                }
                return rTun;
            }
            return rBye;
        }

        private static ProbeResult[] ProbeCustomDomains(int localSocksPort)
        {
            var targets = _customDomains.Take(12).ToArray();
            if (targets.Length == 0 || localSocksPort <= 0) return new ProbeResult[0];
            var tasks = targets.Select(h => Task.Run(() => ProbeCustomHost(h, localSocksPort))).ToArray();
            Task.WaitAll(tasks);
            return tasks.Select(t => t.Result).ToArray();
        }

        private static byte[] ReadExact(Stream s, int count)
        {
            var buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = s.Read(buf, off, count - off);
                if (n <= 0) throw new EndOfStreamException("Unexpected EOF");
                off += n;
            }
            return buf;
        }

        private static void AddTlsExt(List<byte> ext, ushort type, byte[] data)
        {
            ext.Add((byte)(type >> 8)); ext.Add((byte)(type & 0xFF));
            ext.Add((byte)(data.Length >> 8)); ext.Add((byte)(data.Length & 0xFF));
            ext.AddRange(data);
        }

        private static byte[] BuildTls13ClientHello(string host)
        {
            var rng = new Random(Guid.NewGuid().GetHashCode());
            var random32 = new byte[32];
            var sessionId = new byte[32];
            var keyShare = new byte[32];
            rng.NextBytes(random32);
            rng.NextBytes(sessionId);
            rng.NextBytes(keyShare);

            var ext = new List<byte>();

            // 1. SNI (0x0000)
            var hostBytes = Encoding.ASCII.GetBytes(host);
            var sni = new List<byte>();
            int sniListLen = hostBytes.Length + 3;
            sni.Add((byte)(sniListLen >> 8)); sni.Add((byte)(sniListLen & 0xFF));
            sni.Add(0x00);
            sni.Add((byte)(hostBytes.Length >> 8)); sni.Add((byte)(hostBytes.Length & 0xFF));
            sni.AddRange(hostBytes);
            AddTlsExt(ext, 0x0000, sni.ToArray());

            // 2. supported_groups (0x000a): x25519 (0x001d), secp256r1 (0x0017)
            AddTlsExt(ext, 0x000a, new byte[] { 0x00, 0x04, 0x00, 0x1d, 0x00, 0x17 });

            // 3. ec_point_formats (0x000b)
            AddTlsExt(ext, 0x000b, new byte[] { 0x01, 0x00 });

            // 4. signature_algorithms (0x000d)
            AddTlsExt(ext, 0x000d, new byte[] { 0x00, 0x08, 0x04, 0x03, 0x08, 0x04, 0x04, 0x01, 0x08, 0x05 });

            // 5. ALPN (0x0010): h2, http/1.1
            AddTlsExt(ext, 0x0010, new byte[] { 0x00, 0x0c, 0x02, 0x68, 0x32, 0x08, 0x68, 0x74, 0x74, 0x70, 0x2f, 0x31, 0x2e, 0x31 });

            // 6. supported_versions (0x002b): TLS 1.3 (0x0304), TLS 1.2 (0x0303)
            AddTlsExt(ext, 0x002b, new byte[] { 0x04, 0x03, 0x04, 0x03, 0x03 });

            // 7. key_share (0x0033): x25519 (0x001d, 32 bytes)
            var ks = new List<byte> { 0x00, 0x24, 0x00, 0x1d, 0x00, 0x20 };
            ks.AddRange(keyShare);
            AddTlsExt(ext, 0x0033, ks.ToArray());

            var chBody = new List<byte>();
            chBody.Add(0x03); chBody.Add(0x03); // legacy_version TLS 1.2
            chBody.AddRange(random32);
            chBody.Add((byte)sessionId.Length);
            chBody.AddRange(sessionId);
            // cipher_suites: TLS_AES_128_GCM_SHA256, TLS_AES_256_GCM_SHA384, TLS_CHACHA20_POLY1305_SHA256, ECDHE_ECDSA_AES128_GCM, ECDHE_RSA_AES128_GCM
            chBody.AddRange(new byte[] { 0x00, 0x0a, 0x13, 0x01, 0x13, 0x02, 0x13, 0x03, 0xc0, 0x2b, 0xc0, 0x2f });
            chBody.AddRange(new byte[] { 0x01, 0x00 }); // compression_methods: null
            chBody.Add((byte)(ext.Count >> 8)); chBody.Add((byte)(ext.Count & 0xFF));
            chBody.AddRange(ext);

            var hs = new List<byte>();
            hs.Add(0x01); // ClientHello
            int chLen = chBody.Count;
            hs.Add((byte)((chLen >> 16) & 0xFF));
            hs.Add((byte)((chLen >> 8) & 0xFF));
            hs.Add((byte)(chLen & 0xFF));
            hs.AddRange(chBody);

            var rec = new List<byte>();
            rec.Add(0x16); rec.Add(0x03); rec.Add(0x01); // TLS Handshake record
            rec.Add((byte)(hs.Count >> 8)); rec.Add((byte)(hs.Count & 0xFF));
            rec.AddRange(hs);
            return rec.ToArray();
        }

        private static ProbeResult ProbeTarget(int socksPort, string label, string host, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var ips = ResolveIpv4List(host);
                using (var tcp = OpenViaSocks5(socksPort, ips[0], 443, timeoutMs))
                {
                    tcp.ReceiveTimeout = timeoutMs;
                    tcp.SendTimeout = timeoutMs;
                    var stream = tcp.GetStream();
                    var hello = BuildTls13ClientHello(host);
                    stream.Write(hello, 0, hello.Length);
                    stream.Flush();
                    var hdr = ReadExact(stream, 5);
                    if (hdr[0] != 0x16)
                    {
                        throw new IOException("Unexpected TLS record type: 0x" + hdr[0].ToString("X2"));
                    }
                    int recLen = (hdr[3] << 8) | hdr[4];
                    if (recLen <= 0 || recLen > 16384)
                    {
                        throw new IOException("Bad TLS ServerHello length: " + recLen);
                    }
                    var body = ReadExact(stream, recLen);
                    if (body[0] != 0x02)
                    {
                        throw new IOException("Expected ServerHello, got 0x" + body[0].ToString("X2"));
                    }
                    sw.Stop();
                    return new ProbeResult { label = label, host = host, ok = true, ms = (int)sw.ElapsedMilliseconds, detail = "TLSv1.3" };
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new ProbeResult { label = label, host = host, ok = false, ms = (int)sw.ElapsedMilliseconds, detail = ex.InnerException != null ? ex.InnerException.Message : ex.Message };
            }
        }

        private static ProbeResult[] RunParallelProbes(int socksPort)
        {
            var tasks = TestTargets.Select(t => Task.Run(() => ProbeTarget(socksPort, t.Item1, t.Item2))).ToArray();
            Task.WaitAll(tasks);
            return tasks.Select(t => t.Result).ToArray();
        }

        private static Process SpawnCiadpi(int port, string[] extraArgs)
        {
            if (!File.Exists(CiadpiExe)) throw new FileNotFoundException("ciadpi.exe not found: " + CiadpiExe);
            var argList = new List<string> { "-i", "127.0.0.1", "-p", port.ToString() };
            argList.AddRange(extraArgs);
            var psi = new ProcessStartInfo
            {
                FileName = CiadpiExe,
                Arguments = string.Join(" ", argList),
                WorkingDirectory = Path.GetDirectoryName(CiadpiExe),
                CreateNoWindow = true,
                UseShellExecute = false
            };
            return Process.Start(psi);
        }

        private static int EnsureCiadpiAlive()
        {
            lock (CiadpiWatchLock)
            {
                if (_ciadpiProc != null && !_ciadpiProc.HasExited && _socksPort > 0)
                    return _socksPort;
                if (_activeArgs == null || _activeArgs.Length == 0)
                    return 0;
                StopCiadpi();
                int port = PickFreePort(18082);
                var proc = SpawnCiadpi(port, _activeArgs);
                if (WaitPort(port, 3500))
                {
                    _ciadpiProc = proc;
                    _socksPort = port;
                    Log("Auto-respawned ciadpi.exe on port " + port);
                    return port;
                }
                try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
                try { if (proc != null) proc.Dispose(); } catch { }
                return 0;
            }
        }

        private static void StopCiadpi()
        {
            if (_ciadpiProc != null)
            {
                try
                {
                    if (!_ciadpiProc.HasExited)
                    {
                        _ciadpiProc.Kill();
                        _ciadpiProc.WaitForExit(2000);
                    }
                }
                catch { }
                try { _ciadpiProc.Dispose(); } catch { }
                _ciadpiProc = null;
            }
            _socksPort = 0;
        }

        private static int EnsureHttpProxy()
        {
            if (_httpListener != null && _proxyPort > 0) return _proxyPort;
            int port = PickFreePort(18081);
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start(256);
            _httpListener = listener;
            _proxyPort = port;
            _proxyCts = new CancellationTokenSource();
            var ct = _proxyCts.Token;

            Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    TcpClient client = null;
                    try
                    {
                        client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        var _ = HandleConnectClientAsync(client, ct);
                    }
                    catch
                    {
                        if (client != null) try { client.Close(); } catch { }
                        if (ct.IsCancellationRequested) break;
                    }
                }
            }, ct);
            return port;
        }

        private static async Task HandleConnectClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                client.NoDelay = true;
                client.ReceiveBufferSize = 65536;
                client.SendBufferSize = 65536;
                var clientStream = client.GetStream();
                var headerBuf = new List<byte>(512);
                var tmpBuf = new byte[1024];
                while (headerBuf.Count < 16384)
                {
                    int n = await clientStream.ReadAsync(tmpBuf, 0, tmpBuf.Length, ct).ConfigureAwait(false);
                    if (n <= 0) return;
                    for (int i = 0; i < n; i++) headerBuf.Add(tmpBuf[i]);
                    int c = headerBuf.Count;
                    if (c >= 4 && headerBuf[c - 4] == 13 && headerBuf[c - 3] == 10 && headerBuf[c - 2] == 13 && headerBuf[c - 1] == 10)
                        break;
                }

                string reqText = Encoding.ASCII.GetString(headerBuf.ToArray());
                int nl = reqText.IndexOf('\n');
                string firstLine = (nl > 0 ? reqText.Substring(0, nl) : reqText).Trim();
                var parts = firstLine.Split(' ');
                if (parts.Length < 2 || !parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    var err = Encoding.ASCII.GetBytes("HTTP/1.1 405 Method Not Allowed\r\nConnection: close\r\n\r\n");
                    await clientStream.WriteAsync(err, 0, err.Length, ct).ConfigureAwait(false);
                    return;
                }

                string hostPort = parts[1];
                string host = hostPort;
                int port = 443;
                int colon = hostPort.LastIndexOf(':');
                if (colon > 0)
                {
                    host = hostPort.Substring(0, colon);
                    int.TryParse(hostPort.Substring(colon + 1), out port);
                }

                int sp = _socksPort;
                if (sp <= 0 || _ciadpiProc == null || _ciadpiProc.HasExited)
                {
                    sp = EnsureCiadpiAlive();
                }
                if (sp <= 0)
                {
                    var err = Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\n\r\n");
                    await clientStream.WriteAsync(err, 0, err.Length, ct).ConfigureAwait(false);
                    return;
                }

                TcpClient remote = null;
                bool failedConnect = false;
                try
                {
                    var ips = ResolveIpv4List(host);
                    Exception lastEx = null;
                    bool hasTunnel = !string.IsNullOrEmpty(_activeTgHost) && _activeTgPort > 0;
                    bool isTg = IsTelegramHost(host);
                    bool isCustom = !isTg && IsCustomHost(host);

                    bool useTunnel = false;
                    bool allowFallbackToTunnel = false;
                    if (isTg)
                    {
                        useTunnel = hasTunnel;
                    }
                    else if (isCustom)
                    {
                        if (_customRoute == "tunnel") useTunnel = hasTunnel;
                        else if (_customRoute == "auto")
                        {
                            Tuple<bool, DateTime> cachedRoute;
                            if (_customRouteCache.TryGetValue(host, out cachedRoute) && cachedRoute.Item2 > DateTime.UtcNow)
                                useTunnel = cachedRoute.Item1 && hasTunnel;
                            else
                                allowFallbackToTunnel = hasTunnel;
                        }
                    }

                    string sHost = useTunnel ? _activeTgHost : "127.0.0.1";
                    int sPort = useTunnel ? _activeTgPort : sp;
                    int sTimeout = useTunnel ? 5000 : (allowFallbackToTunnel ? 2200 : 2500);
                    foreach (var ip in ips.Take(3))
                    {
                        try
                        {
                            remote = await OpenViaSocks5ToAsync(sHost, sPort, ip, port, sTimeout, ct).ConfigureAwait(false);
                            break;
                        }
                        catch (Exception ex) { lastEx = ex; }
                    }
                    if (remote == null && !useTunnel && (_ciadpiProc == null || _ciadpiProc.HasExited))
                    {
                        int newSp = EnsureCiadpiAlive();
                        if (newSp > 0)
                        {
                            sPort = newSp;
                            foreach (var ip in ips.Take(2))
                            {
                                try
                                {
                                    remote = await OpenViaSocks5ToAsync(sHost, sPort, ip, port, sTimeout, ct).ConfigureAwait(false);
                                    break;
                                }
                                catch (Exception ex) { lastEx = ex; }
                            }
                        }
                    }
                    if (remote == null && useTunnel)
                    {
                        await Task.Delay(800, ct).ConfigureAwait(false);
                        foreach (var ip in ips.Take(3))
                        {
                            try
                            {
                                remote = await OpenViaSocks5ToAsync(sHost, sPort, ip, port, sTimeout, ct).ConfigureAwait(false);
                                break;
                            }
                            catch (Exception ex) { lastEx = ex; }
                        }
                    }
                    if (remote == null && allowFallbackToTunnel && hasTunnel)
                    {
                        foreach (var ip in ips.Take(3))
                        {
                            try
                            {
                                remote = await OpenViaSocks5ToAsync(_activeTgHost, _activeTgPort, ip, port, 6000, ct).ConfigureAwait(false);
                                _customRouteCache[host] = Tuple.Create(true, DateTime.UtcNow.AddMinutes(10));
                                break;
                            }
                            catch (Exception ex) { lastEx = ex; }
                        }
                    }
                    if (remote == null) throw lastEx ?? new IOException("No reachable IP");
                }
                catch
                {
                    failedConnect = true;
                }
                if (failedConnect)
                {
                    var err = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                    try { await clientStream.WriteAsync(err, 0, err.Length, ct).ConfigureAwait(false); } catch { }
                    return;
                }

                using (remote)
                {
                    remote.NoDelay = true;
                    remote.ReceiveBufferSize = 65536;
                    remote.SendBufferSize = 65536;
                    var okBytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    await clientStream.WriteAsync(okBytes, 0, okBytes.Length, ct).ConfigureAwait(false);
                    var remoteStream = remote.GetStream();

                    var t1 = Task.Run(async () =>
                    {
                        try
                        {
                            await clientStream.CopyToAsync(remoteStream, 65536, ct).ConfigureAwait(false);
                            try { remote.Client.Shutdown(SocketShutdown.Send); } catch { }
                        }
                        catch { }
                    }, ct);

                    var t2 = Task.Run(async () =>
                    {
                        try
                        {
                            await remoteStream.CopyToAsync(clientStream, 65536, ct).ConfigureAwait(false);
                            try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                        }
                        catch { }
                    }, ct);

                    await Task.WhenAll(t1, t2).ConfigureAwait(false);
                }
            }
        }

        private static Dictionary<string, object> StopAll()
        {
            lock (StateLock)
            {
                StopCiadpi();
                StopUsque();
                _activeTgHost = null;
                _activeTgPort = 0;
                if (_proxyCts != null) { try { _proxyCts.Cancel(); } catch { } _proxyCts = null; }
                if (_httpListener != null) { try { _httpListener.Stop(); } catch { } _httpListener = null; }
                _proxyPort = 0;
                return new Dictionary<string, object> { { "ok", true }, { "running", false } };
            }
        }

        private static Tuple<ProbeResult[], Tuple<int, int, int>> EvaluateStrategy(string[] args)
        {
            int testPort = PickFreePort(18083);
            Process proc = null;
            try
            {
                proc = SpawnCiadpi(testPort, args);
                if (!WaitPort(testPort, 3000)) return Tuple.Create(new ProbeResult[0], Tuple.Create(0, 0, -999999));

                var probes = RunParallelProbes(testPort);
                if (probes.Any(p => !p.ok) && args.Contains("-A"))
                {
                    probes = RunParallelProbes(testPort);
                }
                int passed = probes.Count(p => p.ok);
                int ggc = probes.Count(p => p.ok && p.host.Contains("sn-xapbiu"));
                int totalMs = probes.Where(p => p.ok).Sum(p => p.ms);
                return Tuple.Create(probes, Tuple.Create(passed, ggc, -totalMs));
            }
            finally
            {
                if (proc != null)
                {
                    try { if (!proc.HasExited) { proc.Kill(); proc.WaitForExit(2000); } } catch { }
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        private static int CompareScores(Tuple<int, int, int> a, Tuple<int, int, int> b)
        {
            int c1 = a.Item1.CompareTo(b.Item1);
            if (c1 != 0) return c1;
            int c2 = a.Item2.CompareTo(b.Item2);
            if (c2 != 0) return c2;
            return a.Item3.CompareTo(b.Item3);
        }

        private static void PrewarmDns()
        {
            var tasks = TestTargets.Select(t => Task.Run(() =>
            {
                try { ResolveIpv4List(t.Item2); } catch { }
            })).ToArray();
            Task.WaitAll(tasks);
        }

        private static Dictionary<string, object> Start(bool forceRetune)
        {
            lock (StateLock)
            {
                var ispTask = Task.Run(() => { try { EnsureIspDetected(); } catch { } });
                // Pre-warm DNS cache so every strategy gets an identical fair ping measurement
                PrewarmDns();

                var ordered = Strategies.ToList();
                string savedSid = null;
                if (File.Exists(SavedStrategyFile))
                {
                    try
                    {
                        var ser = new JavaScriptSerializer();
                        var saved = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(SavedStrategyFile, Encoding.UTF8));
                        object sidObj, verObj;
                        int savedVer = 0;
                        if (saved != null && saved.TryGetValue("ver", out verObj) && verObj != null)
                        {
                            int.TryParse(Convert.ToString(verObj), out savedVer);
                        }
                        if (saved != null && savedVer >= 2 && saved.TryGetValue("id", out sidObj) && sidObj != null)
                        {
                            savedSid = sidObj.ToString();
                            if (!forceRetune)
                            {
                                ordered = ordered.OrderBy(s => s.Id == savedSid ? 0 : 1).ToList();
                            }
                        }
                    }
                    catch { }
                }

                StrategyDef best = null;
                ProbeResult[] bestProbes = new ProbeResult[0];
                var bestScore = Tuple.Create(-1, -1, -999999);

                foreach (var s in ordered)
                {
                    Log("Testing strategy: " + s.Id);
                    var eval = EvaluateStrategy(s.Args);
                    int avgMs = eval.Item2.Item1 > 0 ? (-eval.Item2.Item3) / eval.Item2.Item1 : 0;
                    Log("Result " + s.Id + ": " + eval.Item2.Item1 + "/" + TestTargets.Length + " ggc=" + eval.Item2.Item2 + " avgMs=" + avgMs);
                    if (CompareScores(eval.Item2, bestScore) > 0)
                    {
                        bestScore = eval.Item2;
                        best = s;
                        bestProbes = eval.Item1;
                    }
                    // Fast-start: when not forced to retune, accept saved strategy as soon as it passes >= 8/9 and >= 1 GGC
                    if (!forceRetune && !string.IsNullOrEmpty(savedSid) && s.Id == savedSid &&
                        eval.Item2.Item1 >= TestTargets.Length - 1 && eval.Item2.Item2 >= 1)
                    {
                        Log("Fast-start: reused saved strategy " + s.Id + " without full scan");
                        break;
                    }
                }

                if (best == null)
                {
                    return new Dictionary<string, object> { { "ok", false }, { "error", "Не удалось запустить ciadpi.exe" } };
                }

                // Hot-swap ciadpi.exe so active HTTP proxy has zero 503 downtime during retune
                Process oldCiadpi = _ciadpiProc;
                int socksPort = PickFreePort(18082);
                Process newCiadpi = SpawnCiadpi(socksPort, best.Args);
                if (!WaitPort(socksPort, 4000))
                {
                    try { if (newCiadpi != null && !newCiadpi.HasExited) newCiadpi.Kill(); } catch { }
                    try { if (newCiadpi != null) newCiadpi.Dispose(); } catch { }
                    if (oldCiadpi == null || oldCiadpi.HasExited)
                    {
                        return new Dictionary<string, object> { { "ok", false }, { "error", "ciadpi.exe не открыл порт " + socksPort } };
                    }
                    // Keep old working ciadpi alive if new spawn unexpectedly failed
                    socksPort = _socksPort;
                    newCiadpi = oldCiadpi;
                    oldCiadpi = null;
                }

                _ciadpiProc = newCiadpi;
                _socksPort = socksPort;
                _activeArgs = best.Args;
                if (oldCiadpi != null && oldCiadpi != newCiadpi)
                {
                    try { if (!oldCiadpi.HasExited) { oldCiadpi.Kill(); oldCiadpi.WaitForExit(1500); } } catch { }
                    try { oldCiadpi.Dispose(); } catch { }
                }

                int proxyPort = EnsureHttpProxy();
                _strategyId = best.Id;
                _strategyTitle = best.Title;
                int bestAvgMs = bestScore.Item1 > 0 ? (-bestScore.Item3) / bestScore.Item1 : 0;

                try
                {
                    var ser = new JavaScriptSerializer();
                    File.WriteAllText(SavedStrategyFile, ser.Serialize(new Dictionary<string, object> {
                        { "ver", 2 }, { "id", best.Id }, { "title", best.Title }, { "passed", bestScore.Item1 }, { "avgMs", bestAvgMs }
                    }), Encoding.UTF8);
                }
                catch { }

                var domains = LoadDomains();
                var tgProbes = SetupBestTelegramTunnel(forceRetune);
                var customProbes = ProbeCustomDomains(socksPort);
                try { ispTask.Wait(2500); } catch { }
                var allProbes = bestProbes.Concat(tgProbes).ToArray();

                var vcStart = ReadVersionConfig();
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "running", true },
                    { "proxyPort", proxyPort },
                    { "socksPort", socksPort },
                    { "strategyId", best.Id },
                    { "strategyTitle", best.Title },
                    { "avgMs", bestAvgMs },
                    { "tgTunnelId", _tgTunnelId },
                    { "tgTunnelTitle", _tgTunnelTitle },
                    { "tgAvgMs", _tgAvgMs },
                    { "ispName", _ispName },
                    { "ispDomain", _ispDomain },
                    { "ispIcon", _ispIcon },
                    { "localVersion", vcStart.Item1 },
                    { "githubRepo", vcStart.Item2 },
                    { "probes", allProbes },
                    { "customProbes", customProbes },
                    { "customDomains", LoadCustomDomains() },
                    { "domains", domains }
                };
            }
        }

        private static Dictionary<string, object> CheckStatus()
        {
            lock (StateLock)
            {
                bool alive = _ciadpiProc != null && !_ciadpiProc.HasExited && _socksPort > 0;
                if (!alive) return new Dictionary<string, object> { { "ok", true }, { "running", false }, { "probes", new ProbeResult[0] }, { "customProbes", new ProbeResult[0] } };
                var domains = LoadDomains();
                var ytDc = RunParallelProbes(_socksPort);
                ProbeResult[] tgProbes;
                if (!_enableTelegram)
                {
                    tgProbes = SetupBestTelegramTunnel();
                }
                else if (!string.IsNullOrEmpty(_activeTgHost) && _activeTgPort > 0)
                {
                    tgProbes = RunTelegramProbes(_activeTgHost, _activeTgPort)
                        .Where(p => p.host == "web.telegram.org" || p.host == "t.me")
                        .ToArray();
                }
                else
                {
                    tgProbes = SetupBestTelegramTunnel();
                }
                var customProbes = ProbeCustomDomains(_socksPort);
                var probes = ytDc.Concat(tgProbes).ToArray();
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "running", true },
                    { "proxyPort", _proxyPort },
                    { "socksPort", _socksPort },
                    { "strategyId", _strategyId },
                    { "strategyTitle", _strategyTitle },
                    { "tgTunnelId", _tgTunnelId },
                    { "tgTunnelTitle", _tgTunnelTitle },
                    { "tgAvgMs", _tgAvgMs },
                    { "ispName", _ispName },
                    { "ispDomain", _ispDomain },
                    { "ispIcon", _ispIcon },
                    { "probes", probes },
                    { "customProbes", customProbes },
                    { "customDomains", LoadCustomDomains() },
                    { "domains", domains }
                };
            }
        }

        private static string ReadNativeMessage(Stream stdin)
        {
            var lenBuf = new byte[4];
            int off = 0;
            while (off < 4)
            {
                int n = stdin.Read(lenBuf, off, 4 - off);
                if (n <= 0) { Log("ReadNativeMessage EOF on len at off=" + off); return null; }
                off += n;
            }
            int msgLen = BitConverter.ToInt32(lenBuf, 0);
            if (msgLen <= 0 || msgLen > 1048576) { Log("ReadNativeMessage bad msgLen=" + msgLen + " hex=" + BitConverter.ToString(lenBuf)); return null; }
            var body = new byte[msgLen];
            off = 0;
            while (off < msgLen)
            {
                int n = stdin.Read(body, off, msgLen - off);
                if (n <= 0) { Log("ReadNativeMessage EOF on body at off=" + off + "/" + msgLen); return null; }
                off += n;
            }
            return Encoding.UTF8.GetString(body);
        }

        private static void WriteNativeMessage(Stream stdout, object payload)
        {
            var ser = new JavaScriptSerializer();
            var bytes = Encoding.UTF8.GetBytes(ser.Serialize(payload));
            var lenBytes = BitConverter.GetBytes(bytes.Length);
            stdout.Write(lenBytes, 0, 4);
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
        }

        private static void CleanupOldFiles()
        {
            try
            {
                string oldExe = Path.Combine(NativeDir, "native_host.old.exe");
                if (File.Exists(oldExe)) File.Delete(oldExe);
            }
            catch { }
        }

        private static string NormalizeRepoSlug(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            if (s.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) s = s.Substring(19);
            else if (s.StartsWith("http://github.com/", StringComparison.OrdinalIgnoreCase)) s = s.Substring(18);
            else if (s.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(15);
            if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            s = s.Trim('/');
            var parts = s.Split('/');
            if (parts.Length != 2) return "";
            foreach (var p in parts)
            {
                if (string.IsNullOrEmpty(p) || p.Contains("..")) return "";
                foreach (char ch in p)
                {
                    if (!(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.')) return "";
                }
            }
            return parts[0] + "/" + parts[1];
        }

        private static string NormalizeBranch(string raw)
        {
            string s = string.IsNullOrWhiteSpace(raw) ? "main" : raw.Trim();
            if (s.Contains("..")) return "main";
            return s;
        }

        private static Tuple<string, string, string> ReadVersionConfig()
        {
            string ver = FallbackAppVersion;
            string repo = "";
            string branch = "main";
            try
            {
                if (File.Exists(VersionFile))
                {
                    var ser = new JavaScriptSerializer();
                    var d = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(VersionFile, Encoding.UTF8));
                    if (d != null)
                    {
                        object v;
                        if (d.TryGetValue("version", out v) && v != null && !string.IsNullOrWhiteSpace(Convert.ToString(v)))
                            ver = Convert.ToString(v).Trim();
                        if (d.TryGetValue("repo", out v) && v != null)
                            repo = NormalizeRepoSlug(Convert.ToString(v));
                        if (d.TryGetValue("branch", out v) && v != null && !string.IsNullOrWhiteSpace(Convert.ToString(v)))
                            branch = NormalizeBranch(Convert.ToString(v));
                    }
                }
            }
            catch { }
            return Tuple.Create(ver, repo, branch);
        }

        private static void SaveVersionConfig(string ver, string repo, string branch)
        {
            try
            {
                var ser = new JavaScriptSerializer();
                File.WriteAllText(VersionFile, ser.Serialize(new Dictionary<string, object>
                {
                    { "version", string.IsNullOrEmpty(ver) ? FallbackAppVersion : ver },
                    { "repo", repo ?? "" },
                    { "branch", string.IsNullOrEmpty(branch) ? "main" : branch }
                }), Encoding.UTF8);
            }
            catch { }
        }

        private static int CompareSemVer(string a, string b)
        {
            var pa = (a ?? "0").Trim().TrimStart('v', 'V').Split('.');
            var pb = (b ?? "0").Trim().TrimStart('v', 'V').Split('.');
            int max = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < max; i++)
            {
                int va = 0, vb = 0;
                if (i < pa.Length) int.TryParse(pa[i], out va);
                if (i < pb.Length) int.TryParse(pb[i], out vb);
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }

        private static Dictionary<string, object> CheckGithubUpdate(string repoOverride, string branchOverride)
        {
            var cur = ReadVersionConfig();
            string repo = !string.IsNullOrWhiteSpace(repoOverride) ? NormalizeRepoSlug(repoOverride) : cur.Item2;
            string branch = !string.IsNullOrWhiteSpace(branchOverride) ? NormalizeBranch(branchOverride) : cur.Item3;
            if (!string.IsNullOrWhiteSpace(repoOverride) && repo != cur.Item2)
            {
                SaveVersionConfig(cur.Item1, repo, branch);
            }

            if (string.IsNullOrEmpty(repo))
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "hasRepo", false },
                    { "repo", "" },
                    { "branch", branch },
                    { "localVersion", cur.Item1 },
                    { "remoteVersion", null },
                    { "updateAvailable", false }
                };
            }

            string rawVer = HttpGetStringDirect("https://raw.githubusercontent.com/" + repo + "/" + branch + "/version.json?t=" + DateTime.UtcNow.Ticks, 6000);
            string remoteVer = null;
            if (!string.IsNullOrEmpty(rawVer))
            {
                try
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(rawVer);
                    object vo;
                    if (d != null && d.TryGetValue("version", out vo) && vo != null) remoteVer = Convert.ToString(vo).Trim();
                }
                catch { }
            }
            if (string.IsNullOrEmpty(remoteVer))
            {
                string rawMan = HttpGetStringDirect("https://raw.githubusercontent.com/" + repo + "/" + branch + "/chrome_extension/manifest.json?t=" + DateTime.UtcNow.Ticks, 6000);
                if (!string.IsNullOrEmpty(rawMan))
                {
                    try
                    {
                        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(rawMan);
                        object vo;
                        if (d != null && d.TryGetValue("version", out vo) && vo != null) remoteVer = Convert.ToString(vo).Trim();
                    }
                    catch { }
                }
            }

            if (string.IsNullOrEmpty(remoteVer))
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "hasRepo", true },
                    { "repo", repo },
                    { "branch", branch },
                    { "localVersion", cur.Item1 },
                    { "error", "Не удалось проверить GitHub (" + repo + ")" }
                };
            }

            bool avail = CompareSemVer(remoteVer, cur.Item1) > 0;
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "hasRepo", true },
                { "repo", repo },
                { "branch", branch },
                { "localVersion", cur.Item1 },
                { "remoteVersion", remoteVer },
                { "updateAvailable", avail }
            };
        }

        private static bool FilesDiffer(string a, string b)
        {
            if (!File.Exists(a) || !File.Exists(b)) return true;
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return true;
            return !File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
        }

        private static Dictionary<string, object> ApplyGithubUpdate(string repoOverride, string branchOverride)
        {
            var cur = ReadVersionConfig();
            string repo = !string.IsNullOrWhiteSpace(repoOverride) ? NormalizeRepoSlug(repoOverride) : cur.Item2;
            string branch = !string.IsNullOrWhiteSpace(branchOverride) ? NormalizeBranch(branchOverride) : cur.Item3;
            if (string.IsNullOrEmpty(repo))
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", "Не указан GitHub репозиторий (owner/repo)" } };
            }

            string tmpId = Guid.NewGuid().ToString("N");
            string zipPath = Path.Combine(Path.GetTempPath(), "renfix_" + tmpId + ".zip");
            string extDir = Path.Combine(Path.GetTempPath(), "renfix_" + tmpId);
            try
            {
                string url = "https://codeload.github.com/" + repo + "/zip/refs/heads/" + branch;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Proxy = null;
                req.Timeout = 30000;
                req.ReadWriteTimeout = 30000;
                req.UserAgent = "RenBrowserFix/1.5";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rs = resp.GetResponseStream())
                using (var fs = File.Create(zipPath))
                {
                    rs.CopyTo(fs);
                }

                ZipFile.ExtractToDirectory(zipPath, extDir);
                var subDirs = Directory.GetDirectories(extDir);
                string srcRoot = subDirs.Length == 1 ? subDirs[0] : extDir;

                var preserveRel = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "lists\\custom_domains.txt",
                    "chrome_extension\\native_host\\native_host.log",
                    "chrome_extension\\native_host\\best_ext_strategy.json",
                    "chrome_extension\\native_host\\best_tg_tunnel.json",
                    "chrome_extension\\native_host\\isp_cache.json",
                    "chrome_extension\\native_host\\native_host.old.exe",
                    "tg_tunnel\\usque\\config.json"
                };

                int copied = 0;
                foreach (var srcFile in Directory.GetFiles(srcRoot, "*", SearchOption.AllDirectories))
                {
                    string rel = srcFile.Substring(srcRoot.Length).TrimStart('\\', '/').Replace('/', '\\');
                    if (rel.StartsWith(".git\\", StringComparison.OrdinalIgnoreCase) || preserveRel.Contains(rel))
                        continue;

                    string dstFile = Path.Combine(RootDir, rel);
                    string dstParent = Path.GetDirectoryName(dstFile);
                    if (!Directory.Exists(dstParent)) Directory.CreateDirectory(dstParent);

                    if (rel.Equals("chrome_extension\\native_host\\native_host.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (FilesDiffer(srcFile, dstFile))
                        {
                            string oldExe = Path.Combine(NativeDir, "native_host.old.exe");
                            try { if (File.Exists(oldExe)) File.Delete(oldExe); } catch { }
                            if (File.Exists(dstFile)) File.Move(dstFile, oldExe);
                            File.Copy(srcFile, dstFile, true);
                            copied++;
                        }
                        continue;
                    }
                    if (rel.Equals("byedpi\\ciadpi.exe", StringComparison.OrdinalIgnoreCase) && FilesDiffer(srcFile, dstFile))
                    {
                        StopCiadpi();
                    }
                    if (rel.Equals("tg_tunnel\\usque\\usque.exe", StringComparison.OrdinalIgnoreCase) && FilesDiffer(srcFile, dstFile))
                    {
                        StopUsque();
                    }

                    File.Copy(srcFile, dstFile, true);
                    copied++;
                }

                var updatedCfg = ReadVersionConfig();
                if (string.IsNullOrEmpty(updatedCfg.Item2))
                {
                    SaveVersionConfig(updatedCfg.Item1, repo, branch);
                    updatedCfg = Tuple.Create(updatedCfg.Item1, repo, branch);
                }

                Log("Applied GitHub update from " + repo + "@" + branch + " (files=" + copied + ", ver=" + updatedCfg.Item1 + ")");
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "updated", true },
                    { "hasRepo", true },
                    { "repo", updatedCfg.Item2 },
                    { "branch", updatedCfg.Item3 },
                    { "localVersion", updatedCfg.Item1 },
                    { "remoteVersion", updatedCfg.Item1 },
                    { "updateAvailable", false },
                    { "filesCopied", copied },
                    { "reloadRequired", true }
                };
            }
            catch (Exception ex)
            {
                Log("ApplyGithubUpdate error: " + ex.Message);
                return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
            finally
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                try { if (Directory.Exists(extDir)) Directory.Delete(extDir, true); } catch { }
            }
        }

        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            CleanupOldFiles();
            Log("Standalone native_host.exe started");
            var ser = new JavaScriptSerializer();
            try
            {
                using (var stdin = Console.OpenStandardInput())
                using (var stdout = Console.OpenStandardOutput())
                {
                    while (true)
                    {
                        string raw = ReadNativeMessage(stdin);
                        if (raw == null) { Log("stdin EOF -> stopping"); break; }

                        Dictionary<string, object> msg = null;
                        Dictionary<string, object> resp;
                        object reqId = null;
                        try
                        {
                            msg = ser.Deserialize<Dictionary<string, object>>(raw);
                            if (msg != null) msg.TryGetValue("reqId", out reqId);
                            string action = msg != null && msg.ContainsKey("action") ? Convert.ToString(msg["action"]) : "";
                            string prevTgMode = _tgMode;
                            string prevTgProxy = (_tgProxyHost ?? "") + ":" + _tgProxyPort;
                            bool prevEnableTg = _enableTelegram;

                            if (msg != null && msg.ContainsKey("enableTelegramTunnel") && msg["enableTelegramTunnel"] != null)
                            {
                                bool et = true;
                                try { et = Convert.ToBoolean(msg["enableTelegramTunnel"]); }
                                catch { et = true; }
                                _enableTelegram = et;
                            }
                            if (msg != null && msg.ContainsKey("telegramProxy"))
                            {
                                SetTelegramProxy(Convert.ToString(msg["telegramProxy"]));
                            }
                            if (msg != null && msg.ContainsKey("dnsMode") && msg["dnsMode"] != null)
                            {
                                string nm = Convert.ToString(msg["dnsMode"]).Trim().ToLowerInvariant();
                                if (nm != _dnsMode && !string.IsNullOrEmpty(nm)) { _dnsMode = nm; DnsCache.Clear(); StaleDnsCache.Clear(); }
                            }
                            if (msg != null && msg.ContainsKey("tgMode") && msg["tgMode"] != null)
                            {
                                string tm = Convert.ToString(msg["tgMode"]).Trim().ToLowerInvariant();
                                if (!string.IsNullOrEmpty(tm)) _tgMode = tm;
                            }
                            if (msg != null && msg.ContainsKey("customRoute") && msg["customRoute"] != null)
                            {
                                string cr = Convert.ToString(msg["customRoute"]).Trim().ToLowerInvariant();
                                if (cr != _customRoute && !string.IsNullOrEmpty(cr)) { _customRoute = cr; _customRouteCache.Clear(); }
                            }
                            if (msg != null && msg.ContainsKey("customDomains") && msg["customDomains"] != null)
                            {
                                var arr = msg["customDomains"] as System.Collections.ArrayList;
                                if (arr != null)
                                {
                                    SaveCustomDomains(arr.Cast<object>().Select(x => Convert.ToString(x)).ToArray());
                                }
                            }

                            string githubRepo = msg != null && msg.ContainsKey("githubRepo") && msg["githubRepo"] != null ? Convert.ToString(msg["githubRepo"]) : null;
                            string githubBranch = msg != null && msg.ContainsKey("githubBranch") && msg["githubBranch"] != null ? Convert.ToString(msg["githubBranch"]) : null;

                            if (action == "start") resp = Start(false);
                            else if (action == "retune") resp = Start(true);
                            else if (action == "stop") resp = StopAll();
                            else if (action == "check") resp = CheckStatus();
                            else if (action == "check_update") resp = CheckGithubUpdate(githubRepo, githubBranch);
                            else if (action == "apply_update") resp = ApplyGithubUpdate(githubRepo, githubBranch);
                            else if (action == "set_tg_proxy" || action == "apply_settings")
                            {
                                if (githubRepo != null)
                                {
                                    var vc = ReadVersionConfig();
                                    string cleanRepo = NormalizeRepoSlug(githubRepo);
                                    if (cleanRepo != vc.Item2 || (!string.IsNullOrWhiteSpace(githubBranch) && NormalizeBranch(githubBranch) != vc.Item3))
                                    {
                                        SaveVersionConfig(vc.Item1, cleanRepo, string.IsNullOrWhiteSpace(githubBranch) ? vc.Item3 : NormalizeBranch(githubBranch));
                                    }
                                }
                                lock (StateLock)
                                {
                                    bool alive = _ciadpiProc != null && !_ciadpiProc.HasExited && _socksPort > 0;
                                    if (!alive)
                                    {
                                        resp = new Dictionary<string, object>
                                        {
                                            { "ok", true }, { "running", false },
                                            { "customDomains", LoadCustomDomains() }, { "domains", LoadDomains() },
                                            { "customProbes", new ProbeResult[0] }
                                        };
                                    }
                                    else
                                    {
                                        var domains = LoadDomains();
                                        var ytDc = RunParallelProbes(_socksPort);
                                        string newTgProxy = (_tgProxyHost ?? "") + ":" + _tgProxyPort;
                                        ProbeResult[] tgProbes;
                                        if (!_enableTelegram || prevEnableTg != _enableTelegram || action == "set_tg_proxy" || prevTgMode != _tgMode || prevTgProxy != newTgProxy || _activeTgPort == 0)
                                        {
                                            tgProbes = SetupBestTelegramTunnel();
                                        }
                                        else
                                        {
                                            tgProbes = !string.IsNullOrEmpty(_activeTgHost) && _activeTgPort > 0
                                                ? RunTelegramProbes(_activeTgHost, _activeTgPort).Where(p => p.host == "web.telegram.org" || p.host == "t.me").ToArray()
                                                : new ProbeResult[0];
                                        }
                                        var customProbes = ProbeCustomDomains(_socksPort);
                                        resp = new Dictionary<string, object>
                                        {
                                            { "ok", true }, { "running", true }, { "proxyPort", _proxyPort }, { "socksPort", _socksPort },
                                            { "strategyId", _strategyId }, { "strategyTitle", _strategyTitle },
                                            { "tgTunnelId", _tgTunnelId }, { "tgTunnelTitle", _tgTunnelTitle }, { "tgAvgMs", _tgAvgMs },
                                            { "ispName", _ispName }, { "ispDomain", _ispDomain }, { "ispIcon", _ispIcon },
                                            { "probes", ytDc.Concat(tgProbes).ToArray() },
                                            { "customProbes", customProbes },
                                            { "customDomains", LoadCustomDomains() },
                                            { "domains", domains }
                                        };
                                    }
                                }
                            }
                            else if (action == "ping")
                            {
                                bool alive = _ciadpiProc != null && !_ciadpiProc.HasExited && _socksPort > 0;
                                var vcPing = ReadVersionConfig();
                                resp = new Dictionary<string, object>
                                {
                                    { "ok", true }, { "pong", true }, { "running", alive },
                                    { "proxyPort", _proxyPort }, { "strategyId", _strategyId }, { "strategyTitle", _strategyTitle },
                                    { "localVersion", vcPing.Item1 }, { "githubRepo", vcPing.Item2 }
                                };
                            }
                            else resp = new Dictionary<string, object> { { "ok", false }, { "error", "Unknown action: " + action } };
                        }
                        catch (Exception ex)
                        {
                            Log("Error: " + ex.Message);
                            resp = new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
                        }

                        if (reqId != null) resp["reqId"] = reqId;
                        WriteNativeMessage(stdout, resp);
                    }
                }
            }
            finally
            {
                StopAll();
                Log("Standalone native_host.exe exited cleanly");
            }
            return 0;
        }
    }
}
