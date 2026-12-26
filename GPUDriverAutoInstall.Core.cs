// ============================================================================
// GPUDriverAutoInstall.Core - shared core logic for Console and GUI builds
// ============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace GPUDriverAutoInstall
{
    internal sealed class DriverCandidate
    {
        public string Family;
        public string Label;
        public string FileName;
        public string FullPath;
        public string VersionText;
        public int[] Version;
        public DateTime LastWriteUtc;
        public long Size;
        public string Args;

        public DriverCandidate Clone()
        {
            return (DriverCandidate)this.MemberwiseClone();
        }
    }

    internal sealed class DetectedGpu
    {
        public string Name;
        public string PnpId;
        public string VendorId;
        public string DeviceId;
        public string DriverVersion;
        public string Status;
        public string Family;
        public string TierLabel;
        public int[] MinVersion;
        public int[] MaxVersion;
        public bool NameResolvedOffline;
    }

    internal static class VersionUtil
    {
        public static int[] ParseVersion(string text)
        {
            if (string.IsNullOrEmpty(text)) return new int[0];
            string[] parts = text.Split('.');
            int[] result = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int v;
                result[i] = int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
            }
            return result;
        }

        public static string FormatVersion(int[] v)
        {
            return v == null ? "-" : string.Join(".", v.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray());
        }

        public static int CompareVersion(int[] a, int[] b)
        {
            if (a == null || b == null) return 0;
            int len = Math.Max(a.Length, b.Length);
            for (int i = 0; i < len; i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (x != y) return x > y ? 1 : -1;
            }
            return 0;
        }
    }

    internal sealed class VersionComparer : IComparer<int[]>
    {
        public static readonly VersionComparer Instance = new VersionComparer();
        public int Compare(int[] x, int[] y)
        {
            return VersionUtil.CompareVersion(x, y);
        }
    }

    internal sealed class AppConfig
    {
        public string SharePath = @"\\gjs\技术共享文件夹\_Drivers\GPU";
        public string LocalDir = @"%USERPROFILE%\Desktop\Drivers";
        public string RemoteLog = @"\\gjs\技术共享文件夹\_Drivers\GPU\Install GPU Driver.log.txt";
        public string LogName = "Install GPU Driver.log.txt";
        public bool UploadLog = true;
        public int InstallTimeoutMinutes = 30;
        public int CopyRetries = 3;
        public string PingHost = "gjs";

        public int[] IntelLegacyMax = VersionUtil.ParseVersion("101.2140");
        public int[] IntelUhd750Max = VersionUtil.ParseVersion("101.8999");
        public int[] IntelArcMin = VersionUtil.ParseVersion("101.9000");

        public Dictionary<string, string> Args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Nvidia",     "-s -noreboot" },
            { "AMD_A",      "-INSTALL" },
            { "AMD_B",      "-INSTALL" },
            { "AMD_Vega",   "-INSTALL" },
            { "AMD_6500XT", "-INSTALL" },
            { "Intel",      "-o -s -f --outputFullLog --terminateProcesses" }
        };

        public static AppConfig Load(string path)
        {
            AppConfig cfg = new AppConfig();
            if (!File.Exists(path)) return cfg;

            string section = "";
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Trim('[', ']').Trim(); continue; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = Environment.ExpandEnvironmentVariables(line.Substring(eq + 1).Trim());

                if (section.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    if (key == "SharePath") cfg.SharePath = val;
                    else if (key == "LocalDir") cfg.LocalDir = val;
                    else if (key == "RemoteLog") cfg.RemoteLog = val;
                    else if (key == "LogName") cfg.LogName = val;
                    else if (key == "UploadLog") cfg.UploadLog = IsTrue(val);
                    else if (key == "PingHost") cfg.PingHost = val;
                    else if (key == "InstallTimeoutMinutes") cfg.InstallTimeoutMinutes = ParseInt(val, cfg.InstallTimeoutMinutes);
                    else if (key == "CopyRetries") cfg.CopyRetries = ParseInt(val, cfg.CopyRetries);
                }
                else if (section.Equals("Intel", StringComparison.OrdinalIgnoreCase))
                {
                    if (key == "LegacyMaxVersion") cfg.IntelLegacyMax = VersionUtil.ParseVersion(val);
                    else if (key == "Uhd750MaxVersion") cfg.IntelUhd750Max = VersionUtil.ParseVersion(val);
                    else if (key == "ArcMinVersion") cfg.IntelArcMin = VersionUtil.ParseVersion(val);
                }
                else if (section.Equals("Args", StringComparison.OrdinalIgnoreCase))
                {
                    cfg.Args[key] = val;
                }
            }
            return cfg;
        }

        public static void Save(AppConfig cfg, string path)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("; GPUDriverAutoInstall configuration");
            sb.AppendLine("[General]");
            sb.AppendLine("SharePath=" + cfg.SharePath);
            sb.AppendLine("LocalDir=" + cfg.LocalDir);
            sb.AppendLine("LogName=" + cfg.LogName);
            sb.AppendLine("RemoteLog=" + cfg.RemoteLog);
            sb.AppendLine("UploadLog=" + (cfg.UploadLog ? "true" : "false"));
            sb.AppendLine("PingHost=" + cfg.PingHost);
            sb.AppendLine("InstallTimeoutMinutes=" + cfg.InstallTimeoutMinutes.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("CopyRetries=" + cfg.CopyRetries.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("[Intel]");
            sb.AppendLine("LegacyMaxVersion=" + VersionUtil.FormatVersion(cfg.IntelLegacyMax));
            sb.AppendLine("Uhd750MaxVersion=" + VersionUtil.FormatVersion(cfg.IntelUhd750Max));
            sb.AppendLine("ArcMinVersion=" + VersionUtil.FormatVersion(cfg.IntelArcMin));
            sb.AppendLine();
            sb.AppendLine("[Args]");
            foreach (KeyValuePair<string, string> kv in cfg.Args)
                sb.AppendLine(kv.Key + "=" + kv.Value);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static bool IsTrue(string s)
        {
            return s.Equals("1", StringComparison.Ordinal) ||
                   s.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   s.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        private static int ParseInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v > 0 ? v : fallback;
        }
    }

    // Offline PCI VEN:DEV -> GPU display name database (pci.ids 2026.12.25).
    // Used only when Windows reports a generic name such as "Microsoft Basic Display Adapter".
    // The optional external GPUDeviceNames.txt next to the exe overrides embedded entries.
    internal static class GpuNameDb
    {
        private static readonly Dictionary<string, string> Names =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool _loaded;

        public static string Lookup(string vendorId, string deviceId)
        {
            Load();
            if (string.IsNullOrEmpty(vendorId) || string.IsNullOrEmpty(deviceId)) return null;
            string key = vendorId.Trim().ToUpperInvariant() + ":" + deviceId.Trim().ToUpperInvariant();
            string name;
            return Names.TryGetValue(key, out name) ? name : null;
        }

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            foreach (string line in EmbeddedData.Split((char)10)) ParseLine(line);
            string[] files = new string[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GPUDeviceNames.txt"),
                Path.Combine(Environment.CurrentDirectory, "GPUDeviceNames.txt"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), @"GPU\GPUDeviceNames.txt")
            };
            foreach (string file in files)
            {
                if (!File.Exists(file)) continue;
                try
                {
                    foreach (string line in File.ReadAllLines(file)) ParseLine(line);
                    break;
                }
                catch { }
            }
        }

        private static void ParseLine(string line)
        {
            if (line == null) return;
            string s = line.Trim();
            if (s.Length == 0 || s.StartsWith("#") || s.StartsWith("[")) return;
            int eq = s.IndexOf('=');
            if (eq <= 0) return;
            string key = s.Substring(0, eq).Trim().ToUpperInvariant();
            string name = s.Substring(eq + 1).Trim();
            if (key.Length == 9 && name.Length > 0) Names[key] = name;
        }

        private const string EmbeddedData = @"
