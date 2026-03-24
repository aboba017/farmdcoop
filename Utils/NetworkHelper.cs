using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;

namespace FarmCOOP.Utils
{
    public static class NetworkHelper
    {
        public const int DEFAULT_PORT = 7777;
        public const int DISCOVERY_PORT = 7778;
        public const int MAX_PLAYERS = 4;
        public const int BUFFER_SIZE = 65536;
        public const float HEARTBEAT_INTERVAL = 2f;
        public const float HEARTBEAT_TIMEOUT = 10f;
        public const float POSITION_SYNC_INTERVAL = 0.05f;
        public const int CONNECT_TIMEOUT_MS = 8000;

        public static string GetLocalIPAddress()
        {
            try
            {
                // Предпочитаем реальный LAN адрес, не виртуальный
                string bestIP = null;
                string fallbackIP = null;

                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();

                        // Пропускаем loopback
                        if (ip.StartsWith("127.")) continue;

                        // Виртуальные адаптеры обычно содержат эти слова
                        string desc = ni.Description.ToLower();
                        string name = ni.Name.ToLower();

                        bool isVirtual = desc.Contains("virtual") ||
                                         desc.Contains("vmware") ||
                                         desc.Contains("virtualbox") ||
                                         desc.Contains("vbox") ||
                                         desc.Contains("radmin") ||
                                         desc.Contains("hamachi") ||
                                         desc.Contains("tunngle") ||
                                         desc.Contains("tap-") ||
                                         desc.Contains("vpn") ||
                                         name.Contains("vethernet") ||
                                         name.Contains("vboxnet");

                        if (!isVirtual)
                        {
                            // Предпочитаем реальный адаптер
                            if (bestIP == null)
                                bestIP = ip;
                        }
                        else
                        {
                            if (fallbackIP == null)
                                fallbackIP = ip;
                        }
                    }
                }

                if (bestIP != null) return bestIP;
                if (fallbackIP != null) return fallbackIP;

                // Fallback через DNS
                IPHostEntry host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (IPAddress ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                    {
                        return ip.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[NetworkHelper] GetLocalIP error: " + ex.Message);
            }
            return "127.0.0.1";
        }

        /// <summary>
        /// Получает ВСЕ локальные IP адреса с описанием адаптера
        /// </summary>
        public static List<NetworkInterfaceInfo> GetAllNetworkInterfaces()
        {
            List<NetworkInterfaceInfo> result = new List<NetworkInterfaceInfo>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("127.")) continue;

                        result.Add(new NetworkInterfaceInfo
                        {
                            IP = ip,
                            Name = ni.Name,
                            Description = ni.Description,
                            SubnetMask = ua.IPv4Mask.ToString()
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[NetworkHelper] GetAllInterfaces error: " + ex.Message);
            }
            return result;
        }

        public static List<string> GetAllLocalIPs()
        {
            List<string> ips = new List<string>();
            try
            {
                IPHostEntry host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (IPAddress ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                    {
                        ips.Add(ip.ToString());
                    }
                }
            }
            catch { }
            if (!ips.Contains("127.0.0.1"))
                ips.Add("127.0.0.1");
            return ips;
        }

        public static bool IsLocalIP(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            if (ip == "127.0.0.1" || ip == "localhost") return true;
            List<string> localIPs = GetAllLocalIPs();
            return localIPs.Contains(ip);
        }

        public static bool IsLanIP(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            try
            {
                IPAddress addr = IPAddress.Parse(ip);
                byte[] bytes = addr.GetAddressBytes();
                if (bytes[0] == 10) return true;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
                if (bytes[0] == 192 && bytes[1] == 168) return true;
                if (bytes[0] == 127) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Проверка доступности хоста через TCP
        /// </summary>
        public static bool TestTcpConnection(string ip, int port, int timeoutMs = 3000)
        {
            try
            {
                using (TcpClient test = new TcpClient())
                {
                    IAsyncResult result = test.BeginConnect(ip, port, null, null);
                    bool connected = result.AsyncWaitHandle.WaitOne(timeoutMs);
                    if (connected)
                    {
                        test.EndConnect(result);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool IsPortAvailable(int port)
        {
            try
            {
                TcpListener listener = new TcpListener(IPAddress.Any, port);
                listener.Start();
                listener.Stop();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static List<string> GetBroadcastAddresses()
        {
            List<string> addresses = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            byte[] ip = ua.Address.GetAddressBytes();
                            byte[] mask = ua.IPv4Mask.GetAddressBytes();
                            byte[] broadcast = new byte[4];
                            for (int i = 0; i < 4; i++)
                                broadcast[i] = (byte)(ip[i] | ~mask[i]);
                            string bAddr = new IPAddress(broadcast).ToString();
                            if (!addresses.Contains(bAddr))
                                addresses.Add(bAddr);
                        }
                    }
                }
            }
            catch
            {
                addresses.Add("255.255.255.255");
            }
            if (addresses.Count == 0)
                addresses.Add("255.255.255.255");
            return addresses;
        }

        /// <summary>
        /// Проверяет, в одной ли подсети два IP
        /// </summary>
        public static bool AreInSameSubnet(string ip1, string ip2, string subnetMask)
        {
            try
            {
                byte[] a = IPAddress.Parse(ip1).GetAddressBytes();
                byte[] b = IPAddress.Parse(ip2).GetAddressBytes();
                byte[] mask = IPAddress.Parse(subnetMask).GetAddressBytes();

                for (int i = 0; i < 4; i++)
                {
                    if ((a[i] & mask[i]) != (b[i] & mask[i]))
                        return false;
                }
                return true;
            }
            catch { return false; }
        }
    }

    public class NetworkInterfaceInfo
    {
        public string IP;
        public string Name;
        public string Description;
        public string SubnetMask;

        public override string ToString()
        {
            return IP + " (" + Name + ")";
        }
    }
}