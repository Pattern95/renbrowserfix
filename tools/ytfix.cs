using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace YouTubeFixCli
{
    internal sealed class ProbeResult
    {
        public string Label;
        public string Host;
        public string Ip;
        public bool Ok;
        public int Ms;
        public string Detail;
    }

    internal static class Program
    {
        private const string ZapretVersion = "v72.13";
        private static readonly string ToolsDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        private static readonly string RootDir = Directory.GetParent(ToolsDir).FullName;
        private static readonly string ZapretDir = Path.Combine(RootDir, "zapret");
        private static readonly string ZapretBinDir = Path.Combine(ZapretDir, "bin");
        private static readonly string ZapretFakeDir = Path.Combine(ZapretDir, "files", "fake");
        private static readonly string WinwsExe = Path.Combine(ZapretBinDir, "winws.exe");
        private static readonly string BestJsonFile = Path.Combine(ZapretDir, "best_strategy.json");
        private static readonly string CiadpiExe = Path.Combine(RootDir, "byedpi", "ciadpi.exe");
        private static readonly string UsqueExe = Path.Combine(RootDir, "tg_tunnel", "usque", "usque.exe");
        private static readonly string UsqueConfig = Path.Combine(RootDir, "tg_tunnel", "usque", "config.json");
        private static readonly string ListsDir = Path.Combine(RootDir, "lists");
        private static readonly string HostListFile = Path.Combine(ListsDir, "youtube_domains.txt");
        private static readonly string DiscordListFile = Path.Combine(ListsDir, "discord_domains.txt");
        private static readonly string TelegramListFile = Path.Combine(ListsDir, "telegram_domains.txt");
        private static readonly string CombinedHostListFile = Path.Combine(ListsDir, "_all_domains.txt");
        private static readonly string GgcIpsetFile = Path.Combine(ListsDir, "goodline_ggc_ips.txt");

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

        private static readonly ConcurrentDictionary<string, Tuple<string[], DateTime>> DnsCache =
            new ConcurrentDictionary<string, Tuple<string[], DateTime>>(StringComparer.OrdinalIgnoreCase);

        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        private delegate bool ConsoleCtrlDelegate(int ctrlType);

        [DllImport("kernel32.dll")]
        private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handler, bool add);

        private static ConsoleCtrlDelegate _ctrlHandler;

        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;

            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "diag";
            if (cmd == "diag") return RunDiag();
            if (cmd == "install-ext") return RunInstallExt();
            if (cmd == "setup-zapret") return RunSetupZapret();
            if (cmd == "find-zapret") return RunFindZapret();
            if (cmd == "start-zapret") return RunStartZapret();
            if (cmd == "proxy")
            {
                string mode = "windows";
                for (int i = 1; i < args.Length - 1; i++)
                {
                    if (args[i] == "--mode") mode = args[i + 1].ToLowerInvariant();
                }
                return RunProxy(mode);
            }

            Console.WriteLine("Usage: ytfix.exe [diag|setup-zapret|find-zapret|start-zapret|proxy --mode windows|browser]");
            return 1;
        }

        private static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static string[] LoadDomains()
        {
            try
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in new[] { HostListFile, DiscordListFile, TelegramListFile })
                {
                    if (!File.Exists(path)) continue;
                    foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        var d = line.Trim().ToLowerInvariant();
                        if (!string.IsNullOrEmpty(d) && !d.StartsWith("#")) set.Add(d);
                    }
                }
                if (set.Count > 0) return set.ToArray();
            }
            catch { }
            return new[] { "youtube.com", "googlevideo.com", "ytimg.com", "ggpht.com", "youtu.be", "youtubei.googleapis.com", "discord.com", "gateway.discord.gg", "cdn.discordapp.com", "web.telegram.org", "t.me" };
        }

        private static void WriteCombinedHostList()
        {
            File.WriteAllLines(CombinedHostListFile, LoadDomains(), new UTF8Encoding(false));
        }

        private static string[] QueryUdpA(string host, string dnsServer, int timeoutMs = 1500)
        {
            try
            {
                var labels = host.Trim('.').Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (labels.Length == 0) return new string[0];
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
                        if (resp.Length < 12 || resp[0] != txid[0] || resp[1] != txid[1]) return new string[0];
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
                            else { while (idx < resp.Length && resp[idx] != 0) idx += 1 + resp[idx]; idx++; }
                            if (idx + 10 > resp.Length) break;
                            int rtype = (resp[idx] << 8) | resp[idx + 1];
                            int rdlen = (resp[idx + 8] << 8) | resp[idx + 9];
                            idx += 10;
                            if (rtype == 1 && rdlen == 4 && idx + 4 <= resp.Length)
                                ips.Add(new IPAddress(new[] { resp[idx], resp[idx + 1], resp[idx + 2], resp[idx + 3] }).ToString());
                            idx += rdlen;
                        }
                        return ips.ToArray();
                    }
                }
            }
            catch { return new string[0]; }
        }

        private static string[] ResolveIpv4Reliable(string host)
        {
            IPAddress parsed;
            if (IPAddress.TryParse(host, out parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
                return new[] { host };

            Tuple<string[], DateTime> cached;
            if (DnsCache.TryGetValue(host, out cached) && cached.Item2 > DateTime.UtcNow)
                return cached.Item1;

            var ips = QueryUdpA(host, "8.8.8.8");
            if (ips.Length == 0) ips = QueryUdpA(host, "1.1.1.1");
            if (ips.Length == 0)
            {
                ips = Dns.GetHostAddresses(host)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.ToString())
                    .ToArray();
            }
            if (ips.Length == 0) throw new Exception("DNS resolve failed for " + host);
            DnsCache[host] = Tuple.Create(ips, DateTime.UtcNow.AddSeconds(180));
            return ips;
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
            var hostBytes = Encoding.ASCII.GetBytes(host);
            var sni = new List<byte>();
            int sniListLen = hostBytes.Length + 3;
            sni.Add((byte)(sniListLen >> 8)); sni.Add((byte)(sniListLen & 0xFF));
            sni.Add(0x00);
            sni.Add((byte)(hostBytes.Length >> 8)); sni.Add((byte)(hostBytes.Length & 0xFF));
            sni.AddRange(hostBytes);
            AddTlsExt(ext, 0x0000, sni.ToArray());
            AddTlsExt(ext, 0x000a, new byte[] { 0x00, 0x04, 0x00, 0x1d, 0x00, 0x17 });
            AddTlsExt(ext, 0x000b, new byte[] { 0x01, 0x00 });
            AddTlsExt(ext, 0x000d, new byte[] { 0x00, 0x08, 0x04, 0x03, 0x08, 0x04, 0x04, 0x01, 0x08, 0x05 });
            AddTlsExt(ext, 0x0010, new byte[] { 0x00, 0x0c, 0x02, 0x68, 0x32, 0x08, 0x68, 0x74, 0x74, 0x70, 0x2f, 0x31, 0x2e, 0x31 });
            AddTlsExt(ext, 0x002b, new byte[] { 0x04, 0x03, 0x04, 0x03, 0x03 });
            var ks = new List<byte> { 0x00, 0x24, 0x00, 0x1d, 0x00, 0x20 };
            ks.AddRange(keyShare);
            AddTlsExt(ext, 0x0033, ks.ToArray());

            var chBody = new List<byte>();
            chBody.Add(0x03); chBody.Add(0x03);
            chBody.AddRange(random32);
            chBody.Add((byte)sessionId.Length);
            chBody.AddRange(sessionId);
            chBody.AddRange(new byte[] { 0x00, 0x0a, 0x13, 0x01, 0x13, 0x02, 0x13, 0x03, 0xc0, 0x2b, 0xc0, 0x2f });
            chBody.AddRange(new byte[] { 0x01, 0x00 });
            chBody.Add((byte)(ext.Count >> 8)); chBody.Add((byte)(ext.Count & 0xFF));
            chBody.AddRange(ext);

            var hs = new List<byte> { 0x01 };
            int chLen = chBody.Count;
            hs.Add((byte)((chLen >> 16) & 0xFF));
            hs.Add((byte)((chLen >> 8) & 0xFF));
            hs.Add((byte)(chLen & 0xFF));
            hs.AddRange(chBody);

            var rec = new List<byte> { 0x16, 0x03, 0x01, (byte)(hs.Count >> 8), (byte)(hs.Count & 0xFF) };
            rec.AddRange(hs);
            return rec.ToArray();
        }

        private static byte[] ReadExact(Stream s, int count)
        {
            var buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = s.Read(buf, off, count - off);
                if (n <= 0) throw new EndOfStreamException("EOF");
                off += n;
            }
            return buf;
        }

        private static ProbeResult ProbeDirectTls13(string label, string host, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            string ip = null;
            try
            {
                try
                {
                    var addrs = Dns.GetHostAddresses(host).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();
                    if (addrs.Length == 0) throw new Exception("No A record");
                    ip = addrs[0].ToString();
                }
                catch (Exception dnsEx)
                {
                    var g = QueryUdpA(host, "8.8.8.8");
                    sw.Stop();
                    if (g.Length > 0)
                        return new ProbeResult { Label = label, Host = host, Ok = false, Ms = (int)sw.ElapsedMilliseconds, Detail = "System DNS failed (" + dnsEx.Message + "), 8.8.8.8 OK -> check IPv6 DNS!" };
                    throw;
                }

                using (var tcp = new TcpClient())
                {
                    tcp.ReceiveTimeout = timeoutMs;
                    tcp.SendTimeout = timeoutMs;
                    var ar = tcp.BeginConnect(ip, 443, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TimeoutException("TCP connect timed out");
                    tcp.EndConnect(ar);
                    var stream = tcp.GetStream();
                    var hello = BuildTls13ClientHello(host);
                    stream.Write(hello, 0, hello.Length);
                    stream.Flush();
                    var hdr = ReadExact(stream, 5);
                    if (hdr[0] != 0x16) throw new IOException("TLS record 0x" + hdr[0].ToString("X2"));
                    sw.Stop();
                    return new ProbeResult { Label = label, Host = host, Ip = ip, Ok = true, Ms = (int)sw.ElapsedMilliseconds, Detail = "TLSv1.3" };
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new ProbeResult { Label = label, Host = host, Ip = ip, Ok = false, Ms = (int)sw.ElapsedMilliseconds, Detail = ex.Message };
            }
        }

        private static Tuple<bool, string> ProbeYoutubeHttp()
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("https://www.youtube.com/generate_204");
                req.Timeout = 5000;
                req.UserAgent = "Mozilla/5.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    sw.Stop();
                    int code = (int)resp.StatusCode;
                    return Tuple.Create(code == 200 || code == 204, "HTTP " + code + " (" + sw.ElapsedMilliseconds + " ms)");
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                return Tuple.Create(false, ex.Message);
            }
        }

        private static int PrintSuite(ProbeResult[] results)
        {
            int ok = 0;
            foreach (var r in results)
            {
                if (r.Ok) ok++;
                string tag = r.Ok ? "OK  " : "FAIL";
                string ipPart = string.IsNullOrEmpty(r.Ip) ? "" : " (" + r.Ip + ")";
                Console.WriteLine(string.Format("  [{0}] {1,-17} {2}{3} -> {4} ms | {5}", tag, r.Label, r.Host, ipPart, r.Ms, r.Detail));
            }
            return ok;
        }

        private static int RunInstallExt()
        {
            string extDir = Path.Combine(RootDir, "chrome_extension");
            string nativeDir = Path.Combine(extDir, "native_host");
            string hostExe = Path.Combine(nativeDir, "native_host.exe");
            string manifestPath = Path.Combine(nativeDir, "com.youtubefix.goodline.json");
            string extManifestPath = Path.Combine(extDir, "manifest.json");
            const string hostName = "com.youtubefix.goodline";
            string extId = "hkkhmjggilplpjbffojbgohhchgapofj";

            if (!File.Exists(hostExe))
            {
                Console.WriteLine("[ERROR] Not found: " + hostExe);
                return 1;
            }
            if (!File.Exists(CiadpiExe))
            {
                Console.WriteLine("[ERROR] Not found: " + CiadpiExe);
                return 1;
            }

            try
            {
                // Compute exact Extension ID from manifest.json "key" if present
                if (File.Exists(extManifestPath))
                {
                    var serRead = new JavaScriptSerializer();
                    var m = serRead.Deserialize<Dictionary<string, object>>(File.ReadAllText(extManifestPath, Encoding.UTF8));
                    if (m != null && m.ContainsKey("key") && m["key"] != null)
                    {
                        byte[] der = Convert.FromBase64String(m["key"].ToString());
                        using (var sha = SHA256.Create())
                        {
                            byte[] hash = sha.ComputeHash(der);
                            var sb = new StringBuilder(32);
                            for (int i = 0; i < 16; i++)
                            {
                                sb.Append((char)('a' + ((hash[i] >> 4) & 0xF)));
                                sb.Append((char)('a' + (hash[i] & 0xF)));
                            }
                            extId = sb.ToString();
                        }
                    }
                }

                var ser = new JavaScriptSerializer();
                var hostManifest = new Dictionary<string, object>
                {
                    { "name", hostName },
                    { "description", "YouTube Fix Goodline Isolated DPI Bypass Host" },
                    { "path", hostExe },
                    { "type", "stdio" },
                    { "allowed_origins", new[] { "chrome-extension://" + extId + "/" } }
                };
                File.WriteAllText(manifestPath, ser.Serialize(hostManifest), new UTF8Encoding(false));

                string[] regPaths = new[]
                {
                    @"Software\Google\Chrome\NativeMessagingHosts\" + hostName,
                    @"Software\WOW6432Node\Google\Chrome\NativeMessagingHosts\" + hostName,
                    @"Software\Microsoft\Edge\NativeMessagingHosts\" + hostName,
                    @"Software\Chromium\NativeMessagingHosts\" + hostName,
                    @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + hostName,
                    @"Software\Vivaldi\NativeMessagingHosts\" + hostName,
                    @"Software\Yandex\YandexBrowser\NativeMessagingHosts\" + hostName
                };

                foreach (var rp in regPaths)
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(rp))
                    {
                        if (key == null) throw new Exception("Cannot create HKCU\\" + rp);
                        key.SetValue("", manifestPath, RegistryValueKind.String);
                    }
                }

                // Verify Chrome registry entry
                using (var v = Registry.CurrentUser.OpenSubKey(@"Software\Google\Chrome\NativeMessagingHosts\" + hostName, false))
                {
                    string val = v != null ? v.GetValue("") as string : null;
                    if (!string.Equals(val, manifestPath, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Registry verification failed!");
                }

                Console.WriteLine("[OK] Native Messaging Host registered successfully!");
                Console.WriteLine("[OK] Host EXE:     " + hostExe);
                Console.WriteLine("[OK] Manifest:     " + manifestPath);
                Console.WriteLine("[OK] Extension ID: " + extId);
                Console.WriteLine();
                Console.WriteLine("===================================================================");
                Console.WriteLine(" 1. Open Chrome: chrome://extensions/");
                Console.WriteLine(" 2. Turn ON Developer mode (top-right).");
                Console.WriteLine(" 3. Click Load unpacked -> select:");
                Console.WriteLine("    " + extDir);
                Console.WriteLine("===================================================================");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Registration failed: " + ex.Message);
                return 1;
            }
        }

        private static int RunDiag()
        {
            Console.WriteLine("Goodline YouTube connectivity check (direct, TLS 1.3):");
            var activeProcs = new List<string>();
            foreach (var pname in new[] { "winws", "ciadpi", "native_host" })
            {
                var ps = Process.GetProcessesByName(pname);
                if (ps.Length > 0) activeProcs.Add(pname + " (" + string.Join(",", ps.Select(p => p.Id.ToString()).ToArray()) + ")");
            }
            Console.WriteLine("Running bypass processes: " + (activeProcs.Count > 0 ? string.Join("; ", activeProcs.ToArray()) : "none"));

            var res = TestTargets.Select(t => ProbeDirectTls13(t.Item1, t.Item2)).ToArray();
            int ok = PrintSuite(res);
            var http = ProbeYoutubeHttp();
            Console.WriteLine(string.Format("  [{0}] {1,-17} www.youtube.com/generate_204 -> {2}", http.Item1 ? "OK  " : "FAIL", "HTTP check", http.Item2));
            Console.WriteLine(string.Format("Summary: {0}/{1} TLS probes passed.", ok, res.Length));
            return 0;
        }

        private static int RunSetupZapret()
        {
            string zipName = "zapret-" + ZapretVersion + ".zip";
            string baseUrl = "https://github.com/bol-van/zapret/releases/download/" + ZapretVersion;
            if (File.Exists(WinwsExe) && File.Exists(Path.Combine(ZapretBinDir, "WinDivert64.sys")) && File.Exists(Path.Combine(ZapretFakeDir, "tls_clienthello_www_google_com.bin")))
            {
                Console.WriteLine("[OK] Zapret already installed at " + ZapretBinDir);
                return 0;
            }

            string cacheDir = Path.Combine(RootDir, "_downloads");
            Directory.CreateDirectory(cacheDir);
            string sumsPath = Path.Combine(cacheDir, "sha256sum.txt");
            string zipPath = Path.Combine(cacheDir, zipName);
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "Mozilla/5.0");
                    Console.WriteLine("Downloading " + ZapretVersion + " checksums and archive...");
                    wc.DownloadFile(baseUrl + "/sha256sum.txt", sumsPath);
                    wc.DownloadFile(baseUrl + "/" + zipName, zipPath);
                }

                string digest;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(zipPath))
                {
                    digest = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                }

                string sumsText = File.ReadAllText(sumsPath, Encoding.UTF8).ToLowerInvariant();
                bool verified = sumsText.Split('\n').Any(line =>
                {
                    var parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    return parts.Length >= 2 && parts[0] == digest && parts[parts.Length - 1].Contains(zipName.ToLowerInvariant());
                });
                if (!verified) throw new Exception("SHA256 mismatch: " + digest);
                Console.WriteLine("[OK] SHA256 verified: " + digest);

                Directory.CreateDirectory(ZapretBinDir);
                Directory.CreateDirectory(ZapretFakeDir);
                var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "winws.exe", "windivert.dll", "windivert64.sys", "cygwin1.dll" };
                int fakeCount = 0;

                using (var z = ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in z.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string low = entry.FullName.ToLowerInvariant();
                        if (wanted.Contains(entry.Name) && (low.Contains("x86_64") || low.Contains("win64") || low.Contains("windows")))
                        {
                            if (low.Contains("x86") && !low.Contains("x86_64")) continue;
                            string dst = Path.Combine(ZapretBinDir, entry.Name);
                            entry.ExtractToFile(dst, true);
                            Console.WriteLine("  -> " + dst);
                        }
                        else if (low.Contains("/files/fake/") && low.EndsWith(".bin"))
                        {
                            entry.ExtractToFile(Path.Combine(ZapretFakeDir, entry.Name), true);
                            fakeCount++;
                        }
                    }
                }
                Console.WriteLine("[OK] Extracted Zapret binaries and " + fakeCount + " fake payloads.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ERROR] Zapret setup failed: " + ex.Message);
                return 1;
            }
            finally
            {
                try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true); } catch { }
            }
        }

        private static void StopExistingZapret()
        {
            foreach (var pname in new[] { "winws", "winws_test" })
            {
                foreach (var p in Process.GetProcessesByName(pname))
                {
                    try { p.Kill(); p.WaitForExit(1500); } catch { }
                }
            }
            Thread.Sleep(300);
            foreach (var svc in new[] { "WinDivert", "WinDivert14", "zapret" })
            {
                RunQuiet("sc", "stop " + svc);
                RunQuiet("sc", "delete " + svc);
            }
            Thread.Sleep(400);
        }

        private static void RunQuiet(string exe, string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo
                {
                    FileName = exe, Arguments = args, CreateNoWindow = true, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true
                });
                if (p != null) p.WaitForExit(3000);
            }
            catch { }
        }

        private static List<Tuple<string, string[]>> BuildZapretStrategies()
        {
            WriteCombinedHostList();
            string hl = @"lists\_all_domains.txt";
            string ggc = @"lists\goodline_ggc_ips.txt";
            string ftls = @"zapret\files\fake\tls_clienthello_www_google_com.bin";
            string fquic = @"zapret\files\fake\quic_initial_www_google_com.bin";
            string[] quic = new[] {
                "--new", "--filter-udp=443", "--hostlist=" + hl, "--ipset-exclude=" + ggc,
                "--dpi-desync=fake", "--dpi-desync-repeats=6", "--dpi-desync-fake-quic=" + fquic,
                "--new", "--filter-udp=50000-50100", "--filter-l7=discord,stun",
                "--dpi-desync=fake", "--dpi-desync-repeats=6"
            };

            Func<string[], string[]> withQuic = a => a.Concat(quic).ToArray();
            return new List<Tuple<string, string[]>>
            {
                Tuple.Create("split_profile_ggc_multisplit_ext_fake_badseq", withQuic(new[] {
                    "--filter-tcp=443", "--ipset=" + ggc, "--dpi-desync=multisplit", "--dpi-desync-split-pos=1,sniext+1",
                    "--new", "--filter-tcp=443", "--hostlist=" + hl, "--ipset-exclude=" + ggc,
                    "--dpi-desync=fake,multisplit", "--dpi-desync-split-seqovl=681", "--dpi-desync-split-pos=1",
                    "--dpi-desync-fooling=badseq", "--dpi-desync-repeats=6",
                    "--dpi-desync-fake-tls=" + ftls, "--dpi-desync-split-seqovl-pattern=" + ftls
                })),
                Tuple.Create("split_profile_ggc_direct_ext_fake_badseq", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--ipset-exclude=" + ggc,
                    "--dpi-desync=fake,multisplit", "--dpi-desync-split-seqovl=681", "--dpi-desync-split-pos=1",
                    "--dpi-desync-fooling=badseq", "--dpi-desync-repeats=6",
                    "--dpi-desync-fake-tls=" + ftls, "--dpi-desync-split-seqovl-pattern=" + ftls
                })),
                Tuple.Create("pure_multisplit_seqovl_all", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=multisplit",
                    "--dpi-desync-split-seqovl=681", "--dpi-desync-split-pos=1", "--dpi-desync-split-seqovl-pattern=" + ftls
                })),
                Tuple.Create("fake_multisplit_ttl3_before_ggc", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=fake,multisplit",
                    "--dpi-desync-split-pos=1,sniext+1", "--dpi-desync-ttl=3", "--dpi-desync-repeats=4", "--dpi-desync-fake-tls=" + ftls
                })),
                Tuple.Create("fake_multisplit_ttl4_before_ggc", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=fake,multisplit",
                    "--dpi-desync-split-pos=1,sniext+1", "--dpi-desync-ttl=4", "--dpi-desync-repeats=4", "--dpi-desync-fake-tls=" + ftls
                })),
                Tuple.Create("fake_multisplit_autottl_badseq", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=fake,multisplit",
                    "--dpi-desync-split-pos=1,sniext+1", "--dpi-desync-autottl=2:3-5", "--dpi-desync-fooling=badseq",
                    "--dpi-desync-repeats=6", "--dpi-desync-fake-tls=" + ftls
                })),
                Tuple.Create("fakedsplit_ts_badseq", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=fake,fakedsplit",
                    "--dpi-desync-split-pos=1,sniext+1", "--dpi-desync-fooling=ts,badseq", "--dpi-desync-repeats=6", "--dpi-desync-fake-tls=" + ftls
                })),
                Tuple.Create("disorder2_sniext", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=disorder2", "--dpi-desync-split-pos=1,sniext+1"
                })),
                Tuple.Create("fake_badsum_split2", withQuic(new[] {
                    "--filter-tcp=443", "--hostlist=" + hl, "--dpi-desync=fake,split2",
                    "--dpi-desync-split-pos=2,sniext+1", "--dpi-desync-fooling=badsum", "--dpi-desync-repeats=4", "--dpi-desync-fake-tls=" + ftls
                }))
            };
        }

        private static int RunFindZapret()
        {
            if (!IsAdmin()) { Console.WriteLine("[ERROR] Run as Administrator."); return 1; }
            if (!File.Exists(WinwsExe)) { Console.WriteLine("[ERROR] winws.exe missing. Run setup-zapret first."); return 1; }

            Console.WriteLine("Stopping any running winws.exe / WinDivert...");
            StopExistingZapret();

            Console.WriteLine("\n=== Baseline (NO winws.exe) ===");
            var baseRes = TestTargets.Select(t => ProbeDirectTls13(t.Item1, t.Item2)).ToArray();
            int baseOk = PrintSuite(baseRes);

            string bestName = null;
            string[] bestArgs = null;
            var bestScore = Tuple.Create(-1, -1, -999999);

            foreach (var strat in BuildZapretStrategies())
            {
                Console.WriteLine("\n=== Testing strategy: " + strat.Item1 + " ===");
                Process proc = null;
                try
                {
                    proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = WinwsExe, Arguments = string.Join(" ", strat.Item2),
                        WorkingDirectory = RootDir, CreateNoWindow = true, UseShellExecute = false
                    });
                    Thread.Sleep(800);
                    if (proc == null || proc.HasExited) { Console.WriteLine("  [SKIP] winws exited early."); continue; }

                    var res = TestTargets.Select(t => ProbeDirectTls13(t.Item1, t.Item2)).ToArray();
                    int ok = PrintSuite(res);
                    var http = ProbeYoutubeHttp();
                    Console.WriteLine("  [" + (http.Item1 ? "OK  " : "FAIL") + "] HTTP check        -> " + http.Item2);

                    int passed = ok + (http.Item1 ? 1 : 0);
                    int ggc = res.Count(r => r.Ok && r.Host.Contains("sn-xapbiu"));
                    int totalMs = res.Where(r => r.Ok).Sum(r => r.Ms);
                    var sc = Tuple.Create(passed, ggc, -totalMs);

                    if (sc.Item1 > bestScore.Item1 ||
                        (sc.Item1 == bestScore.Item1 && sc.Item2 > bestScore.Item2) ||
                        (sc.Item1 == bestScore.Item1 && sc.Item2 == bestScore.Item2 && sc.Item3 > bestScore.Item3))
                    {
                        bestScore = sc;
                        bestName = strat.Item1;
                        bestArgs = strat.Item2;
                    }
                }
                finally
                {
                    if (proc != null) { try { if (!proc.HasExited) proc.Kill(); proc.WaitForExit(2000); } catch { } }
                    Thread.Sleep(350);
                }
            }

            if (bestName == null) { Console.WriteLine("[ERROR] No strategy worked."); return 1; }
            var ser = new JavaScriptSerializer();
            File.WriteAllText(BestJsonFile, ser.Serialize(new Dictionary<string, object>
            {
                { "strategy", bestName }, { "args", bestArgs }, { "baseline_passed", baseOk + "/" + baseRes.Length }
            }), Encoding.UTF8);
            Console.WriteLine("\n[DONE] Best Zapret strategy: " + bestName);
            Console.WriteLine("Saved to: " + BestJsonFile);
            return 0;
        }

        private static int RunStartZapret()
        {
            if (!IsAdmin()) { Console.WriteLine("[ERROR] Administrator privileges required."); return 1; }
            if (!File.Exists(WinwsExe)) { Console.WriteLine("[ERROR] winws.exe missing. Run 1_Setup_And_Find_Best_Zapret.bat first."); return 1; }

            var strats = BuildZapretStrategies();
            string name = strats[0].Item1;
            string[] zargs = strats[0].Item2;
            if (File.Exists(BestJsonFile))
            {
                try
                {
                    var ser = new JavaScriptSerializer();
                    var d = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(BestJsonFile, Encoding.UTF8));
                    if (d.ContainsKey("strategy")) name = Convert.ToString(d["strategy"]);
                    if (d.ContainsKey("args"))
                    {
                        var list = d["args"] as System.Collections.ArrayList;
                        if (list != null) zargs = list.Cast<object>().Select(x => Convert.ToString(x)).ToArray();
                    }
                }
                catch { }
            }

            StopExistingZapret();
            Console.WriteLine("[OK] Starting Zapret (winws.exe): " + name);
            Console.WriteLine("Keep this window open. Press Ctrl+C to stop.");
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = WinwsExe, Arguments = string.Join(" ", zargs), WorkingDirectory = RootDir, UseShellExecute = false
            });
            _ctrlHandler = ctrl => { try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { } return false; };
            SetConsoleCtrlHandler(_ctrlHandler, true);
            proc.WaitForExit();
            return 0;
        }

        private static int _tgProxyPort;
        private static HashSet<string> _tgDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool IsTelegramHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            foreach (var d in _tgDomains)
            {
                if (h == d || h.EndsWith("." + d)) return true;
            }
            return h == "telegram.org" || h.EndsWith(".telegram.org") || h == "t.me" || h == "telegram.me" || h == "telegra.ph";
        }

        private static int RunProxy(string mode)
        {
            if (!File.Exists(CiadpiExe)) { Console.WriteLine("[ERROR] Missing " + CiadpiExe); return 1; }

            int socksPort = 1080;
            int proxyPort = 18081;
            int pacPort = 18080;
            _tgDomains = new HashSet<string>(
                File.Exists(TelegramListFile)
                    ? File.ReadAllLines(TelegramListFile, Encoding.UTF8).Select(l => l.Trim().ToLowerInvariant()).Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith("#"))
                    : new[] { "telegram.org", "web.telegram.org", "t.me", "telegram.me", "telegra.ph" },
                StringComparer.OrdinalIgnoreCase
            );

            var ciadpi = Process.Start(new ProcessStartInfo
            {
                FileName = CiadpiExe,
                Arguments = "-i 127.0.0.1 -p 1080 -T 1 -u 600 -L 3 -s 1 -d 3+s -M h,d -r 1+s -A t,r,s -s 1+s -r 1+s -A t,r,s -f -1 -t 4 -s 1+s -A t,r,s",
                WorkingDirectory = Path.GetDirectoryName(CiadpiExe),
                CreateNoWindow = true,
                UseShellExecute = false
            });

            Process usqueProc = null;
            _tgProxyPort = 0;
            if (File.Exists(UsqueExe))
            {
                if (!File.Exists(UsqueConfig))
                {
                    try
                    {
                        var rp = Process.Start(new ProcessStartInfo
                        {
                            FileName = UsqueExe, Arguments = "-c \"" + UsqueConfig + "\" register --accept-tos",
                            WorkingDirectory = Path.GetDirectoryName(UsqueExe), CreateNoWindow = true, UseShellExecute = false
                        });
                        if (rp != null) rp.WaitForExit(15000);
                    }
                    catch { }
                }
                if (File.Exists(UsqueConfig))
                {
                    usqueProc = Process.Start(new ProcessStartInfo
                    {
                        FileName = UsqueExe,
                        Arguments = "-c \"" + UsqueConfig + "\" socks --always-reconnect -S -b 127.0.0.1 -p 18086 --http2 -d 8.8.8.8",
                        WorkingDirectory = Path.GetDirectoryName(UsqueExe), CreateNoWindow = true, UseShellExecute = false
                    });
                    _tgProxyPort = 18086;
                    Console.WriteLine("[OK] Telegram WARP HTTP/2 tunnel on 127.0.0.1:18086");
                }
            }

            var cts = new CancellationTokenSource();
            var domains = LoadDomains();
            string checks = string.Join(" || ", domains.Select(d => "dnsDomainIs(h, \"." + d + "\") || h === \"" + d + "\"").ToArray());
            byte[] pacBytes = Encoding.UTF8.GetBytes("function FindProxyForURL(url, host) { var h = host.toLowerCase(); if (" + checks + ") return \"PROXY 127.0.0.1:" + proxyPort + "; SOCKS5 127.0.0.1:" + socksPort + "; DIRECT\"; return \"DIRECT\"; }");

            var pacSrv = new HttpListener();
            pacSrv.Prefixes.Add("http://127.0.0.1:" + pacPort + "/");
            pacSrv.Start();
            Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        var ctx = await pacSrv.GetContextAsync().ConfigureAwait(false);
                        ctx.Response.ContentType = "application/x-ns-proxy-autoconfig";
                        ctx.Response.ContentLength64 = pacBytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(pacBytes, 0, pacBytes.Length).ConfigureAwait(false);
                        ctx.Response.Close();
                    }
                    catch { if (cts.IsCancellationRequested) break; }
                }
            });

            var httpSrv = new TcpListener(IPAddress.Loopback, proxyPort);
            httpSrv.Start();
            Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        var cl = await httpSrv.AcceptTcpClientAsync().ConfigureAwait(false);
                        var _ = HandleConnectAsync(cl, socksPort, cts.Token);
                    }
                    catch { if (cts.IsCancellationRequested) break; }
                }
            });

            string pacUrl = "http://127.0.0.1:" + pacPort + "/proxy.pac";
            string prevAutoConfig = null;
            bool changedReg = false;

            Action cleanup = () =>
            {
                cts.Cancel();
                if (changedReg)
                {
                    SetAutoConfig(prevAutoConfig);
                    Console.WriteLine("\nWindows proxy settings restored.");
                }
                try { if (ciadpi != null && !ciadpi.HasExited) ciadpi.Kill(); } catch { }
                try { if (usqueProc != null && !usqueProc.HasExited) usqueProc.Kill(); } catch { }
                try { pacSrv.Stop(); } catch { }
                try { httpSrv.Stop(); } catch { }
            };

            _ctrlHandler = ctrl => { cleanup(); Environment.Exit(0); return true; };
            SetConsoleCtrlHandler(_ctrlHandler, true);

            Console.WriteLine("[OK] ByeDPI SOCKS5 on 127.0.0.1:" + socksPort);
            Console.WriteLine("[OK] HTTP CONNECT + 8.8.8.8 DNS on 127.0.0.1:" + proxyPort);
            Console.WriteLine("[OK] PAC server on " + pacUrl);

            if (mode == "windows")
            {
                prevAutoConfig = GetAutoConfig();
                if (prevAutoConfig == pacUrl) prevAutoConfig = null;
                SetAutoConfig(pacUrl);
                changedReg = true;
                Console.WriteLine("[OK] Windows AutoConfigURL enabled for YouTube only. Press Ctrl+C or close window to stop.");
            }
            else if (mode == "browser")
            {
                string browser = FindBrowser();
                if (browser == null) Console.WriteLine("[WARN] Chrome/Edge not found. Use PAC URL: " + pacUrl);
                else
                {
                    string prof = Path.Combine(RootDir, "byedpi", "browser_profile");
                    Directory.CreateDirectory(prof);
                    Console.WriteLine("[OK] Launching " + Path.GetFileName(browser) + " with PAC + QUIC disabled...");
                    Process.Start(browser, "--proxy-pac-url=" + pacUrl + " --disable-quic --user-data-dir=\"" + prof + "\" https://www.youtube.com");
                }
            }

            ciadpi.WaitForExit();
            cleanup();
            return 0;
        }

        private static async Task HandleConnectAsync(TcpClient client, int socksPort, CancellationToken ct)
        {
            using (client)
            {
                client.NoDelay = true;
                var cs = client.GetStream();
                var buf = new List<byte>(512);
                var one = new byte[1];
                while (buf.Count < 16384)
                {
                    int n = await cs.ReadAsync(one, 0, 1, ct).ConfigureAwait(false);
                    if (n <= 0) return;
                    buf.Add(one[0]);
                    int c = buf.Count;
                    if (c >= 4 && buf[c - 4] == 13 && buf[c - 3] == 10 && buf[c - 2] == 13 && buf[c - 1] == 10) break;
                }
                string first = Encoding.ASCII.GetString(buf.ToArray()).Split('\n')[0].Trim();
                var parts = first.Split(' ');
                if (parts.Length < 2 || !parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase)) return;

                string hp = parts[1], host = hp;
                int port = 443, col = hp.LastIndexOf(':');
                if (col > 0) { host = hp.Substring(0, col); int.TryParse(hp.Substring(col + 1), out port); }

                TcpClient remote = null;
                try
                {
                    int targetSocks = (IsTelegramHost(host) && _tgProxyPort > 0) ? _tgProxyPort : socksPort;
                    var ips = ResolveIpv4Reliable(host);
                    foreach (var ip in ips.Take(3))
                    {
                        try
                        {
                            var tc = new TcpClient { NoDelay = true };
                            tc.Connect(IPAddress.Loopback, targetSocks);
                            var rs = tc.GetStream();
                            rs.Write(new byte[] { 0x05, 0x01, 0x00 }, 0, 3);
                            var g = ReadExact(rs, 2);
                            if (g[1] != 0) throw new IOException("SOCKS5");
                            var ipb = IPAddress.Parse(ip).GetAddressBytes();
                            rs.Write(new byte[] { 0x05, 0x01, 0x00, 0x01, ipb[0], ipb[1], ipb[2], ipb[3], (byte)(port >> 8), (byte)(port & 0xFF) }, 0, 10);
                            var rep = ReadExact(rs, 4);
                            if (rep[1] != 0) throw new IOException("SOCKS5 err");
                            if (rep[3] == 1) ReadExact(rs, 6);
                            else if (rep[3] == 3) { int l = ReadExact(rs, 1)[0]; ReadExact(rs, l + 2); }
                            else if (rep[3] == 4) ReadExact(rs, 18);
                            remote = tc;
                            break;
                        }
                        catch { }
                    }
                }
                catch { }
                if (remote == null)
                {
                    var err = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                    try { await cs.WriteAsync(err, 0, err.Length, ct).ConfigureAwait(false); } catch { }
                    return;
                }

                using (remote)
                {
                    var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    await cs.WriteAsync(ok, 0, ok.Length, ct).ConfigureAwait(false);
                    var rs = remote.GetStream();
                    var t1 = Task.Run(async () => { try { await cs.CopyToAsync(rs, 65536, ct).ConfigureAwait(false); remote.Client.Shutdown(SocketShutdown.Send); } catch { } }, ct);
                    var t2 = Task.Run(async () => { try { await rs.CopyToAsync(cs, 65536, ct).ConfigureAwait(false); client.Client.Shutdown(SocketShutdown.Send); } catch { } }, ct);
                    await Task.WhenAll(t1, t2).ConfigureAwait(false);
                }
            }
        }

        private static string GetAutoConfig()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
            {
                return k != null ? k.GetValue("AutoConfigURL") as string : null;
            }
        }

        private static void SetAutoConfig(string url)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
            {
                if (k != null)
                {
                    if (url == null) k.DeleteValue("AutoConfigURL", false);
                    else k.SetValue("AutoConfigURL", url, RegistryValueKind.String);
                }
            }
            InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
        }

        private static string FindBrowser()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var p in new[]
            {
                Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(lad, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(lad, @"Yandex\YandexBrowser\Application\browser.exe")
            })
            {
                if (File.Exists(p)) return p;
            }
            return null;
        }
    }
}