10DE:1C02=NVIDIA GeForce GTX 1060 3GB
10DE:1C03=NVIDIA GeForce GTX 1060 6GB
10DE:1C04=NVIDIA GeForce GTX 1060 5GB
10DE:1C06=NVIDIA GeForce GTX 1060 6GB Rev. 2
10DE:1C20=NVIDIA GeForce GTX 1060 Mobile
10DE:1C21=NVIDIA GeForce GTX 1050 Ti Mobile
10DE:1C22=NVIDIA GeForce GTX 1050 Mobile
10DE:1C23=NVIDIA GeForce GTX 1060 Mobile Rev. 2
10DE:1C60=NVIDIA GeForce GTX 1060 Mobile 6GB
10DE:1C61=NVIDIA GeForce GTX 1050 Ti Mobile
10DE:1C62=NVIDIA GeForce GTX 1050 Mobile
10DE:1C81=NVIDIA GeForce GTX 1050
10DE:1C82=NVIDIA GeForce GTX 1050 Ti
10DE:1C83=NVIDIA GeForce GTX 1050 3GB
10DE:1C8C=NVIDIA GeForce GTX 1050 Ti Mobile
10DE:1C8D=NVIDIA GeForce GTX 1050 Mobile
10DE:1C8F=NVIDIA GeForce GTX 1050 Ti Max-Q
10DE:1C90=NVIDIA GeForce MX150
10DE:1C91=NVIDIA GeForce GTX 1050 3 GB Max-Q
10DE:1C92=NVIDIA GeForce GTX 1050 Mobile
10DE:1C94=NVIDIA GeForce MX350
10DE:1C96=NVIDIA GeForce MX350
10DE:1CCC=NVIDIA GeForce GTX 1050 Ti Mobile
10DE:1CCD=NVIDIA GeForce GTX 1050 Mobile
10DE:1D01=NVIDIA GeForce GT 1030
10DE:1D02=NVIDIA GeForce GT 1010
10DE:1D10=NVIDIA GeForce MX150
10DE:1D11=NVIDIA GeForce MX230
10DE:1D12=NVIDIA GeForce MX150
10DE:1D13=NVIDIA GeForce MX250
10DE:1D16=NVIDIA GeForce MX330
10DE:1D52=NVIDIA GeForce MX250
10DE:1D56=NVIDIA GeForce MX330
10DE:1D81=NVIDIA TITAN V
10DE:1E02=NVIDIA TITAN RTX
10DE:1E03=NVIDIA GeForce RTX 2080 Ti 12GB
10DE:1E04=NVIDIA GeForce RTX 2080 Ti
10DE:1E07=NVIDIA GeForce RTX 2080 Ti Rev. A
10DE:1E81=NVIDIA GeForce RTX 2080 SUPER
10DE:1E82=NVIDIA GeForce RTX 2080
10DE:1E84=NVIDIA GeForce RTX 2070 SUPER
10DE:1E87=NVIDIA GeForce RTX 2080 Rev. A
10DE:1E89=NVIDIA GeForce RTX 2060
10DE:1E90=NVIDIA GeForce RTX 2080 Mobile
10DE:1E91=NVIDIA GeForce RTX 2070 SUPER Mobile / Max-Q
10DE:1E93=NVIDIA GeForce RTX 2080 SUPER Mobile / Max-Q
10DE:1EC2=NVIDIA GeForce RTX 2070 SUPER
10DE:1EC7=NVIDIA GeForce RTX 2070 SUPER
10DE:1ED0=NVIDIA GeForce RTX 2080 Mobile
10DE:1ED1=NVIDIA GeForce RTX 2070 SUPER Mobile / Max-Q
10DE:1ED3=NVIDIA GeForce RTX 2080 SUPER Mobile / Max-Q
10DE:1F02=NVIDIA GeForce RTX 2070
10DE:1F03=NVIDIA GeForce RTX 2060 12GB
10DE:1F06=NVIDIA GeForce RTX 2060 SUPER
10DE:1F07=NVIDIA GeForce RTX 2070 Rev. A
10DE:1F08=NVIDIA GeForce RTX 2060 Rev. A
10DE:1F09=NVIDIA GeForce GTX 1660 SUPER
10DE:1F0A=NVIDIA GeForce GTX 1650
10DE:1F10=NVIDIA GeForce RTX 2070 Mobile
10DE:1F11=NVIDIA GeForce RTX 2060 Mobile
10DE:1F12=NVIDIA GeForce RTX 2060 Max-Q
10DE:1F14=NVIDIA GeForce RTX 2070 Mobile / Max-Q Refresh
10DE:1F15=NVIDIA GeForce RTX 2060 Mobile
10DE:1F42=NVIDIA GeForce RTX 2060 SUPER
10DE:1F47=NVIDIA GeForce RTX 2060 SUPER
10DE:1F50=NVIDIA GeForce RTX 2070 Mobile / Max-Q
10DE:1F51=NVIDIA GeForce RTX 2060 Mobile
10DE:1F54=NVIDIA GeForce RTX 2070 Mobile
10DE:1F55=NVIDIA GeForce RTX 2060 Mobile
10DE:1F82=NVIDIA GeForce GTX 1650
10DE:1F83=NVIDIA GeForce GTX 1630
10DE:1F91=NVIDIA GeForce GTX 1650 Mobile / Max-Q
10DE:1F92=NVIDIA GeForce GTX 1650 Mobile
10DE:1F94=NVIDIA GeForce GTX 1650 Mobile
10DE:1F95=NVIDIA GeForce GTX 1650 Ti Mobile
10DE:1F96=NVIDIA GeForce GTX 1650 Mobile / Max-Q
10DE:1F97=NVIDIA GeForce MX450
10DE:1F98=NVIDIA GeForce MX450
10DE:1F99=NVIDIA GeForce GTX 1650 Mobile / Max-Q
10DE:1F9C=NVIDIA GeForce MX450
10DE:1F9D=NVIDIA GeForce GTX 1650 Mobile / Max-Q
10DE:1F9F=NVIDIA GeForce MX550
10DE:1FA0=NVIDIA GeForce MX550
10DE:1FD9=NVIDIA GeForce GTX 1650 Mobile Refresh
10DE:1FDD=NVIDIA GeForce GTX 1650 Mobile Refresh
10DE:2182=NVIDIA GeForce GTX 1660 Ti
10DE:2184=NVIDIA GeForce GTX 1660
10DE:2187=NVIDIA GeForce GTX 1650 SUPER
10DE:2188=NVIDIA GeForce GTX 1650
10DE:2191=NVIDIA GeForce GTX 1660 Ti Mobile
10DE:2192=NVIDIA GeForce GTX 1650 Ti Mobile
10DE:21C4=NVIDIA GeForce GTX 1660 SUPER
10DE:21D1=NVIDIA GeForce GTX 1660 Ti Mobile
10DE:2203=NVIDIA GeForce RTX 3090 Ti
10DE:2204=NVIDIA GeForce RTX 3090
10DE:2205=NVIDIA GeForce RTX 3080 Ti 20GB
10DE:2206=NVIDIA GeForce RTX 3080
10DE:2207=NVIDIA GeForce RTX 3070 Ti
10DE:2208=NVIDIA GeForce RTX 3080 Ti
10DE:220A=NVIDIA GeForce RTX 3080 12GB
10DE:2216=NVIDIA GeForce RTX 3080 Lite Hash Rate
10DE:2414=NVIDIA GeForce RTX 3060 Ti
10DE:2420=NVIDIA GeForce RTX 3080 Ti Mobile
10DE:2460=NVIDIA GeForce RTX 3080 Ti Laptop GPU
10DE:2482=NVIDIA GeForce RTX 3070 Ti
10DE:2484=NVIDIA GeForce RTX 3070
10DE:2486=NVIDIA GeForce RTX 3060 Ti
10DE:2487=NVIDIA GeForce RTX 3060
10DE:2488=NVIDIA GeForce RTX 3070 Lite Hash Rate
10DE:2489=NVIDIA GeForce RTX 3060 Ti Lite Hash Rate
10DE:248C=NVIDIA GeForce RTX 3070 Ti
10DE:248D=NVIDIA GeForce RTX 3070
10DE:248E=NVIDIA GeForce RTX 3060 Ti
10DE:249C=NVIDIA GeForce RTX 3080 Mobile / Max-Q 8GB/16GB
10DE:249D=NVIDIA GeForce RTX 3070 Mobile / Max-Q
10DE:24C7=NVIDIA GeForce RTX 3060 8GB
10DE:24C8=NVIDIA GeForce RTX 3070 GDDR6X
10DE:24C9=NVIDIA GeForce RTX 3060 Ti GDDR6X
10DE:24DC=NVIDIA GeForce RTX 3080 Mobile / Max-Q 8GB/16GB
10DE:24DD=NVIDIA GeForce RTX 3070 Mobile / Max-Q
10DE:2501=NVIDIA GeForce RTX 3060
10DE:2503=NVIDIA GeForce RTX 3060
10DE:2504=NVIDIA GeForce RTX 3060 Lite Hash Rate
10DE:2508=NVIDIA GeForce RTX 3050 OEM
10DE:2509=NVIDIA GeForce RTX 3060 12GB Rev. 2
10DE:2520=NVIDIA GeForce RTX 3060 Mobile / Max-Q
10DE:2521=NVIDIA GeForce RTX 3060 Laptop GPU
10DE:2523=NVIDIA GeForce RTX 3050 Ti Mobile / Max-Q
10DE:2544=NVIDIA GeForce RTX 3060
10DE:2560=NVIDIA GeForce RTX 3060 Mobile / Max-Q
10DE:2561=NVIDIA GeForce RTX 3060 Laptop GPU
10DE:2563=NVIDIA GeForce RTX 3050 Ti Mobile / Max-Q
10DE:2582=NVIDIA GeForce RTX 3050 8GB
10DE:2583=NVIDIA GeForce RTX 3050 4GB
10DE:2584=NVIDIA GeForce RTX 3050 6GB
10DE:25A0=NVIDIA GeForce RTX 3050 Ti Mobile
10DE:25A2=NVIDIA GeForce RTX 3050 Mobile
10DE:25A5=NVIDIA GeForce RTX 3050 Mobile
10DE:25A6=NVIDIA GeForce MX570
10DE:25A7=NVIDIA GeForce MX570
10DE:25A9=NVIDIA GeForce RTX 2050
10DE:25AA=NVIDIA GeForce MX570 A
10DE:25AB=NVIDIA GeForce RTX 3050 4GB Laptop GPU
10DE:25AC=NVIDIA GeForce RTX 3050 6GB Laptop GPU
10DE:25AD=NVIDIA GeForce RTX 2050
10DE:25E0=NVIDIA GeForce RTX 3050 Ti Mobile
10DE:25E2=NVIDIA GeForce RTX 3050 Mobile
10DE:25E5=NVIDIA GeForce RTX 3050 Mobile
10DE:25EC=NVIDIA GeForce RTX 3050 6GB Laptop GPU
10DE:25ED=NVIDIA GeForce RTX 2050
10DE:2681=NVIDIA RTX TITAN Ada
10DE:2682=NVIDIA GeForce RTX 4090 Ti
10DE:2684=NVIDIA GeForce RTX 4090
10DE:2685=NVIDIA GeForce RTX 4090 D
10DE:2687=NVIDIA GeForce RTX 4080
10DE:2689=NVIDIA GeForce RTX 4070 Ti SUPER
10DE:2702=NVIDIA GeForce RTX 4080 SUPER
10DE:2703=NVIDIA GeForce RTX 4080 SUPER
10DE:2704=NVIDIA GeForce RTX 4080
10DE:2705=NVIDIA GeForce RTX 4070 Ti SUPER
10DE:2709=NVIDIA GeForce RTX 4070
10DE:2717=NVIDIA GeForce RTX 4090 Laptop GPU
10DE:2757=NVIDIA GeForce RTX 4090 Laptop GPU
10DE:2782=NVIDIA GeForce RTX 4070 Ti
10DE:2783=NVIDIA GeForce RTX 4070 SUPER
10DE:2786=NVIDIA GeForce RTX 4070
10DE:2788=NVIDIA GeForce RTX 4060 Ti
10DE:27A0=NVIDIA GeForce RTX 4080 Max-Q / Mobile
10DE:27E0=NVIDIA GeForce RTX 4080 Max-Q / Mobile
10DE:2803=NVIDIA GeForce RTX 4060 Ti
10DE:2805=NVIDIA GeForce RTX 4060 Ti 16GB
10DE:2808=NVIDIA GeForce RTX 4060
10DE:2820=NVIDIA GeForce RTX 4070 Max-Q / Mobile
10DE:2822=NVIDIA GeForce RTX 3050 A Laptop GPU
10DE:2860=NVIDIA GeForce RTX 4070 Max-Q / Mobile
10DE:2882=NVIDIA GeForce RTX 4060
10DE:28A0=NVIDIA GeForce RTX 4060 Max-Q / Mobile
10DE:28A1=NVIDIA GeForce RTX 4050 Max-Q / Mobile
10DE:28A3=NVIDIA GeForce RTX 3050 A Laptop GPU
10DE:28E0=NVIDIA GeForce RTX 4060 Max-Q / Mobile
10DE:28E1=NVIDIA GeForce RTX 4050 Max-Q / Mobile
10DE:28E3=NVIDIA GeForce RTX 3050 A Laptop GPU
10DE:2B85=NVIDIA GeForce RTX 5090
10DE:2B87=NVIDIA GeForce RTX 5090 D
10DE:2B8C=NVIDIA GeForce RTX 5090 D V2
10DE:2C02=NVIDIA GeForce RTX 5080
10DE:2C05=NVIDIA GeForce RTX 5070 Ti
10DE:2C09=NVIDIA GeForce RTX 5070
10DE:2C18=NVIDIA GeForce RTX 5090 Max-Q / Mobile
10DE:2C19=NVIDIA GeForce RTX 5080 Max-Q / Mobile
10DE:2C58=NVIDIA GeForce RTX 5090 Max-Q / Mobile
10DE:2C59=NVIDIA GeForce RTX 5080 Max-Q / Mobile
10DE:2D04=NVIDIA GeForce RTX 5060 Ti
10DE:2D05=NVIDIA GeForce RTX 5060
10DE:2D18=NVIDIA GeForce RTX 5070 Max-Q / Mobile
10DE:2D19=NVIDIA GeForce RTX 5060 Max-Q / Mobile
10DE:2D58=NVIDIA GeForce RTX 5070 Max-Q / Mobile
10DE:2D59=NVIDIA GeForce RTX 5060 Max-Q / Mobile
10DE:2D83=NVIDIA GeForce RTX 5050
10DE:2D98=NVIDIA GeForce RTX 5050 Max-Q / Mobile
10DE:2DD8=NVIDIA GeForce RTX 5050 Max-Q / Mobile
10DE:2F02=NVIDIA GeForce RTX 5070 SUPER
10DE:2F04=NVIDIA GeForce RTX 5070
10DE:2F06=NVIDIA GeForce RTX 5060
10DE:2F18=NVIDIA GeForce RTX 5070 Ti Mobile
10DE:2F58=NVIDIA GeForce RTX 5070 Ti Mobile
1002:1114=AMD Krackan / Radeon 840M / 860M Graphics
1002:13C0=AMD Ryzen 9000 / Radeon 610M Graphics
1002:150E=AMD Ryzen AI 300 / Radeon 880M / 890M Graphics
1002:1586=AMD Ryzen AI Max / Radeon 8050S / 8060S Graphics
1002:15BF=AMD Ryzen 7040 / Radeon 780M / 760M / 740M Graphics
1002:15C8=AMD Radeon 740M Graphics
1002:15D8=AMD Ryzen 3000G / Radeon Vega Graphics
1002:15DD=AMD Ryzen 2000/3000G / Radeon Vega Graphics
1002:1636=AMD Ryzen 4000G / Radeon Vega Graphics
1002:1638=AMD Ryzen 5000G / Radeon Vega Graphics
1002:164E=AMD Ryzen 7000 / Radeon 610M Graphics
1002:1900=AMD Ryzen 8000G / Radeon 780M / 760M Graphics
1002:1901=AMD Ryzen 8000G / Radeon 740M Graphics
1002:1902=AMD Krackan / Radeon 820M / 840M Graphics
1002:66AF=AMD Radeon VII
1002:687F=AMD Radeon RX Vega 56/64
1002:7300=AMD Radeon R9 FURY / NANO Series
1002:7310=AMD Radeon Pro W5700X
1002:7312=AMD Radeon Pro W5700
1002:7319=AMD Radeon Pro 5700 XT
1002:731B=AMD Radeon Pro 5700
1002:731F=AMD Radeon RX 5600 OEM/5600 XT / 5700/5700 XT
1002:7340=AMD Radeon RX 5500/5500M / Pro 5300/5300M/5500M
1002:7341=AMD Radeon Pro W5500
1002:7347=AMD Radeon Pro W5500M
1002:734F=AMD Radeon Pro W5300M
1002:7360=AMD Radeon Pro 5600M/V520/BC-160
1002:7362=AMD Radeon Pro V520/V540
1002:738C=AMD Instinct MI100
1002:738E=AMD Instinct MI100
1002:73A1=AMD Radeon Pro V620
1002:73A2=AMD Radeon Pro W6900X
1002:73A3=AMD Radeon PRO W6800
1002:73A5=AMD Radeon RX 6950 XT
1002:73AB=AMD Radeon Pro W6800X/Radeon Pro W6800X Duo
1002:73AE=AMD Radeon Pro V620 MxGPU
1002:73AF=AMD Radeon RX 6900 XT
1002:73BF=AMD Radeon RX 6800/6800 XT / 6900 XT
1002:73DF=AMD Radeon RX 6700/6700 XT/6750 XT / 6800M/6850M XT
1002:73E1=AMD Radeon PRO W6600M
1002:73E3=AMD Radeon PRO W6600
1002:73EF=AMD Radeon RX 6650 XT / 6700S / 6800S
1002:73F0=AMD Radeon RX 7600M XT
1002:73FF=AMD Radeon RX 6600/6600 XT/6600M
1002:7408=AMD Instinct MI250X
1002:740C=AMD Instinct MI250X/MI250
1002:740F=AMD Instinct MI210
1002:7421=AMD Radeon PRO W6500M
1002:7422=AMD Radeon PRO W6400
1002:7423=AMD Radeon PRO W6300/W6300M
1002:7424=AMD Radeon RX 6300
1002:743F=AMD Radeon RX 6400/6500 XT/6500M
1002:7448=AMD Radeon Pro W7900
1002:7449=AMD Radeon Pro W7800 48GB
1002:744A=AMD Radeon Pro W7900 Dual Slot
1002:744B=AMD Radeon Pro W7900D
1002:744C=AMD Radeon RX 7900 XT/7900 XTX/7900 GRE/7900M
1002:745E=AMD Radeon Pro W7800
1002:7460=AMD Radeon PRO V710
1002:7461=AMD Radeon PRO V710
1002:7470=AMD Radeon PRO W7700
1002:747E=AMD Radeon RX 7700 XT / 7800 XT
1002:7480=AMD Radeon RX 7600/7600 XT/7600M XT/7600S/7700S / PRO W7600
1002:7483=AMD Radeon RX 7600M/7600M XT
1002:7487=AMD Radeon Graphics
1002:7489=AMD Radeon Pro W7500
1002:748B=AMD Radeon Graphics
1002:7499=AMD Radeon RX 7400/7300/Pro W7400
1002:749F=AMD Radeon RX 7500
1002:74A0=AMD Instinct MI300A
1002:74A1=AMD Instinct MI300X
1002:74A2=AMD Instinct MI308X
1002:74A5=AMD Instinct MI325X
1002:74A9=AMD Instinct MI300X HF
1002:74B5=AMD Instinct MI300X VF
1002:74B9=AMD Instinct MI325X VF
1002:74BD=AMD Instinct MI300X HF
1002:7550=AMD Radeon RX 9070/9070 XT/9070 GRE
1002:7551=AMD Radeon AI PRO R9700
1002:7590=AMD Radeon RX 9050 / 9060 XT
8086:0042=Intel Core Processor Integrated Graphics Controller
8086:0046=Intel Core Processor Integrated Graphics Controller
8086:004A=Intel Core Processor Integrated Graphics Controller
8086:0102=Intel 2nd Generation Core Processor Family Integrated Graphics Controller
8086:0106=Intel 2nd Generation Core Processor Family Integrated Graphics Controller
8086:010A=Intel Xeon E3-1200 Processor Family Integrated Graphics Controller
8086:010B=Intel Xeon E3-1200/2nd Generation Core Processor Family Integrated Graphics Controller
8086:010E=Intel Xeon E3-1200/2nd Generation Core Processor Family Integrated Graphics Controller
8086:0112=Intel 2nd Generation Core Processor Family Integrated Graphics Controller
8086:0116=Intel 2nd Generation Core Processor Family Integrated Graphics Controller
8086:0122=Intel 2nd Generation Core Processor Family Integrated Graphics Controller
8086:0126=Intel 2nd Generation Core Processor Family Integrated Graphics Controller
8086:0152=Intel Xeon E3-1200 v2/3rd Gen Core processor Graphics Controller
8086:0156=Intel HD Graphics
8086:015A=Intel Xeon E3-1200 v2/Ivy Bridge Graphics Controller
8086:015E=Intel Xeon E3-1200 v2/3rd Gen Core processor Graphics Controller
8086:0162=Intel HD Graphics 4000
8086:0166=Intel HD Graphics 4000
8086:016A=Intel Xeon E3-1200 v2/3rd Gen Core processor Graphics Controller
8086:0172=Intel Xeon E3-1200 v2/3rd Gen Core processor Graphics Controller
8086:0176=Intel 3rd Gen Core processor Graphics Controller
8086:0402=Intel Xeon E3-1200 v3/4th Gen Core Processor Integrated Graphics Controller
8086:0406=Intel Haswell Integrated Graphics Controller
8086:040A=Intel Xeon E3-1200 v3 Processor Integrated Graphics Controller
8086:0412=Intel Xeon E3-1200 v3/4th Gen Core Processor Integrated Graphics Controller
8086:0416=Intel 4th Gen Core Processor Integrated Graphics Controller
8086:041A=Intel Xeon E3-1200 v3 Processor Integrated Graphics Controller
8086:041E=Intel 4th Generation Core Processor Family Integrated Graphics Controller
8086:08CF=Intel Atom Processor Z2760 Integrated Graphics Controller
8086:0A06=Intel Haswell-ULT Integrated Graphics Controller
8086:0A16=Intel Haswell-ULT Integrated Graphics Controller
8086:0A22=Intel Haswell-ULT Integrated Graphics Controller
8086:0A26=Intel Haswell-ULT Integrated Graphics Controller
8086:0A2A=Intel Haswell-ULT Integrated Graphics Controller
8086:0A2E=Intel Haswell-ULT Integrated Graphics Controller
8086:0B69=Intel Data Center GPU Max 1450
8086:0B6E=Intel Data Center GPU Max 1100C
8086:0BD4=Intel Data Center GPU Max 1550VG
8086:0BD5=Intel Data Center GPU Max 1550
8086:0BD6=Intel Data Center GPU Max 1550
8086:0BD7=Intel Data Center GPU Max 1350
8086:0BD8=Intel Data Center GPU Max 1350
8086:0BD9=Intel Data Center GPU Max 1100
8086:0BDA=Intel Data Center GPU Max 1100
8086:0BDB=Intel Data Center GPU Max 1100
8086:0BE0=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE1=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE2=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE3=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE4=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE5=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE6=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE7=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE8=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BE9=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BEA=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BEB=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BEC=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BED=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BEE=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0BEF=Intel Atom Processor D2xxx/N2xxx Integrated Graphics Controller
8086:0D12=Intel Crystal Well Integrated Graphics Controller
8086:0D16=Intel Crystal Well Integrated Graphics Controller
8086:0D22=Intel Crystal Well Integrated Iris Pro Graphics 5200
8086:0D26=Intel Crystal Well Integrated Graphics Controller
8086:0D36=Intel Crystal Well Integrated Graphics Controller
8086:0F31=Intel Atom Processor Z36xxx/Z37xxx Series Graphics & Display
8086:1132=Intel 82815 Chipset Graphics Controller (CGC)
8086:1240=Intel 82752 (752) AGP Graphics Accelerator
8086:1602=Intel Broadwell-U Integrated Graphics
8086:1606=Intel HD Graphics
8086:160A=Intel Broadwell-U Integrated Graphics
8086:160B=Intel Broadwell-U Integrated Graphics
8086:160D=Intel Broadwell-U Integrated Graphics
8086:160E=Intel Broadwell-U Integrated Graphics
8086:1612=Intel HD Graphics 5600
8086:1616=Intel HD Graphics 5500
8086:161A=Intel Broadwell-U Integrated Graphics
8086:161B=Intel Broadwell-U Integrated Graphics
8086:161D=Intel Broadwell-U Integrated Graphics
8086:161E=Intel HD Graphics 5300
8086:1622=Intel Iris Pro Graphics 6200
8086:1626=Intel HD Graphics 6000
8086:162A=Intel Iris Pro Graphics P6300
8086:162B=Intel Iris Graphics 6100
8086:162D=Intel Broadwell-U Integrated Graphics
8086:162E=Intel Broadwell-U Integrated Graphics
8086:1632=Intel Broadwell-U Integrated Graphics
8086:1636=Intel Broadwell-U Integrated Graphics
8086:163A=Intel Broadwell-U Integrated Graphics
8086:163B=Intel Broadwell-U Integrated Graphics
8086:163D=Intel Broadwell-U Integrated Graphics
8086:163E=Intel Broadwell-U Integrated Graphics
8086:1902=Intel HD Graphics 510
8086:1906=Intel HD Graphics 510
8086:190B=Intel HD Graphics 510
8086:1912=Intel HD Graphics 530
8086:1916=Intel HD Graphics 520
8086:191B=Intel HD Graphics 530
8086:191D=Intel HD Graphics P530
8086:191E=Intel HD Graphics 515
8086:1921=Intel HD Graphics 520
8086:1923=Intel HD Graphics 535
8086:1926=Intel Iris Graphics 540
8086:1927=Intel Iris Graphics 550
8086:192B=Intel Iris Graphics 555
8086:192D=Intel Iris Graphics P555
8086:1932=Intel Iris Pro Graphics 580
8086:193A=Intel Iris Pro Graphics P580
8086:193B=Intel Iris Pro Graphics 580
8086:193D=Intel Iris Pro Graphics P580
8086:22B0=Intel Atom/Celeron/Pentium Processor x5-E8000/J3xxx/N3xxx Integrated Graphics Controller
8086:22B1=Intel Atom/Celeron/Pentium Processor x5-E8000/J3xxx/N3xxx Integrated Graphics Controller
8086:2562=Intel Brookdale-G
8086:2572=Intel 82865G Integrated Graphics Controller
8086:2582=Intel 82915G/GV/910GL Integrated Graphics Controller
8086:258A=Intel E7221 Integrated Graphics Controller
8086:2592=Intel Mobile 915GM/GMS/910GML Express Graphics Controller
8086:2772=Intel 82945G/GZ Integrated Graphics Controller
8086:2776=Intel 82945G/GZ Integrated Graphics Controller
8086:2780=Intel Grantsdale
8086:2782=Intel 82915G Integrated Graphics Controller
8086:2792=Intel Mobile 915GM/GMS/910GML Express Graphics Controller
8086:27A2=Intel Mobile 945GM/GMS, 943/940GML Express Integrated Graphics Controller
8086:27A6=Intel Mobile 945GM/GMS/GME, 943/940GML Express Integrated Graphics Controller
8086:27AE=Intel Mobile 945GSE Express Integrated Graphics Controller
8086:2972=Intel 82946GZ/GL Integrated Graphics Controller
8086:2973=Intel 82946GZ/GL Integrated Graphics Controller
8086:2982=Intel 82G35 Express Integrated Graphics Controller
8086:2983=Intel 82G35 Express Integrated Graphics Controller
8086:2992=Intel 82Q963/Q965 Integrated Graphics Controller
8086:2993=Intel 82Q963/Q965 Integrated Graphics Controller
8086:29A2=Intel 82G965 Integrated Graphics Controller
8086:29A3=Intel 82G965 Integrated Graphics Controller
8086:29B2=Intel 82Q35 Express Integrated Graphics Controller
8086:29B3=Intel 82Q35 Express Integrated Graphics Controller
8086:29C2=Intel 82G33/G31 Express Integrated Graphics Controller
8086:29C3=Intel 82G33/G31 Express Integrated Graphics Controller
8086:29D2=Intel 82Q33 Express Integrated Graphics Controller
8086:29D3=Intel 82Q33 Express Integrated Graphics Controller
8086:2A02=Intel Mobile GM965/GL960 Integrated Graphics Controller (primary)
8086:2A03=Intel Mobile GM965/GL960 Integrated Graphics Controller (secondary)
8086:2A12=Intel Mobile GME965/GLE960 Integrated Graphics Controller
8086:2A13=Intel Mobile GME965/GLE960 Integrated Graphics Controller
8086:2A41=Intel Mobile 4 Series Chipset PCI Express Graphics Port
8086:2A42=Intel Mobile 4 Series Chipset Integrated Graphics Controller
8086:2A43=Intel Mobile 4 Series Chipset Integrated Graphics Controller
8086:2E02=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E03=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E12=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E13=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E22=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E23=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E32=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E33=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E42=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E43=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E5B=Intel Graphics Media Accelerator 500 Graphics
8086:2E92=Intel 4 Series Chipset Integrated Graphics Controller
8086:2E93=Intel 4 Series Chipset Integrated Graphics Controller
8086:3184=Intel UHD Graphics 605
8086:3185=Intel UHD Graphics 600
8086:3577=Intel 82830M/MG Integrated Graphics Controller
8086:3582=Intel 82852/855GM Integrated Graphics Device
8086:358E=Intel 82854 GMCH Integrated Graphics Device
8086:3E90=Intel UHD Graphics 610
8086:3E91=Intel UHD Graphics 630
8086:3E92=Intel UHD Graphics 630
8086:3E93=Intel UHD Graphics 610
8086:3E94=Intel UHD Graphics P630
8086:3E96=Intel UHD Graphics P630
8086:3E98=Intel UHD Graphics 630
8086:3E9A=Intel UHD Graphics P630
8086:3E9B=Intel UHD Graphics 630
8086:3E9C=Intel UHD Graphics 610
8086:3EA0=Intel UHD Graphics 620
8086:3EA1=Intel UHD Graphics 610
8086:3EA5=Intel Iris Plus Graphics 655
8086:3EA6=Intel Iris Plus Graphics 645
8086:3EA8=Intel Iris Plus Graphics 655
8086:3EA9=Intel UHD Graphics 620
8086:4100=Intel Moorestown Graphics and Video
8086:4108=Intel Atom Processor E6xx Integrated Graphics Controller
8086:4109=Intel Atom Processor E6xx Integrated Graphics Controller
8086:410A=Intel Atom Processor E6xx Integrated Graphics Controller
8086:410B=Intel Atom Processor E6xx Integrated Graphics Controller
8086:410C=Intel Atom Processor E6xx Integrated Graphics Controller
8086:410D=Intel Atom Processor E6xx Integrated Graphics Controller
8086:410E=Intel Atom Processor E6xx Integrated Graphics Controller
8086:410F=Intel Atom Processor E6xx Integrated Graphics Controller
8086:4555=Intel UHD Graphics Gen11 16EU
8086:4571=Intel UHD Graphics Gen11 32EU
8086:4626=Intel Alder Lake-P Integrated Graphics Controller
8086:4628=Intel UHD Graphics
8086:462A=Intel UHD Graphics
8086:4636=Intel UHD Graphics
8086:4638=Intel UHD Graphics
8086:463A=Intel UHD Graphics
8086:4680=Intel UHD Graphics 770
8086:4682=Intel UHD Graphics 730
8086:4688=Intel UHD Graphics 770
8086:468A=Intel UHD Graphics
8086:468B=Intel UHD Graphics
8086:4690=Intel UHD Graphics 770
8086:4692=Intel UHD Graphics 730
8086:4693=Intel UHD Graphics 710
8086:46A1=Intel UHD Graphics
8086:46A3=Intel UHD Graphics
8086:46A6=Intel Iris Xe Graphics
8086:46A8=Intel Iris Xe Graphics
8086:46AA=Intel Iris Xe Graphics
8086:46B0=Intel Iris Xe Graphics
8086:46B1=Intel Iris Xe Graphics
8086:46B3=Intel UHD Graphics
8086:46B6=Intel Iris Xe Graphics
8086:46B8=Intel Iris Xe Graphics
8086:46BA=Intel Iris Xe Graphics
8086:46C1=Intel Iris Xe Graphics
8086:46C3=Intel UHD Graphics
8086:46D0=Intel UHD Graphics
8086:46D1=Intel UHD Graphics
8086:46D2=Intel UHD Graphics
8086:46D3=Intel Graphics
8086:46D4=Intel Graphics
8086:4905=Intel Iris Xe MAX Graphics
8086:4906=Intel Iris Xe Pod
8086:4907=Intel Server GPU SG-18M
8086:4908=Intel Iris Xe Graphics
8086:4909=Intel Iris Xe MAX 100
8086:4C8A=Intel UHD Graphics 750
8086:4C8B=Intel UHD Graphics 730
8086:4C90=Intel UHD Graphics P750
8086:4C9A=Intel UHD Graphics
8086:4E55=Intel UHD Graphics
8086:4E61=Intel UHD Graphics
8086:4E71=Intel UHD Graphics
8086:4F80=Intel Xe Graphics
8086:4F81=Intel Xe Graphics
8086:4F82=Intel Xe Graphics
8086:4F83=Intel Xe Graphics
8086:4F84=Intel Xe Graphics
8086:4F85=Intel Xe Graphics
8086:4F86=Intel Xe Graphics
8086:4F87=Intel Xe Graphics
8086:4F88=Intel Xe Graphics
8086:4F89=Intel Xe Graphics
8086:4F8C=Intel Xe Graphics
8086:5002=Intel LE80578 Graphics Processor Unit
8086:5690=Intel Arc A770M
8086:5691=Intel Arc A730M
8086:5692=Intel Arc A550M
8086:5693=Intel Arc A370M
8086:5694=Intel Arc A350M
8086:5695=Intel Iris Xe MAX A200M
8086:5696=Intel Arc A570M
8086:5697=Intel Arc A530M
8086:5698=Intel Arc Xe Graphics
8086:56A0=Intel Arc A770
8086:56A1=Intel Arc A750
8086:56A2=Intel Arc A580
8086:56A3=Intel Arc Xe Graphics
8086:56A4=Intel Arc Xe Graphics
8086:56A5=Intel Arc A380
8086:56A6=Intel Arc A310
8086:56A7=Intel Arc Xe Graphics
8086:56A8=Intel Arc Xe Graphics
8086:56A9=Intel Arc Xe Graphics
8086:56B0=Intel Arc Pro A30M
8086:56B1=Intel Arc Pro A40/A50
8086:56B2=Intel Arc Pro A60M
8086:56B3=Intel Arc Pro A60
8086:56BA=Intel Arc A380E
8086:56BB=Intel Arc A310E
8086:56BC=Intel Arc A370E
8086:56BD=Intel Arc A350E
8086:56BE=Intel Arc A750E
8086:56BF=Intel Arc A580E
8086:56C0=Intel Data Center GPU Flex 170
8086:56C1=Intel Data Center GPU Flex 140
8086:56C2=Intel Data Center GPU Flex 170V
8086:5902=Intel HD Graphics 610
8086:5906=Intel HD Graphics 610
8086:590B=Intel HD Graphics 610
8086:5912=Intel HD Graphics 630
8086:5916=Intel HD Graphics 620
8086:5917=Intel UHD Graphics 620
8086:591B=Intel HD Graphics 630
8086:591C=Intel UHD Graphics 615
8086:591D=Intel HD Graphics P630
8086:591E=Intel HD Graphics 615
8086:5921=Intel HD Graphics 620
8086:5923=Intel HD Graphics 635
8086:5926=Intel Iris Plus Graphics 640
8086:5927=Intel Iris Plus Graphics 650
8086:5A84=Intel HD Graphics 505
8086:5A85=Intel HD Graphics 500
8086:6420=Intel Graphics
8086:64A0=Intel Core Ultra 200V Series Processors Arc Graphics 130V/140V GPU
8086:64B0=Intel Graphics
8086:7120=Intel 82810 GMCH (Graphics Memory Controller Hub)
8086:7121=Intel 82810 (CGC) Chipset Graphics Controller
8086:7122=Intel 82810 DC-100 (GMCH) Graphics Memory Controller Hub
8086:7123=Intel 82810 DC-100 (CGC) Chipset Graphics Controller
8086:7124=Intel 82810E DC-133 (GMCH) Graphics Memory Controller Hub
8086:7125=Intel 82810E DC-133 (CGC) Chipset Graphics Controller
8086:7126=Intel 82810 DC-133 System and Graphics Controller
8086:7128=Intel 82810-M DC-100 System and Graphics Controller
8086:712A=Intel 82810-M DC-133 System and Graphics Controller
8086:7800=Intel 82740 (i740) AGP Graphics Accelerator
8086:7D40=Intel Graphics
8086:7D41=Intel Graphics
8086:7D45=Intel Graphics
8086:7D51=Intel Arc Pro 130T/140T
8086:7D55=Intel Arc Graphics
8086:7D60=Intel Graphics
8086:7D67=Intel Graphics
8086:7DD1=Intel Graphics
8086:7DD5=Intel Graphics
8086:8108=Intel Poulsbo
8086:8109=Intel Poulsbo
8086:8182=Intel Atom Processor E6xx Integrated Graphics Controller
8086:87C0=Intel UHD Graphics 617
8086:87CA=Intel UHD Graphics 617
8086:8A51=Intel Iris Plus Graphics G7 (Ice Lake)
8086:8A52=Intel Iris Plus Graphics G7
8086:8A53=Intel Iris Plus Graphics G7
8086:8A56=Intel Iris Plus Graphics G1 (Ice Lake)
8086:8A58=Intel UHD Graphics G1
8086:8A5A=Intel Iris Plus Graphics G4 (Ice Lake)
8086:8A5C=Intel Iris Plus Graphics G4 (Ice Lake)
8086:9840=Intel UHD Graphics
8086:9841=Intel UHD Graphics
8086:9A40=Intel Iris Xe Graphics
8086:9A49=Intel Iris Xe Graphics
8086:9A60=Intel UHD Graphics
8086:9A68=Intel UHD Graphics
8086:9A70=Intel UHD Graphics
8086:9B21=Intel UHD Graphics 620
8086:9B41=Intel UHD Graphics
8086:9BA4=Intel UHD Graphics 610
8086:9BA8=Intel UHD Graphics 610
8086:9BAA=Intel Comet Lake UHD Graphics
8086:9BAC=Intel Comet Lake UHD Graphics
8086:9BC4=Intel UHD Graphics
8086:9BC5=Intel UHD Graphics 630
8086:9BC6=Intel UHD Graphics P630
8086:9BC8=Intel UHD Graphics 630
8086:9BCA=Intel Comet Lake UHD Graphics
8086:9BCC=Intel Comet Lake UHD Graphics
8086:9BE6=Intel UHD Graphics P630
8086:9BF6=Intel UHD Graphics P630
8086:A001=Intel Atom Processor D4xx/D5xx/N4xx/N5xx Integrated Graphics Controller
8086:A002=Intel Atom Processor D4xx/D5xx/N4xx/N5xx Integrated Graphics Controller
8086:A011=Intel Atom Processor D4xx/D5xx/N4xx/N5xx Integrated Graphics Controller
8086:A012=Intel Atom Processor D4xx/D5xx/N4xx/N5xx Integrated Graphics Controller
8086:A720=Intel UHD Graphics
8086:A721=Intel UHD Graphics
8086:A780=Intel UHD Graphics 770
8086:A781=Intel Raptor Lake-S UHD Graphics
8086:A782=Intel Raptor Lake-S UHD Graphics
8086:A783=Intel Raptor Lake-S UHD Graphics
8086:A788=Intel Raptor Lake-S UHD Graphics
8086:A789=Intel Raptor Lake-S UHD Graphics
8086:A78A=Intel Raptor Lake-S UHD Graphics
8086:A78B=Intel Raptor Lake-S UHD Graphics
8086:A7A0=Intel Iris Xe Graphics
8086:A7A1=Intel Iris Xe Graphics
8086:A7A8=Intel UHD Graphics
8086:A7A9=Intel UHD Graphics
8086:A7AA=Intel Graphics
8086:A7AB=Intel Graphics
8086:A7AC=Intel Graphics
8086:A7AD=Intel Graphics
8086:B080=Intel Arc B390
8086:B081=Intel Arc B370
8086:B082=Intel Arc B390
8086:B083=Intel Arc B370
8086:B084=Intel Arc Pro B390
8086:B085=Intel Arc Pro B370
8086:B086=Intel Arc Pro B390
8086:B087=Intel Arc Pro B370
8086:B08F=Intel Graphics
8086:B090=Intel Graphics
8086:B0A0=Intel Graphics
8086:B0B0=Intel Graphics
8086:B0FF=Intel Graphics
8086:B640=Intel Graphics
8086:E202=Intel Graphics
8086:E20B=Intel Arc B580
8086:E20C=Intel Arc B570
8086:E20D=Intel Graphics
8086:E210=Intel Graphics
8086:E211=Intel Arc Pro B60
8086:E212=Intel Arc Pro B50
8086:E215=Intel Graphics
8086:E216=Intel Graphics
8086:E220=Intel Graphics
8086:E221=Intel Graphics
8086:E222=Intel Arc Pro B65
8086:E223=Intel Arc Pro B70
8086:FD80=Intel Graphics
8086:FD81=Intel Graphics";
    }


    internal static class InstallerCore
    {
        private static readonly Regex PciRegex = new Regex(@"PCI\\VEN_([0-9A-Fa-f]{4})&DEV_([0-9A-Fa-f]{4})", RegexOptions.IgnoreCase);

        // <= 10th Gen Core / older Atom, Pentium, Celeron: only legacy 101.2140 line.
        private static readonly HashSet<string> IntelLegacyDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "9BC8","9BC5","9BC4","9BC6","9BC7","9BCA","9BCB","9BCC","9BCD","9BC0","9BC1","9BC2","9BC3",
            "3E92","3E91","3E90","3E93","3E94","3E95","3E96","3E98","3E99","3E9A","3E9B","3E9C",
            "5917","5916","5915","5914","5913","5912","5902","5901","5900",
            "4122","4126","0412","0416","041E","0422","0426","0BE2","0BE1","0BE3","0BE5",
            "3E8A","3E8B","3E8C","3E8D","3E8E","3E8F","9BA0","9BA1","9BA2","9BA3","9BA4","9BA5",
            "3185","3184","1916","1917","1912","1932","193B","1926","1927","192B",
            "4555","4571"
        };

        // 11th-14th Gen Core processor graphics (Tiger/Rocket/Alder/Raptor Lake, Twin Lake, DG1):
        // Intel moved these to the legacy 101.7xxx branch (14_win_101.7095.exe).
        private static readonly HashSet<string> IntelGen11To14Devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // 11th Gen Tiger Lake / Tiger Lake-H
            "9A40","9A49","9A50","9A51","9A52","9A53","9A54","9A55","9A56","9A57","9A58","9A59",
            "9A5A","9A5B","9A5C","9A5D","9A5E","9A5F","9A60","9A68","9A70","9A78","9A7F",
            // 11th Gen Rocket Lake
            "4C8A","4C8B","4C8C","4C8D","4C8E","4C8F","4C90","4C9A",
            // 12th Gen Alder Lake (includes UHD 730 4692 / UHD 770 4680)
            "4626","4628","462A","4636","4638","463A",
            "4680","4682","4688","468A","468B","4690","4692","4693",
            "46A1","46A3","46A6","46A8","46AA","46B0","46B1","46B3","46B6","46B8","46BA",
            "46C1","46C3","46D0","46D1","46D2","46D3","46D4",
            // Iris Xe DG1 discrete
            "4905","4906","4908","4909",
            // Alder Lake-N / Twin Lake
            "4E55","4E61","4E71","4F80","4F81","4F82","4F83","4F84","4F85","4F86","4F87",
            "4F88","4F89","4F8C","4F8D","4F8E","4F8F",
            // 13th / 14th Gen Raptor Lake
            "A720","A721","A780","A781","A782","A783","A788","A789","A78A","A78B",
            "A7A0","A7A1","A7A8","A7A9","A7AA","A7AB","A7AC","A7AD","A7AE","A7AF"
        };

        // Arc discrete GPUs + Core Ultra integrated Arc GPUs (Meteor/Lunar/Arrow/Panther Lake) + Wildcat Lake:
        // Intel serves these with the Arc 101.9xxx branch (arc_win_101.9261.exe).
        private static readonly HashSet<string> IntelArcDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "56A0","56A1","56A2","56A3","56A4","56A5","56A6","56A7","56A8","56A9","56AA","56AB","56AC","56AD","56AE","56AF",
            "56B0","56B1","56B2","56B3","56BA","56BB","56BC","56BD","56BE","56BF",
            "56C0","56C1","56C2",
            "5690","5691","5692","5693","5694","5695","5696","5697","5698",
            "7D00","7D01","7D02","7D03","7D04","7D05","7D06","7D07","7D08","7D09","7D0A","7D0B","7D0C","7D0D","7D0E","7D0F",
            "7D40","7D41","7D45","7D51","7D55","7D60","7D67","7DD1","7DD5",
            "E202","E20B","E20C","E20D","E20E","E20F","E210","E211","E212","E215","E216","E220","E221","E222","E223","E21A","E21B","E21C",
            "B080","B081","B082","B083","B084","B085","B086","B087","B08F","B090","B0A0","B0B0","B0FF"
        };

        public static bool IsElevated()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static string GetLocalLogPath(AppConfig cfg)
        {
            return Path.Combine(Environment.ExpandEnvironmentVariables(cfg.LocalDir), cfg.LogName);
        }

        public static void AppendLog(string logFile, string message, bool warning, Action<string> onLog)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + (warning ? "! " : "  ") + message;
            if (onLog != null) onLog(line);
            if (!string.IsNullOrEmpty(logFile))
            {
                try { File.AppendAllText(logFile, line + Environment.NewLine, new UTF8Encoding(true)); }
                catch { }
            }
        }

        public static List<DriverCandidate> ScanShare(AppConfig cfg)
        {
            List<DriverCandidate> result = new List<DriverCandidate>();
            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            string[] files;
            try { files = Directory.GetFiles(share, "*.exe", SearchOption.TopDirectoryOnly); }
            catch (Exception) { return result; }

            foreach (string file in files)
            {
                DriverCandidate c = ParseCandidate(Path.GetFileName(file), file, cfg);
                if (c != null) result.Add(c);
            }
            return result;
        }

        private static DriverCandidate ParseCandidate(string name, string fullPath, AppConfig cfg)
        {
            string family = null, label = null, versionText = null;
            Match m;

            m = Regex.Match(name, @"^(\d{3}\.\d{2})-desktop-.*\.exe$", RegexOptions.IgnoreCase);
            if (m.Success) { family = "Nvidia"; label = "NVIDIA"; versionText = m.Groups[1].Value; }

            if (family == null && Regex.IsMatch(name, @"^whql-amd-.*vega-polaris.*\.exe$", RegexOptions.IgnoreCase))
            {
                m = Regex.Match(name, @"adrenalin-edition-(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase);
                if (m.Success) { family = "AMD_Vega"; label = "AMD Vega/Polaris"; versionText = m.Groups[1].Value; }
            }
            if (family == null && Regex.IsMatch(name, @"^whql-amd-.*-win11-a\.exe$", RegexOptions.IgnoreCase))
            {
                m = Regex.Match(name, @"adrenalin-edition-(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase);
                if (m.Success) { family = "AMD_A"; label = "AMD RDNA1/2 (A包)"; versionText = m.Groups[1].Value; }
            }
            if (family == null && Regex.IsMatch(name, @"^whql-amd-.*-win11-b\.exe$", RegexOptions.IgnoreCase))
            {
                m = Regex.Match(name, @"adrenalin-edition-(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase);
                if (m.Success) { family = "AMD_B"; label = "AMD RDNA3/4 (B包)"; versionText = m.Groups[1].Value; }
            }
            if (family == null && Regex.IsMatch(name, @"^6500XT.*\.exe$", RegexOptions.IgnoreCase))
            {
                m = Regex.Match(name, @"网吧驱动(\d+)\.Q(\d+)\.(\d+)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    family = "AMD_6500XT"; label = "AMD 6500XT/7650GRE";
                    versionText = m.Groups[1].Value + ".Q" + m.Groups[2].Value + "." + m.Groups[3].Value;
                }
            }
            if (family == null)
            {
                // Intel publishes two separate generic driver lines:
                //   14_win_101.7xxx.exe / gfx_win_101.7xxx.exe -> 11th-14th Gen processor graphics
                //   arc_win_101.9xxx.exe / gfx_win_101.9xxx.exe -> Arc & Core Ultra graphics
                m = Regex.Match(name, @"^(?:gfx|14|arc)_win_(\d+\.\d+)\.exe$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    family = "Intel";
                    string prefix = name.Substring(0, name.IndexOf('_')).ToUpperInvariant();
                    label = prefix == "ARC" ? "Intel Arc / Core Ultra"
                          : prefix == "14" ? "Intel 11-14th Gen"
                          : "Intel Graphics";
                    versionText = m.Groups[1].Value;
                }
            }
            if (family == null) return null;

            int[] ver = new int[0];
            if (family == "AMD_6500XT")
            {
                m = Regex.Match(name, @"网吧驱动(\d+)\.Q(\d+)\.(\d+)", RegexOptions.IgnoreCase);
                ver = new int[] { int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                                  int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                                  int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) };
            }
            else ver = VersionUtil.ParseVersion(versionText);

            string argsKey = cfg.Args.ContainsKey(family) ? family : "Intel";
            return new DriverCandidate
            {
                Family = family,
                Label = label,
                FileName = name,
                FullPath = fullPath,
                VersionText = versionText,
                Version = ver,
                LastWriteUtc = SafeGetLastWriteUtc(fullPath),
                Size = SafeGetLength(fullPath),
                Args = cfg.Args.ContainsKey(argsKey) ? cfg.Args[argsKey] : ""
            };
        }

        private static DateTime SafeGetLastWriteUtc(string path)
        {
            try { return File.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        private static long SafeGetLength(string path)
        {
            try { return new FileInfo(path).Length; }
            catch { return 0; }
        }

        public static List<DetectedGpu> DetectGpus(AppConfig cfg)
        {
            List<DetectedGpu> list = new List<DetectedGpu>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID, DriverVersion, Status FROM Win32_VideoController"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    string pnp = GetStr(obj, "PNPDeviceID");
                    Match m = PciRegex.Match(pnp);
                    if (!m.Success) continue;

                    DetectedGpu g = new DetectedGpu();
                    g.Name = GetStr(obj, "Name");
                    g.PnpId = pnp;
                    g.VendorId = m.Groups[1].Value.ToUpperInvariant();
                    g.DeviceId = m.Groups[2].Value.ToUpperInvariant();
                    g.DriverVersion = GetStr(obj, "DriverVersion");
                    g.Status = GetStr(obj, "Status");
                    seen.Add(pnp);
                    ResolveGpuFamily(g, cfg);
                    if (g.Family != null)
                    {
                        ApplyOfflineName(g);
                        list.Add(g);
                    }
                }
            }

            // Fallback for a fresh install: Windows may expose the card only as a
            // PnP display controller (class code 0300) while Win32_VideoController
            // reports ROOT\BASICDISPLAY without a PCI VEN/DEV.
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID, Status FROM Win32_PnPEntity WHERE (PNPClass='Display' OR PNPDeviceID LIKE '%CC_0300%')"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string pnp = GetStr(obj, "PNPDeviceID");
                        Match m = PciRegex.Match(pnp);
                        if (!m.Success) continue;
                        string vid = m.Groups[1].Value.ToUpperInvariant();
                        string did = m.Groups[2].Value.ToUpperInvariant();
                        if (!seen.Add(pnp)) continue;

                        DetectedGpu g = new DetectedGpu();
                        g.Name = GetStr(obj, "Name");
                        g.PnpId = pnp;
                        g.VendorId = vid;
                        g.DeviceId = did;
                        g.DriverVersion = "";
                        g.Status = GetStr(obj, "Status");
                        ResolveGpuFamily(g, cfg);
                        if (g.Family != null)
                        {
                            ApplyOfflineName(g);
                            list.Add(g);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static void ApplyOfflineName(DetectedGpu g)
        {
            string offlineName = GpuNameDb.Lookup(g.VendorId, g.DeviceId);
            if (offlineName != null && IsGenericDisplayName(g.Name))
            {
                g.Name = offlineName + "（离线识别）";
                g.NameResolvedOffline = true;
            }
        }

        private static string GetStr(ManagementObject obj, string prop)
        {
            try { object v = obj[prop]; return v == null ? "" : v.ToString().Trim(); }
            catch { return ""; }
        }

        private static bool IsGenericDisplayName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string s = name.Trim();
            if (s.Equals("显示适配器", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("Display Adapter", StringComparison.OrdinalIgnoreCase)) return true;
            string[] generic = new string[]
            {
                "Microsoft 基本显示适配器", "Microsoft Basic Display Adapter",
                "Microsoft Basic Render Driver", "Microsoft 基本呈现驱动程序",
                "标准 VGA 显示适配器", "Standard VGA Graphics Adapter",
                "VGA 兼容控制器", "VGA compatible controller",
                "Standard Display Adapter (VGA)", "未知设备", "Unclaimed"
            };
            foreach (string g in generic)
                if (s.IndexOf(g, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // AMD Vega / Polaris legacy graphics: Vega iGPU (Raven Ridge 2000G/3000G, Picasso, Renoir 4000G,
        // Cezanne 5000G), Vega discrete (Vega 56/64, Radeon VII) and Polaris discrete (RX 4xx/5xx).
        // AMD only serves these from the legacy "vega-polaris" Adrenalin package
        // (whql-amd-software-adrenalin-edition-<ver>-win11-may-vega-polaris.exe).
        private static readonly HashSet<string> AmdVegaDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Vega iGPU
            "15D8", "15DD", "1636", "1638",
            // Vega discrete
            "66AF", "687F",
            // Polaris 10 / 11 / 12 / 20 / 22 / 30
            "67C0", "67C2", "67C4", "67C7", "67CF", "67D0", "67DF", "67E0", "67E3", "67E8", "67EF", "67FF",
            "6860", "6861", "6862", "6863", "6864", "6867", "6868", "6869", "686C", "686D",
            "694C", "694E", "694F",
            "6980", "6981", "6985", "6987", "699F"
        };

        private static bool IsAmdVegaName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("Vega", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Polaris", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // AMD Adrenalin packages on the share are split by GPU architecture (not by APU/discrete):
        //   *-win11-a.exe        -> RDNA 1 + RDNA 2 (RX 5000/6000 dGPU, RDNA2 iGPU: 610M/680M/...)
        //   *-win11-b.exe        -> RDNA 3 / 3.5 / 4 (RX 7000/9000 dGPU, 780M/890M/8060S/...)
        //   *-vega-polaris.exe   -> legacy Vega + Polaris (Vega iGPU 2000G-5000G, RX Vega, RX 4xx/5xx)
        //   (a "-c" combined a+b package exists on amd.com but is not published on the share)
        // Verified against published package metadata:
        //   DEV_13C0 (Granite Ridge, RDNA2) & DEV_164E (Raphael 610M) -> -win11-a.exe
        //   DEV_15BF (Phoenix 780M/760M, RDNA3)                       -> -win11-b.exe
        private static readonly HashSet<string> AmdRdna12Devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // RDNA1 dGPU (Navi 10/12/14): RX 5700/5600/5500, Pro W5700/W5500/W5300/5600M/V520
            "7310", "7312", "7319", "731B", "731F", "7340", "7341", "7347", "734F", "7360", "7362",
            // RDNA2 dGPU (Navi 21/22/23/24): RX 6950/6900/6800/6700/6650/6600, RX 6300/6400,
            // Pro W6900X/W6800/W6600/W6500M/W6400/W6300/V620
            "73A1", "73A2", "73A3", "73A5", "73AB", "73AE", "73AF", "73BF", "73DF", "73E1", "73E3", "73EF", "73FF",
            "7421", "7422", "7423", "7424",
            // RDNA2 iGPU: Raphael/Hawk Point 610M (164E), Granite Ridge (13C0),
            // Mendocino 610M (1506), Rembrandt 680M/660M (1681)
            "13C0", "164E", "1506", "1681"
        };

        private static readonly HashSet<string> AmdRdna34Devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // RDNA3 dGPU (Navi 31/32/33): RX 7900/7800/7700/7650/7600/7500/7400/7300 series,
            // Pro W7900/W7800/W7700/W7600/W7500/W7400, PRO V710
            "7448", "7449", "744A", "744B", "744C", "745E", "7460", "7461", "7470", "747E",
            "7480", "7483", "7487", "7489", "748B", "7499", "749F", "73F0",
            // RDNA4 dGPU (Navi 48/44): RX 9070/9070 XT/9070 GRE/9060 XT/9050, AI PRO R9700
            "7550", "7551", "7590",
            // RDNA3 / 3.5 iGPU: Phoenix/Hawk Point 780M/760M (15BF, 1900), Phoenix2 740M/760M (15C8, 1901),
            // Strix Point 890M/880M (150E), Strix Halo 8060S/8050S (1586), Krackan 860M/840M (1114, 1902)
            "15BF", "15C8", "1900", "1901", "1902", "1114", "150E", "1586"
        };

        private static bool IsAmdRdna34Name(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return Regex.IsMatch(name, @"RX\s*[79]\d{3}", RegexOptions.IgnoreCase)
                || Regex.IsMatch(name, @"Radeon\s*(?:\(TM\)\s*)?(?:7\d{2}M|8\d{2,3}[MS])", RegexOptions.IgnoreCase);
        }

        private static void ResolveGpuFamily(DetectedGpu g, AppConfig cfg)
        {
            switch (g.VendorId)
            {
                case "10DE":
                    g.Family = "Nvidia"; g.TierLabel = "NVIDIA GPU"; break;
                case "1002":
                    if (g.DeviceId == "743F")
                    {
                        // RX 6500 XT / 7650 GRE have a dedicated internet-cafe package on the share.
                        g.Family = "AMD_6500XT"; g.TierLabel = "AMD RX 6500XT/7650GRE";
                    }
                    else if (AmdVegaDevices.Contains(g.DeviceId) || IsAmdVegaName(g.Name))
                    {
                        g.Family = "AMD_Vega"; g.TierLabel = "AMD Vega/Polaris (legacy)";
                    }
                    else if (AmdRdna12Devices.Contains(g.DeviceId))
                    {
                        g.Family = "AMD_A"; g.TierLabel = "AMD RDNA1/2 (A包)";
                    }
                    else if (AmdRdna34Devices.Contains(g.DeviceId))
                    {
                        g.Family = "AMD_B"; g.TierLabel = "AMD RDNA3/4 (B包)";
                    }
                    else
                    {
                        // Unknown AMD device: guess from the marketing name, otherwise assume RDNA1/2.
                        if (IsAmdRdna34Name(g.Name))
                        {
                            g.Family = "AMD_B"; g.TierLabel = "AMD 新设备 (按 RDNA3/4 B包 处理)";
                        }
                        else
                        {
                            g.Family = "AMD_A"; g.TierLabel = "AMD 新设备 (按 RDNA1/2 A包 处理)";
                        }
                    }
                    break;
                case "8086":
                    g.Family = "Intel";
                    if (IntelLegacyDevices.Contains(g.DeviceId))
                    {
                        g.TierLabel = "Intel 老平台 UHD/HD (≤10代)";
                        g.MaxVersion = cfg.IntelLegacyMax;
                    }
                    else if (IntelGen11To14Devices.Contains(g.DeviceId))
                    {
                        g.TierLabel = "Intel 11-14代核显 (7xxx)";
                        g.MaxVersion = cfg.IntelUhd750Max;
                    }
                    else if (IntelArcDevices.Contains(g.DeviceId))
                    {
                        g.TierLabel = "Intel Arc / Core Ultra (9xxx)";
                        g.MinVersion = cfg.IntelArcMin;
                    }
                    else
                    {
                        // Unknown Intel device: infer branch from the installed driver version when
                        // available; otherwise prefer the 11-14th Gen 7xxx line over Arc 9xxx to
                        // avoid installing an incompatible Arc package on mainstream iGPUs.
                        int[] drv = VersionUtil.ParseVersion(g.DriverVersion);
                        if (drv.Length >= 4 && drv[2] == 101 && drv[3] >= 9000)
                        {
                            g.TierLabel = "Intel 新设备 (按 Arc 9xxx 处理)";
                            g.MinVersion = cfg.IntelArcMin;
                        }
                        else if (drv.Length >= 4 && drv[2] == 101 && drv[3] <= 2999)
                        {
                            g.TierLabel = "Intel 新设备 (按老平台处理)";
                            g.MaxVersion = cfg.IntelLegacyMax;
                        }
                        else
                        {
                            g.TierLabel = "Intel 新设备 (按 11-14代 7xxx 处理)";
                            g.MaxVersion = cfg.IntelUhd750Max;
                        }
                    }
                    break;
                default:
                    g.Family = null; g.TierLabel = "Unsupported vendor " + g.VendorId; break;
            }
        }

        public static List<DriverCandidate> SelectDrivers(AppConfig cfg, List<DriverCandidate> candidates,
            List<DetectedGpu> gpus, Action<string> log)
        {
            List<DriverCandidate> selected = new List<DriverCandidate>();
            foreach (DetectedGpu g in gpus)
            {
                string familyKey = g.Family.StartsWith("Intel", StringComparison.Ordinal) ? "Intel" : g.Family;
                DriverCandidate best = candidates
                    .Where(c => c.Family == familyKey)
                    .Where(c => VersionUtil.CompareVersion(c.Version, g.MinVersion) >= 0)
                    .Where(c => VersionUtil.CompareVersion(c.Version, g.MaxVersion) <= 0)
                    .OrderByDescending(c => c.Version, VersionComparer.Instance)
                    .ThenByDescending(c => c.LastWriteUtc)
                    .ThenByDescending(c => c.FileName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                if (best == null)
                {
                    if (log != null) log("警告: " + g.Name + " (" + g.TierLabel + ") 无兼容驱动包");
                    continue;
                }

                string range = g.MinVersion != null || g.MaxVersion != null
                    ? " [兼容范围: " + VersionUtil.FormatVersion(g.MinVersion) + " ~ " + VersionUtil.FormatVersion(g.MaxVersion) + "]" : "";
                if (log != null) log("选择: " + g.Name + " -> " + best.FileName + " (v" + best.VersionText + ")" + range);

                if (!selected.Any(x => x.FullPath.Equals(best.FullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    DriverCandidate copy = best.Clone();
                    copy.Args = cfg.Args.ContainsKey(familyKey) ? cfg.Args[familyKey]
                              : cfg.Args.ContainsKey(g.Family) ? cfg.Args[g.Family] : "";
                    selected.Add(copy);
                }
            }
            return selected;
        }

        public static void CopyDriver(string src, string dst, int retries, Action<int> progress, Action<string> log)
        {
            Exception last = null;
            for (int attempt = 1; attempt <= retries; attempt++)
            {
                try
                {
                    long total = SafeGetLength(src);
                    using (FileStream input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024))
                    using (FileStream output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                    {
                        byte[] buffer = new byte[1024 * 1024];
                        long copied = 0;
                        int read;
                        int lastPercent = -1;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            copied += read;
                            if (total > 0)
                            {
                                int percent = (int)(copied * 100 / total);
                                if (percent / 10 != lastPercent / 10)
                                {
                                    lastPercent = percent;
                                    if (progress != null) progress(percent);
                                    if (log != null) log("复制进度: " + percent + "% (" + FormatSize(copied) + "/" + FormatSize(total) + ")");
                                }
                            }
                        }
                    }
                    if (total > 0 && new FileInfo(dst).Length != total)
                        throw new IOException("复制后文件大小校验不一致");
                    if (progress != null) progress(100);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (log != null) log("! 第 " + attempt + "/" + retries + " 次复制失败: " + ex.Message);
                    Thread.Sleep(1000 * attempt);
                }
            }
            throw new IOException("复制失败（已重试 " + retries + " 次）: " + (last == null ? "" : last.Message));
        }

        private static string FormatSize(long bytes)
        {
            return (bytes / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        public static int RunInstaller(string path, string args, int timeoutMinutes, Action<string> log)
        {
            if (log != null) log("启动安装: " + Path.GetFileName(path));
            ProcessStartInfo psi = new ProcessStartInfo(path, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = false;
            psi.WorkingDirectory = Path.GetDirectoryName(path);
            using (Process p = Process.Start(psi))
            {
                if (p == null) { if (log != null) log("! 无法启动安装进程"); return -1; }
                if (!p.WaitForExit(timeoutMinutes * 60 * 1000))
                {
                    if (log != null) log("! 安装超过 " + timeoutMinutes + " 分钟未完成，已停止等待。");
                    return -2;
                }
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        public static void AppendRemoteLog(AppConfig cfg, string logFile, Action<string> log)
        {
            if (!cfg.UploadLog || string.IsNullOrEmpty(cfg.RemoteLog)) return;
            try
            {
                string content = File.ReadAllText(logFile, Encoding.UTF8);
                File.AppendAllText(Environment.ExpandEnvironmentVariables(cfg.RemoteLog), content, new UTF8Encoding(true));
                if (log != null) log("日志已同步至共享目录: " + cfg.RemoteLog);
            }
            catch (Exception ex)
            {
                if (log != null) log("! 日志同步至共享目录失败（不影响安装）: " + ex.Message);
            }
        }
    }
}
