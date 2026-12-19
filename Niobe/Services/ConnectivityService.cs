using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace Niobe.Services
{
    public sealed record WifiNetworkInfo(
        string Ssid,
        int SignalPercent,
        bool IsSecured,
        bool IsConnected,
        bool IsSaved,
        WiFiAvailableNetwork? NativeNetwork);

    public sealed record WifiStatusSnapshot(
        bool HasAdapter,
        bool IsRadioOn,
        string? ConnectedSsid,
        int ConnectedSignal,
        bool HasEthernet,
        string? EthernetName,
        List<WifiNetworkInfo> Networks,
        string? StatusNote);

    public sealed record BluetoothDeviceInfo(
        string Id,
        string Name,
        bool IsConnected,
        bool IsPaired,
        bool IsBle,
        string Category,
        int? BatteryPercent,
        ulong? BluetoothAddress = null,
        int? RssiDbm = null,
        string? MacLabel = null);

    public sealed record BluetoothStatusSnapshot(
        bool HasAdapter,
        bool IsRadioOn,
        List<BluetoothDeviceInfo> PairedDevices,
        string? StatusNote);

    public sealed class ConnectivityService
    {
        private static readonly string[] BtExtraProps =
        {
            "System.Devices.Aep.IsConnected",
            "System.Devices.Aep.DeviceAddress",
            "System.Devices.Aep.Category",
            "System.Devices.Aep.Bluetooth.Le.BatteryPercentage",
            "System.Devices.Aep.ProtocolId",
            "System.Devices.Aep.SignalStrength"
        };

        private static readonly Regex NetshProfileRegex = new(@"^\s*(?:All User Profile|Все профили пользователей|User Profile|Профиль пользователя)\s*:\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex NetshSsidLineRegex = new(@"^\s*SSID(?:\s+\d+)?\s*:\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex NetshSignalRegex = new(@"^\s*(?:Signal|Сигнал)\s*:\s*(\d+)\s*%", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex NetshAuthRegex = new(@"^\s*(?:Authentication|Проверка подлинности)\s*:\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex NetshStateRegex = new(@"^\s*(?:State|Состояние)\s*:\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        #region Wi-Fi

        public async Task<WifiStatusSnapshot> GetWifiSnapshotAsync(bool rescan = false)
        {
            var (hasEth, ethName) = GetActiveEthernetInfo();
            bool hasAdapter = false;
            bool isRadioOn = true;
            string? connectedSsid = null;
            int connectedSignal = 0;
            string? statusNote = null;
            var netMap = new Dictionary<string, WifiNetworkInfo>(StringComparer.OrdinalIgnoreCase);

            var savedProfiles = await Task.Run(GetSavedWifiProfiles);

            try
            {
                var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
                var wifiRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                if (wifiRadio != null)
                {
                    hasAdapter = true;
                    isRadioOn = wifiRadio.State == RadioState.On;
                }
            }
            catch { }

            if (!hasAdapter)
            {
                try
                {
                    hasAdapter = NetworkInterface.GetAllNetworkInterfaces()
                        .Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
                }
                catch { }
            }

            if (hasAdapter && isRadioOn)
            {
                try
                {
                    var access = await WiFiAdapter.RequestAccessAsync().AsTask().ConfigureAwait(false);
                    if (access == WiFiAccessStatus.Allowed)
                    {
                        var adapters = await WiFiAdapter.FindAllAdaptersAsync().AsTask().ConfigureAwait(false);
                        if (adapters.Count > 0)
                        {
                            var adapter = adapters[0];
                            if (rescan)
                            {
                                var scanTask = adapter.ScanAsync().AsTask();
                                await Task.WhenAny(scanTask, Task.Delay(4000)).ConfigureAwait(false);
                            }

                            try
                            {
                                var connProfile = await adapter.NetworkAdapter.GetConnectedProfileAsync().AsTask().ConfigureAwait(false);
                                if (connProfile != null && connProfile.IsWlanConnectionProfile)
                                {
                                    connectedSsid = connProfile.WlanConnectionProfileDetails?.GetConnectedSsid();
                                }
                            }
                            catch { }

                            foreach (var av in adapter.NetworkReport.AvailableNetworks)
                            {
                                string ssid = (av.Ssid ?? "").Trim();
                                if (string.IsNullOrEmpty(ssid)) continue;

                                int sig = SignalBarsToPercent(av.SignalBars);
                                bool isSec = av.SecuritySettings.NetworkAuthenticationType != NetworkAuthenticationType.Open80211
                                             && av.SecuritySettings.NetworkAuthenticationType != NetworkAuthenticationType.None;
                                bool isConn = !string.IsNullOrEmpty(connectedSsid) && string.Equals(ssid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                                if (isConn) connectedSignal = Math.Max(connectedSignal, sig);

                                bool isSaved = savedProfiles.Contains(ssid) || isConn;
                                if (!netMap.TryGetValue(ssid, out var existing) || sig > existing.SignalPercent)
                                {
                                    netMap[ssid] = new WifiNetworkInfo(ssid, sig, isSec, isConn, isSaved, av);
                                }
                            }
                        }
                    }
                    else
                    {
                        statusNote = "Windows ограничил сканирование Wi-Fi — показаны данные netsh";
                    }
                }
                catch { }

                // Fallback / supplement via netsh wlan
                var (netshConnSsid, netshConnSig, netshNets) = await Task.Run(() => QueryWifiViaNetsh(savedProfiles));
                if (string.IsNullOrEmpty(connectedSsid) && !string.IsNullOrEmpty(netshConnSsid))
                {
                    connectedSsid = netshConnSsid;
                    connectedSignal = netshConnSig;
                }
                else if (!string.IsNullOrEmpty(connectedSsid) && netshConnSig > 0)
                {
                    connectedSignal = netshConnSig;
                }

                foreach (var n in netshNets)
                {
                    if (!netMap.TryGetValue(n.Ssid, out var existing))
                    {
                        netMap[n.Ssid] = n with
                        {
                            IsConnected = !string.IsNullOrEmpty(connectedSsid) && string.Equals(n.Ssid, connectedSsid, StringComparison.OrdinalIgnoreCase)
                        };
                    }
                    else if (n.SignalPercent > existing.SignalPercent)
                    {
                        netMap[n.Ssid] = existing with
                        {
                            SignalPercent = n.SignalPercent,
                            IsConnected = existing.IsConnected || (!string.IsNullOrEmpty(connectedSsid) && string.Equals(existing.Ssid, connectedSsid, StringComparison.OrdinalIgnoreCase))
                        };
                    }
                }

                if (!string.IsNullOrEmpty(connectedSsid) && !netMap.ContainsKey(connectedSsid))
                {
                    netMap[connectedSsid] = new WifiNetworkInfo(connectedSsid, connectedSignal, true, true, true, null);
                }

                if (netMap.Count > 0)
                {
                    hasAdapter = true;
                }
            }

            var ordered = netMap.Values
                .OrderByDescending(n => n.IsConnected)
                .ThenByDescending(n => n.IsSaved)
                .ThenByDescending(n => n.SignalPercent)
                .ThenBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new WifiStatusSnapshot(hasAdapter, isRadioOn, connectedSsid, connectedSignal, hasEth, ethName, ordered, statusNote);
        }

        public async Task<bool> SetWifiRadioAsync(bool enabled)
        {
            try
            {
                var access = await Radio.RequestAccessAsync().AsTask().ConfigureAwait(false);
                if (access != RadioAccessStatus.Allowed) return false;
                var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
                var wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                if (wifi == null) return false;
                var res = await wifi.SetStateAsync(enabled ? RadioState.On : RadioState.Off).AsTask().ConfigureAwait(false);
                return res == RadioAccessStatus.Allowed;
            }
            catch
            {
                return false;
            }
        }

        public async Task<(bool Success, string Message)> ConnectWifiAsync(WifiNetworkInfo net, string? password = null)
        {
            if (net == null || string.IsNullOrWhiteSpace(net.Ssid))
                return (false, "Некорректное имя сети");

            // Try WinRT WiFiAdapter first if we have the native network object
            if (net.NativeNetwork != null)
            {
                try
                {
                    var access = await WiFiAdapter.RequestAccessAsync().AsTask().ConfigureAwait(false);
                    if (access == WiFiAccessStatus.Allowed)
                    {
                        var adapters = await WiFiAdapter.FindAllAdaptersAsync().AsTask().ConfigureAwait(false);
                        if (adapters.Count > 0)
                        {
                            var adapter = adapters[0];
                            WiFiConnectionResult result;
                            if (!string.IsNullOrEmpty(password))
                            {
                                var cred = new PasswordCredential { Password = password };
                                result = await adapter.ConnectAsync(net.NativeNetwork, WiFiReconnectionKind.Automatic, cred).AsTask().ConfigureAwait(false);
                            }
                            else
                            {
                                result = await adapter.ConnectAsync(net.NativeNetwork, WiFiReconnectionKind.Automatic).AsTask().ConfigureAwait(false);
                            }

                            return result.ConnectionStatus switch
                            {
                                WiFiConnectionStatus.Success => (true, $"Подключено к «{net.Ssid}»"),
                                WiFiConnectionStatus.InvalidCredential => (false, "Неверный пароль сети"),
                                WiFiConnectionStatus.Timeout => (false, "Превышено время ожидания"),
                                WiFiConnectionStatus.NetworkNotAvailable => (false, "Сеть недоступна"),
                                _ => (false, $"Не удалось подключиться ({result.ConnectionStatus})")
                            };
                        }
                    }
                }
                catch { }
            }

            // Fallback: netsh wlan connect
            return await Task.Run(() =>
            {
                string? tempXmlPath = null;
                try
                {
                    if (!net.IsSaved && !string.IsNullOrEmpty(password))
                    {
                        string ssidXml = SecurityElement.Escape(net.Ssid) ?? net.Ssid;
                        string passXml = SecurityElement.Escape(password) ?? password;
                        string hexSsid = Convert.ToHexString(Encoding.UTF8.GetBytes(net.Ssid));
                        string xml =
$@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
  <name>{ssidXml}</name>
  <SSIDConfig><SSID><hex>{hexSsid}</hex><name>{ssidXml}</name></SSID></SSIDConfig>
  <connectionType>ESS</connectionType>
  <connectionMode>auto</connectionMode>
  <MSM><security>
    <authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
    <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{passXml}</keyMaterial></sharedKey>
  </security></MSM>
</WLANProfile>";
                        tempXmlPath = Path.GetTempFileName();
                        File.WriteAllText(tempXmlPath, xml, Encoding.UTF8);
                        RunNetsh($"wlan add profile filename=\"{tempXmlPath}\" user=current");
                    }

                    string outText = RunNetsh($"wlan connect name=\"{net.Ssid}\"");
                    if (outText.Contains("successfully", StringComparison.OrdinalIgnoreCase) ||
                        outText.Contains("успешно", StringComparison.OrdinalIgnoreCase))
                    {
                        return (true, $"Подключение к «{net.Ssid}»...");
                    }
                    return (false, "Не удалось подключиться. Проверьте пароль или параметры Windows.");
                }
                catch (Exception ex)
                {
                    return (false, $"Ошибка подключения: {ex.Message}");
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempXmlPath) && File.Exists(tempXmlPath))
                    {
                        try { File.Delete(tempXmlPath); } catch { }
                    }
                }
            });
        }

        public async Task<bool> DisconnectWifiAsync()
        {
            bool any = false;
            try
            {
                var access = await WiFiAdapter.RequestAccessAsync().AsTask().ConfigureAwait(false);
                if (access == WiFiAccessStatus.Allowed)
                {
                    var adapters = await WiFiAdapter.FindAllAdaptersAsync().AsTask().ConfigureAwait(false);
                    if (adapters.Count > 0)
                    {
                        adapters[0].Disconnect();
                        any = true;
                    }
                }
            }
            catch { }

            try
            {
                await Task.Run(() => RunNetsh("wlan disconnect"));
                any = true;
            }
            catch { }

            return any;
        }

        private static (bool HasEthernet, string? Name) GetActiveEthernetInfo()
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet)
                        continue;

                    string desc = nic.Description.ToLowerInvariant();
                    string name = nic.Name.ToLowerInvariant();
                    if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("loopback") ||
                        desc.Contains("tap") || desc.Contains("tun") || desc.Contains("wintun") ||
                        name.Contains("vEthernet".ToLowerInvariant()) || name.Contains("happ") || name.Contains("tailscale"))
                        continue;

                    return (true, nic.Name);
                }
            }
            catch { }
            return (false, null);
        }

        private static HashSet<string> GetSavedWifiProfiles()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string output = RunNetsh("wlan show profiles");
                foreach (string line in output.Split('\n'))
                {
                    var m = NetshProfileRegex.Match(line.TrimEnd('\r'));
                    if (m.Success)
                    {
                        string name = m.Groups[1].Value.Trim();
                        if (!string.IsNullOrEmpty(name)) set.Add(name);
                    }
                }
            }
            catch { }
            return set;
        }

        private static (string? ConnectedSsid, int ConnectedSignal, List<WifiNetworkInfo> Networks) QueryWifiViaNetsh(HashSet<string> savedProfiles)
        {
            string? connSsid = null;
            int connSig = 0;
            var list = new List<WifiNetworkInfo>();

            try
            {
                string ifOut = RunNetsh("wlan show interfaces");
                bool connectedState = false;
                string? curSsid = null;
                int curSig = 0;

                foreach (string rawLine in ifOut.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r');
                    var st = NetshStateRegex.Match(line);
                    if (st.Success)
                    {
                        string val = st.Groups[1].Value.Trim();
                        connectedState = val.Equals("connected", StringComparison.OrdinalIgnoreCase) ||
                                         val.Equals("подключено", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    var sm = NetshSsidLineRegex.Match(line);
                    if (sm.Success && !line.Contains("BSSID", StringComparison.OrdinalIgnoreCase))
                    {
                        curSsid = sm.Groups[1].Value.Trim();
                        continue;
                    }
                    var sgm = NetshSignalRegex.Match(line);
                    if (sgm.Success && int.TryParse(sgm.Groups[1].Value, out int p))
                    {
                        curSig = Math.Clamp(p, 0, 100);
                    }
                }

                if (connectedState && !string.IsNullOrEmpty(curSsid))
                {
                    connSsid = curSsid;
                    connSig = curSig;
                }
            }
            catch { }

            try
            {
                string netOut = RunNetsh("wlan show networks mode=bssid");
                string? currentSsid = null;
                bool currentSecured = true;
                int currentBestSig = 0;

                void FlushCurrent()
                {
                    if (!string.IsNullOrWhiteSpace(currentSsid))
                    {
                        bool isConn = !string.IsNullOrEmpty(connSsid) && string.Equals(currentSsid, connSsid, StringComparison.OrdinalIgnoreCase);
                        list.Add(new WifiNetworkInfo(
                            currentSsid,
                            currentBestSig,
                            currentSecured,
                            isConn,
                            savedProfiles.Contains(currentSsid) || isConn,
                            null));
                    }
                }

                foreach (string rawLine in netOut.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r');
                    if (line.Contains("BSSID", StringComparison.OrdinalIgnoreCase)) continue;

                    var sm = NetshSsidLineRegex.Match(line);
                    if (sm.Success)
                    {
                        FlushCurrent();
                        currentSsid = sm.Groups[1].Value.Trim();
                        currentSecured = true;
                        currentBestSig = 0;
                        continue;
                    }

                    var am = NetshAuthRegex.Match(line);
                    if (am.Success)
                    {
                        string val = am.Groups[1].Value.Trim();
                        currentSecured = !(val.Contains("Open", StringComparison.OrdinalIgnoreCase) ||
                                           val.Contains("Открытая", StringComparison.OrdinalIgnoreCase));
                        continue;
                    }

                    var sgm = NetshSignalRegex.Match(line);
                    if (sgm.Success && int.TryParse(sgm.Groups[1].Value, out int p))
                    {
                        if (p > currentBestSig) currentBestSig = Math.Clamp(p, 0, 100);
                    }
                }
                FlushCurrent();
            }
            catch { }

            return (connSsid, connSig, list);
        }

        public async Task<(bool Success, long RoundtripMs, string Host)> MeasurePingAsync()
        {
            string[] hosts = { "1.1.1.1", "8.8.8.8" };
            foreach (string host in hosts)
            {
                try
                {
                    using var ping = new Ping();
                    var reply = await ping.SendPingAsync(host, 1500).ConfigureAwait(false);
                    if (reply != null && reply.Status == IPStatus.Success)
                    {
                        return (true, reply.RoundtripTime, host);
                    }
                }
                catch { }
            }
            return (false, -1, string.Empty);
        }

        private static string RunNetsh(string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi);
            if (proc == null) return string.Empty;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return output;
        }

        private static int SignalBarsToPercent(byte bars) => bars switch
        {
            >= 4 => 95,
            3 => 75,
            2 => 50,
            1 => 25,
            _ => 10
        };

        #endregion

        #region Bluetooth

        public async Task<BluetoothStatusSnapshot> GetBluetoothSnapshotAsync()
        {
            bool hasAdapter = false;
            bool isRadioOn = false;
            var byKey = new Dictionary<string, BluetoothDeviceInfo>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask().ConfigureAwait(false);
                hasAdapter = adapter != null;
            }
            catch { }

            try
            {
                var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
                var btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (btRadio != null)
                {
                    hasAdapter = true;
                    isRadioOn = btRadio.State == RadioState.On;
                }
            }
            catch { }

            if (!hasAdapter)
            {
                return new BluetoothStatusSnapshot(false, false, new List<BluetoothDeviceInfo>(), "Bluetooth-адаптер на ПК не найден");
            }

            if (!isRadioOn)
            {
                return new BluetoothStatusSnapshot(true, false, new List<BluetoothDeviceInfo>(), null);
            }

            async Task CollectAsync(string selector, bool isBle)
            {
                try
                {
                    var found = await DeviceInformation.FindAllAsync(selector, BtExtraProps).AsTask().ConfigureAwait(false);
                    foreach (var di in found)
                    {
                        var info = BuildBtInfo(di, isPaired: true, isBle: isBle);
                        if (info == null) continue;

                        string addr = GetPropString(di, "System.Devices.Aep.DeviceAddress");
                        string key = !string.IsNullOrWhiteSpace(addr) ? addr : info.Name;
                        if (!byKey.TryGetValue(key, out var existing) ||
                            (info.IsConnected && !existing.IsConnected) ||
                            (info.BatteryPercent.HasValue && !existing.BatteryPercent.HasValue))
                        {
                            byKey[key] = info;
                        }
                    }
                }
                catch { }
            }

            await CollectAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true), isBle: false).ConfigureAwait(false);
            await CollectAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), isBle: true).ConfigureAwait(false);

            var list = byKey.Values
                .OrderByDescending(d => d.IsConnected)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new BluetoothStatusSnapshot(true, true, list, null);
        }

        public async Task<bool> SetBluetoothRadioAsync(bool enabled)
        {
            try
            {
                var access = await Radio.RequestAccessAsync().AsTask().ConfigureAwait(false);
                if (access != RadioAccessStatus.Allowed) return false;
                var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
                var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (bt == null) return false;
                var res = await bt.SetStateAsync(enabled ? RadioState.On : RadioState.Off).AsTask().ConfigureAwait(false);
                return res == RadioAccessStatus.Allowed;
            }
            catch
            {
                return false;
            }
        }

        public async Task ScanNearbyBluetoothAsync(Action<BluetoothDeviceInfo> onDeviceUpserted, CancellationToken ct)
        {
            const string ClassicProtocolGuid = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
            const string BleProtocolGuid = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";

            var sync = new object();
            var byKey = new Dictionary<string, BluetoothDeviceInfo>(StringComparer.OrdinalIgnoreCase);
            var diById = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
            DeviceWatcher? aepWatcher = null;
            BluetoothLEAdvertisementWatcher? advWatcher = null;

            bool IsPlaceholderName(string? name) =>
                string.IsNullOrWhiteSpace(name) ||
                name.StartsWith("BLE · ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Bluetooth · ", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Неизвестное устройство", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(name, @"^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$");

            void EmitFromAep(DeviceInformation di)
            {
                string proto = GetPropString(di, "System.Devices.Aep.ProtocolId");
                bool isBle = proto.Contains("bb7bb05e", StringComparison.OrdinalIgnoreCase);
                string rawAddr = GetPropString(di, "System.Devices.Aep.DeviceAddress");
                string macKey = NormalizeMacKey(rawAddr);
                string macLabel = !string.IsNullOrWhiteSpace(rawAddr) ? rawAddr.ToUpperInvariant() : "";
                string key = !string.IsNullOrEmpty(macKey) ? macKey : di.Id;

                string rawName = (di.Name ?? "").Trim();
                bool hasRealName = !string.IsNullOrEmpty(rawName) &&
                                   !Regex.IsMatch(rawName, @"^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$");
                string displayName = hasRealName
                    ? rawName
                    : (!string.IsNullOrEmpty(macLabel) ? $"{(isBle ? "BLE" : "Bluetooth")} · {macLabel}" : "Неизвестное устройство");

                int? rssi = null;
                if (di.Properties.TryGetValue("System.Devices.Aep.SignalStrength", out var sigObj))
                {
                    if (sigObj is int si) rssi = si;
                    else if (sigObj is short ss) rssi = ss;
                }

                string catRaw = GetPropString(di, "System.Devices.Aep.Category");
                BluetoothDeviceInfo? toEmit = null;

                lock (sync)
                {
                    if (byKey.TryGetValue(key, out var existing))
                    {
                        string mergedName = hasRealName ? rawName : existing.Name;
                        int? mergedRssi = rssi ?? existing.RssiDbm;
                        bool changed = !string.Equals(existing.Name, mergedName, StringComparison.Ordinal) ||
                                       existing.Id.StartsWith("bleaddr:", StringComparison.Ordinal) ||
                                       mergedRssi != existing.RssiDbm;
                        if (changed)
                        {
                            toEmit = existing with
                            {
                                Id = di.Id,
                                Name = mergedName,
                                IsBle = isBle,
                                Category = ClassifyBtCategory(mergedName, catRaw),
                                RssiDbm = mergedRssi,
                                MacLabel = !string.IsNullOrEmpty(macLabel) ? macLabel : existing.MacLabel
                            };
                            byKey[key] = toEmit;
                        }
                    }
                    else
                    {
                        toEmit = new BluetoothDeviceInfo(
                            Id: di.Id,
                            Name: displayName,
                            IsConnected: false,
                            IsPaired: false,
                            IsBle: isBle,
                            Category: ClassifyBtCategory(displayName, catRaw),
                            BatteryPercent: null,
                            BluetoothAddress: null,
                            RssiDbm: rssi,
                            MacLabel: !string.IsNullOrEmpty(macLabel) ? macLabel : null);
                        byKey[key] = toEmit;
                    }
                }

                if (toEmit != null) onDeviceUpserted(toEmit);
            }

            // Watcher 1: Windows Association Endpoint discovery (Classic BT + BLE)
            try
            {
                string aqs =
                    $"(System.Devices.Aep.ProtocolId:=\"{ClassicProtocolGuid}\" OR System.Devices.Aep.ProtocolId:=\"{BleProtocolGuid}\") " +
                    "AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#False";
                aepWatcher = DeviceInformation.CreateWatcher(aqs, BtExtraProps, DeviceInformationKind.AssociationEndpoint);
                aepWatcher.Added += (_, di) =>
                {
                    lock (sync) { diById[di.Id] = di; }
                    EmitFromAep(di);
                };
                aepWatcher.Updated += (_, update) =>
                {
                    DeviceInformation? di = null;
                    lock (sync)
                    {
                        if (diById.TryGetValue(update.Id, out di))
                        {
                            di.Update(update);
                        }
                    }
                    if (di != null) EmitFromAep(di);
                };
                aepWatcher.Start();
            }
            catch { }

            // Watcher 2: Active BLE Advertisement Scanner (catches every broadcasting BLE device in range)
            try
            {
                advWatcher = new BluetoothLEAdvertisementWatcher
                {
                    ScanningMode = BluetoothLEScanningMode.Active
                };
                advWatcher.Received += (_, args) =>
                {
                    string macLabel = FormatMacAddress(args.BluetoothAddress);
                    string key = NormalizeMacKey(macLabel);
                    string localName = (args.Advertisement?.LocalName ?? "").Trim();
                    int rssi = args.RawSignalStrengthInDBm;
                    BluetoothDeviceInfo? toEmit = null;

                    lock (sync)
                    {
                        if (byKey.TryGetValue(key, out var existing))
                        {
                            bool upgradeName = !string.IsNullOrEmpty(localName) && IsPlaceholderName(existing.Name);
                            bool rssiChanged = !existing.RssiDbm.HasValue || Math.Abs(existing.RssiDbm.Value - rssi) >= 4;
                            if (upgradeName || rssiChanged || !existing.BluetoothAddress.HasValue)
                            {
                                string mergedName = upgradeName ? localName : existing.Name;
                                toEmit = existing with
                                {
                                    Name = mergedName,
                                    Category = upgradeName ? ClassifyBtCategory(mergedName, "") : existing.Category,
                                    BluetoothAddress = args.BluetoothAddress,
                                    RssiDbm = rssi,
                                    MacLabel = macLabel
                                };
                                byKey[key] = toEmit;
                            }
                        }
                        else
                        {
                            string displayName = !string.IsNullOrEmpty(localName) ? localName : $"BLE · {macLabel}";
                            toEmit = new BluetoothDeviceInfo(
                                Id: $"bleaddr:{args.BluetoothAddress}",
                                Name: displayName,
                                IsConnected: false,
                                IsPaired: false,
                                IsBle: true,
                                Category: ClassifyBtCategory(displayName, ""),
                                BatteryPercent: null,
                                BluetoothAddress: args.BluetoothAddress,
                                RssiDbm: rssi,
                                MacLabel: macLabel);
                            byKey[key] = toEmit;
                        }
                    }

                    if (toEmit != null) onDeviceUpserted(toEmit);
                };
                advWatcher.Start();
            }
            catch { }

            try
            {
                await Task.Delay(20000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (aepWatcher != null)
                {
                    try
                    {
                        if (aepWatcher.Status == DeviceWatcherStatus.Started || aepWatcher.Status == DeviceWatcherStatus.EnumerationCompleted)
                            aepWatcher.Stop();
                    }
                    catch { }
                }
                if (advWatcher != null)
                {
                    try
                    {
                        if (advWatcher.Status == BluetoothLEAdvertisementWatcherStatus.Started)
                            advWatcher.Stop();
                    }
                    catch { }
                }
            }
        }

        private static string FormatMacAddress(ulong addr)
        {
            byte[] bytes = BitConverter.GetBytes(addr);
            return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
        }

        private static string NormalizeMacKey(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            return raw.Replace(":", "").Replace("-", "").Trim().ToUpperInvariant();
        }

        public async Task<(bool Success, string Message)> ConnectBluetoothDeviceAsync(BluetoothDeviceInfo dev)
        {
            if (dev == null || string.IsNullOrWhiteSpace(dev.Id))
                return (false, "Некорректное устройство");

            try
            {
                if (dev.IsBle)
                {
                    using var ble = await BluetoothLEDevice.FromIdAsync(dev.Id).AsTask().ConfigureAwait(false);
                    if (ble == null) return (false, "Устройство недоступно");
                    var res = await ble.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
                    return ble.ConnectionStatus == BluetoothConnectionStatus.Connected || res.Status == GattCommunicationStatus.Success
                        ? (true, $"Подключено к «{dev.Name}»")
                        : (false, "Не удалось установить связь. Убедитесь, что устройство включено.");
                }
                else
                {
                    using var classic = await BluetoothDevice.FromIdAsync(dev.Id).AsTask().ConfigureAwait(false);
                    if (classic == null) return (false, "Устройство недоступно");
                    var res = await classic.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
                    return classic.ConnectionStatus == BluetoothConnectionStatus.Connected || res.Services.Count > 0
                        ? (true, $"Запрос подключения отправлен «{dev.Name}»")
                        : (false, "Устройство не отвечает. Проверьте, что оно рядом и включено.");
                }
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка подключения: {ex.Message}");
            }
        }

        public async Task<(bool Success, string Message)> PairBluetoothDeviceAsync(string deviceId)
        {
            BluetoothLEDevice? bleToDispose = null;
            try
            {
                DeviceInformation? di = null;
                if (deviceId.StartsWith("bleaddr:", StringComparison.Ordinal) &&
                    ulong.TryParse(deviceId.Substring(8), out ulong bleAddr))
                {
                    bleToDispose = await BluetoothLEDevice.FromBluetoothAddressAsync(bleAddr).AsTask().ConfigureAwait(false);
                    di = bleToDispose?.DeviceInformation;
                }
                else
                {
                    di = await DeviceInformation.CreateFromIdAsync(deviceId).AsTask().ConfigureAwait(false);
                }

                if (di == null) return (false, "Устройство не найдено");

                var res = await di.Pairing.PairAsync(DevicePairingProtectionLevel.Default).AsTask().ConfigureAwait(false);
                if (res.Status == DevicePairingResultStatus.Paired || res.Status == DevicePairingResultStatus.AlreadyPaired)
                {
                    return (true, $"Сопряжено: «{di.Name}»");
                }

                // Fallback: custom pairing accepting ConfirmOnly
                di.Pairing.Custom.PairingRequested += (sender, args) =>
                {
                    if (args.PairingKind == DevicePairingKinds.ConfirmOnly)
                    {
                        args.Accept();
                    }
                };
                var customRes = await di.Pairing.Custom.PairAsync(DevicePairingKinds.ConfirmOnly, DevicePairingProtectionLevel.Default).AsTask().ConfigureAwait(false);
                return (customRes.Status == DevicePairingResultStatus.Paired || customRes.Status == DevicePairingResultStatus.AlreadyPaired)
                    ? (true, $"Сопряжено: «{di.Name}»")
                    : (false, $"Не удалось сопрячь ({customRes.Status})");
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка сопряжения: {ex.Message}");
            }
            finally
            {
                bleToDispose?.Dispose();
            }
        }

        public async Task<(bool Success, string Message)> UnpairBluetoothDeviceAsync(string deviceId)
        {
            try
            {
                var di = await DeviceInformation.CreateFromIdAsync(deviceId).AsTask().ConfigureAwait(false);
                if (di == null) return (false, "Устройство не найдено");
                var res = await di.Pairing.UnpairAsync().AsTask().ConfigureAwait(false);
                return res.Status == DeviceUnpairingResultStatus.Unpaired
                    ? (true, $"Устройство «{di.Name}» удалено")
                    : (false, $"Не удалось удалить ({res.Status})");
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка удаления: {ex.Message}");
            }
        }

        private static BluetoothDeviceInfo? BuildBtInfo(DeviceInformation di, bool isPaired, bool isBle)
        {
            string name = (di.Name ?? "").Trim();
            if (string.IsNullOrEmpty(name)) return null;
            if (!isPaired && Regex.IsMatch(name, @"^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$")) return null;

            bool isConn = false;
            if (di.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var connObj) && connObj is bool b)
                isConn = b;

            int? battery = null;
            if (di.Properties.TryGetValue("System.Devices.Aep.Bluetooth.Le.BatteryPercentage", out var batObj))
            {
                if (batObj is byte bp) battery = bp;
                else if (batObj is int ip && ip >= 0 && ip <= 100) battery = ip;
            }

            string catRaw = GetPropString(di, "System.Devices.Aep.Category");
            string category = ClassifyBtCategory(name, catRaw);
            return new BluetoothDeviceInfo(di.Id, name, isConn, isPaired, isBle, category, battery);
        }

        private static string GetPropString(DeviceInformation di, string key)
        {
            if (di.Properties.TryGetValue(key, out var val) && val != null)
                return val.ToString() ?? "";
            return "";
        }

        private static string ClassifyBtCategory(string name, string categoryProp)
        {
            string s = $"{name} {categoryProp}".ToLowerInvariant();
            if (s.Contains("audio") || s.Contains("headset") || s.Contains("headphone") ||
                s.Contains("airpods") || s.Contains("buds") || s.Contains("speaker") || s.Contains("jbl") || s.Contains("sony"))
                return "Audio";
            if (s.Contains("mouse") || s.Contains("мышь"))
                return "Mouse";
            if (s.Contains("keyboard") || s.Contains("клавиатура"))
                return "Keyboard";
            if (s.Contains("gamepad") || s.Contains("controller") || s.Contains("xbox") || s.Contains("dualsense") || s.Contains("dualshock"))
                return "Gamepad";
            if (s.Contains("phone") || s.Contains("iphone") || s.Contains("samsung") || s.Contains("pixel") || s.Contains("sm-"))
                return "Phone";
            return "Device";
        }

        #endregion
    }
}
