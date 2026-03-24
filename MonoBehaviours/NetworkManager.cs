using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using FarmCOOP.Utils;

namespace FarmCOOP.MonoBehaviours
{
    public class NetworkManager : MonoBehaviour
    {
        public static NetworkManager Instance { get; private set; }

        public bool IsHost { get; private set; }
        public bool IsConnected { get; private set; }
        public bool IsInSession { get; private set; }
        public int LocalPlayerId { get; private set; }
        public string LocalPlayerName { get; set; }

        public Dictionary<int, PlayerData> ConnectedPlayers { get; private set; }

        private TcpListener _tcpListener;
        private Dictionary<int, TcpClient> _clientConnections;
        private TcpClient _clientSocket;
        private UdpClient _udpClient;
        private UdpClient _discoveryListener;

        private Thread _listenThread;
        private Thread _discoveryThread;
        private Thread _connectThread;
        private readonly object _lock = new object();
        private volatile bool _sessionRunning;
        private volatile bool _discoveryRunning;

        private readonly Queue<Action> _mainThreadActions = new Queue<Action>();

        public event Action<PlayerData> OnPlayerJoined;
        public event Action<int> OnPlayerLeft;
        public event Action<int, Vector3, float> OnPlayerPositionUpdated;
        public event Action<string> OnChatMessage;
        public event Action OnSessionStarted;
        public event Action OnSessionEnded;
        public event Action<string> OnConnectionFailed;
        public event Action<string> OnStatusMessage;

        private List<DiscoveredServer> _discoveredServers;
        public IReadOnlyList<DiscoveredServer> DiscoveredServers
        {
            get { return _discoveredServers; }
        }
        public event Action OnServersUpdated;

        private float _heartbeatTimer;
        private float _positionSyncTimer;
        private float _discoveryBroadcastTimer;
        private int _nextPlayerId = 1;

        private List<byte[]> _pendingWorldBatches = new List<byte[]>();

        // Все IP хоста для discovery фильтрации
        private List<string> _hostAllIPs = new List<string>();

        public class DiscoveredServer
        {
            public string HostName;
            public string IP;
            public int Port;
            public int PlayerCount;
            public int MaxPlayers;
            public float LastSeen;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            ConnectedPlayers = new Dictionary<int, PlayerData>();
            _clientConnections = new Dictionary<int, TcpClient>();
            _discoveredServers = new List<DiscoveredServer>();
            LocalPlayerName = "Player_" + UnityEngine.Random.Range(1000, 9999);
        }

        private void Start()
        {
            // Логируем все сетевые интерфейсы при старте
            LogNetworkInterfaces();
        }

        private void LogNetworkInterfaces()
        {
            List<NetworkInterfaceInfo> interfaces = NetworkHelper.GetAllNetworkInterfaces();
            FarmCOOPPlugin.Log.LogInfo("[NetworkManager] === Сетевые интерфейсы ===");
            foreach (NetworkInterfaceInfo ni in interfaces)
            {
                FarmCOOPPlugin.Log.LogInfo("  " + ni.IP + " | " + ni.Name + " | " + ni.Description + " | mask=" + ni.SubnetMask);
            }
            FarmCOOPPlugin.Log.LogInfo("[NetworkManager] Выбранный IP: " + NetworkHelper.GetLocalIPAddress());
            FarmCOOPPlugin.Log.LogInfo("[NetworkManager] ========================");
        }

        private void Update()
        {
            lock (_mainThreadActions)
            {
                while (_mainThreadActions.Count > 0)
                {
                    try
                    {
                        _mainThreadActions.Dequeue().Invoke();
                    }
                    catch (Exception ex)
                    {
                        FarmCOOPPlugin.Log.LogError("[NM] Main thread error: " + ex);
                    }
                }
            }

            if (!IsInSession) return;

            _heartbeatTimer += Time.deltaTime;
            if (_heartbeatTimer >= NetworkHelper.HEARTBEAT_INTERVAL)
            {
                _heartbeatTimer = 0;
                SendHeartbeat();
                CheckHeartbeatTimeouts();
            }

            _positionSyncTimer += Time.deltaTime;
            if (_positionSyncTimer >= NetworkHelper.POSITION_SYNC_INTERVAL)
            {
                _positionSyncTimer = 0;
                SendLocalPlayerPosition();
            }

            if (IsHost)
            {
                _discoveryBroadcastTimer += Time.deltaTime;
                if (_discoveryBroadcastTimer >= 1f)
                {
                    _discoveryBroadcastTimer = 0;
                    BroadcastServerPresence();
                }
            }
        }

        private void OnDestroy()
        {
            Disconnect();
        }

        #region Host

        public void StartHost()
        {
            if (IsInSession) return;

            try
            {
                // Запоминаем все наши IP
                _hostAllIPs = NetworkHelper.GetAllLocalIPs();

                IsHost = true;
                LocalPlayerId = 0;
                _nextPlayerId = 1;
                _sessionRunning = true;

                PlayerData localPlayer = new PlayerData(LocalPlayerId, LocalPlayerName, true);
                lock (_lock)
                {
                    ConnectedPlayers.Clear();
                    _clientConnections.Clear();
                    ConnectedPlayers[LocalPlayerId] = localPlayer;
                }

                // Слушаем на ВСЕХ интерфейсах
                _tcpListener = new TcpListener(IPAddress.Any, NetworkHelper.DEFAULT_PORT);
                _tcpListener.Start(10);

                FarmCOOPPlugin.Log.LogInfo("[NM] TcpListener запущен на 0.0.0.0:" + NetworkHelper.DEFAULT_PORT);

                _listenThread = new Thread(HostListenThread);
                _listenThread.IsBackground = true;
                _listenThread.Start();

                try
                {
                    _udpClient = new UdpClient();
                    _udpClient.EnableBroadcast = true;
                }
                catch (Exception ex)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] UDP init failed: " + ex.Message);
                }

                IsConnected = true;
                IsInSession = true;

                string localIP = NetworkHelper.GetLocalIPAddress();
                FarmCOOPPlugin.Log.LogInfo("[NM] Хост запущен. IPs: " + string.Join(", ", _hostAllIPs.ToArray()));

                EnqueueMainThread(delegate
                {
                    if (OnSessionStarted != null) OnSessionStarted();
                    if (OnPlayerJoined != null) OnPlayerJoined(localPlayer);
                });
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[NM] Host start error: " + ex);
                IsHost = false;
                _sessionRunning = false;
                EnqueueMainThread(delegate
                {
                    if (OnConnectionFailed != null)
                        OnConnectionFailed("Не удалось запустить: " + ex.Message);
                });
            }
        }

        private void HostListenThread()
        {
            FarmCOOPPlugin.Log.LogInfo("[NM] Host listen thread started");
            while (_sessionRunning)
            {
                try
                {
                    if (_tcpListener != null && _tcpListener.Pending())
                    {
                        TcpClient client = _tcpListener.AcceptTcpClient();
                        client.NoDelay = true;
                        string remoteIP = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
                        FarmCOOPPlugin.Log.LogInfo("[NM] Новое TCP от " + remoteIP);

                        // Обрабатываем в отдельном потоке чтобы не блокировать listen
                        TcpClient capturedClient = client;
                        Thread handleThread = new Thread(delegate ()
                        {
                            HandleNewClientConnection(capturedClient);
                        });
                        handleThread.IsBackground = true;
                        handleThread.Start();
                    }
                    Thread.Sleep(10);
                }
                catch (SocketException se)
                {
                    if (_sessionRunning)
                        FarmCOOPPlugin.Log.LogError("[NM] Listen socket error: " + se.SocketErrorCode + " - " + se.Message);
                    else
                        break;
                }
                catch (Exception ex)
                {
                    if (_sessionRunning)
                        FarmCOOPPlugin.Log.LogError("[NM] Listen error: " + ex.Message);
                }
            }
            FarmCOOPPlugin.Log.LogInfo("[NM] Host listen thread stopped");
        }

        private void HandleNewClientConnection(TcpClient client)
        {
            int playerCount;
            lock (_lock)
            {
                playerCount = ConnectedPlayers.Count;
            }

            if (playerCount >= NetworkHelper.MAX_PLAYERS)
            {
                FarmCOOPPlugin.Log.LogInfo("[NM] Сервер полон, отклоняю");
                try
                {
                    NetworkPacket denyPacket = new NetworkPacket(PacketType.ConnectionDenied, 0,
                        NetworkPacket.StringToData("Сервер полон"));
                    SendTcpPacket(client, denyPacket);
                }
                catch { }
                try { client.Close(); } catch { }
                return;
            }

            try
            {
                client.ReceiveTimeout = 10000;
                NetworkStream stream = client.GetStream();
                byte[] buffer = new byte[NetworkHelper.BUFFER_SIZE];

                FarmCOOPPlugin.Log.LogInfo("[NM] Жду запрос от клиента...");
                int bytesRead = stream.Read(buffer, 0, buffer.Length);
                client.ReceiveTimeout = 0;

                FarmCOOPPlugin.Log.LogInfo("[NM] Получено " + bytesRead + " байт");

                if (bytesRead <= 0)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Пустой запрос, закрываю");
                    client.Close();
                    return;
                }

                byte[] data = new byte[bytesRead];
                Array.Copy(buffer, data, bytesRead);
                NetworkPacket packet = NetworkPacket.Deserialize(data);

                if (packet == null)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Не удалось десериализовать пакет");
                    client.Close();
                    return;
                }

                if (packet.Type != PacketType.ConnectionRequest)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Ожидался ConnectionRequest, получен: " + packet.Type);
                    client.Close();
                    return;
                }

                string playerName = packet.GetDataAsString();
                if (string.IsNullOrEmpty(playerName))
                    playerName = "Player_" + _nextPlayerId;

                int newPlayerId = _nextPlayerId++;
                PlayerData newPlayer = new PlayerData(newPlayerId, playerName, false);

                FarmCOOPPlugin.Log.LogInfo("[NM] Принимаю игрока: " + playerName + " -> ID=" + newPlayerId);

                lock (_lock)
                {
                    _clientConnections[newPlayerId] = client;
                    ConnectedPlayers[newPlayerId] = newPlayer;
                }

                // Отправляем подтверждение
                MemoryStream acceptMs = new MemoryStream();
                BinaryWriter writer = new BinaryWriter(acceptMs);
                writer.Write(newPlayerId);
                NetworkPacket acceptPacket = new NetworkPacket(PacketType.ConnectionAccepted, 0, acceptMs.ToArray());
                SendTcpPacket(client, acceptPacket);

                FarmCOOPPlugin.Log.LogInfo("[NM] Подтверждение отправлено");

                // Стартуем receive для этого клиента
                int capturedId = newPlayerId;
                TcpClient capturedClient = client;
                Thread receiveThread = new Thread(delegate ()
                {
                    HostReceiveFromClient(capturedId, capturedClient);
                });
                receiveThread.IsBackground = true;
                receiveThread.Start();

                BroadcastPlayerList();

                PlayerData capturedPlayer = newPlayer;
                EnqueueMainThread(delegate
                {
                    FarmCOOPPlugin.Log.LogInfo("[NM] Игрок подключён: " + capturedPlayer.PlayerName);
                    if (OnPlayerJoined != null) OnPlayerJoined(capturedPlayer);

                    if (WorldSyncManager.Instance != null)
                    {
                        WorldSyncManager.Instance.SendWorldStateToPlayer(capturedPlayer.PlayerId);
                    }
                });
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[NM] HandleNewClient error: " + ex);
                try { client.Close(); } catch { }
            }
        }

        private void HostReceiveFromClient(int playerId, TcpClient client)
        {
            byte[] buffer = new byte[NetworkHelper.BUFFER_SIZE];
            FarmCOOPPlugin.Log.LogInfo("[NM] Receive thread для клиента " + playerId);
            try
            {
                NetworkStream stream = client.GetStream();
                while (_sessionRunning && client.Connected)
                {
                    try
                    {
                        if (stream.DataAvailable)
                        {
                            int bytesRead = stream.Read(buffer, 0, buffer.Length);
                            if (bytesRead > 0)
                            {
                                byte[] data = new byte[bytesRead];
                                Array.Copy(buffer, data, bytesRead);
                                ProcessReceivedData(data, playerId, true);
                            }
                            else
                            {
                                break;
                            }
                        }
                    }
                    catch (IOException)
                    {
                        break;
                    }
                    Thread.Sleep(5);
                }
            }
            catch (Exception ex)
            {
                if (_sessionRunning)
                    FarmCOOPPlugin.Log.LogWarning("[NM] Client " + playerId + " error: " + ex.Message);
            }
            finally
            {
                FarmCOOPPlugin.Log.LogInfo("[NM] Client " + playerId + " receive thread ended");
                RemovePlayer(playerId);
            }
        }

        private void BroadcastToClients(NetworkPacket packet, int excludeId = -1)
        {
            byte[] serialized = packet.Serialize();
            List<KeyValuePair<int, TcpClient>> clients;
            lock (_lock)
            {
                clients = _clientConnections.ToList();
            }

            foreach (KeyValuePair<int, TcpClient> kvp in clients)
            {
                if (kvp.Key == excludeId) continue;
                try
                {
                    if (kvp.Value != null && kvp.Value.Connected)
                    {
                        NetworkStream stream = kvp.Value.GetStream();
                        stream.Write(serialized, 0, serialized.Length);
                        stream.Flush();
                    }
                }
                catch (Exception ex)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Broadcast fail to " + kvp.Key + ": " + ex.Message);
                }
            }
        }

        private void SendToPlayer(int playerId, NetworkPacket packet)
        {
            TcpClient client;
            lock (_lock)
            {
                if (!_clientConnections.TryGetValue(playerId, out client)) return;
            }
            try
            {
                if (client != null && client.Connected)
                    SendTcpPacket(client, packet);
            }
            catch { }
        }

        private void BroadcastPlayerList()
        {
            PlayerData[] players;
            lock (_lock)
            {
                players = ConnectedPlayers.Values.ToArray();
            }
            NetworkPacket packet = new NetworkPacket(PacketType.PlayerList, 0, PlayerData.SerializeMultiple(players));
            BroadcastToClients(packet);
        }

        private void BroadcastServerPresence()
        {
            try
            {
                if (_udpClient == null) return;

                int playerCount;
                lock (_lock)
                {
                    playerCount = ConnectedPlayers.Count;
                }

                // Собираем ВСЕ наши IP
                List<string> allIPs = NetworkHelper.GetAllLocalIPs();
                string allIPsStr = string.Join(";", allIPs.ToArray());
                string message = "FCOP_DISCOVER|" + LocalPlayerName + "|" + NetworkHelper.DEFAULT_PORT +
                    "|" + playerCount + "|" + NetworkHelper.MAX_PLAYERS + "|" + allIPsStr;
                byte[] data = Encoding.UTF8.GetBytes(message);

                // Отправляем на ВСЕ broadcast адреса
                List<string> broadcastAddrs = NetworkHelper.GetBroadcastAddresses();
                foreach (string broadcastAddr in broadcastAddrs)
                {
                    try
                    {
                        _udpClient.Send(data, data.Length, broadcastAddr, NetworkHelper.DISCOVERY_PORT);
                    }
                    catch { }
                }

                // Также отправляем на 255.255.255.255 на случай если broadcast адрес не сработал
                try
                {
                    _udpClient.Send(data, data.Length, "255.255.255.255", NetworkHelper.DISCOVERY_PORT);
                }
                catch { }
            }
            catch { }
        }

        public void KickPlayer(int playerId)
        {
            if (!IsHost || playerId == LocalPlayerId) return;

            TcpClient client;
            lock (_lock)
            {
                _clientConnections.TryGetValue(playerId, out client);
            }

            if (client != null)
            {
                try
                {
                    NetworkPacket kickPacket = new NetworkPacket(PacketType.Kick, 0,
                        NetworkPacket.StringToData("Вы были кикнуты хостом"));
                    SendTcpPacket(client, kickPacket);
                    Thread.Sleep(100);
                }
                catch { }
            }

            RemovePlayer(playerId);
        }

        #endregion

        #region Client

        public void ConnectToHost(string ip, int port)
        {
            if (IsInSession) return;
            if (port <= 0) port = NetworkHelper.DEFAULT_PORT;

            // НЕ останавливаем discovery здесь - только после успешного подключения

            string capturedIP = ip.Trim();
            int capturedPort = port;

            FarmCOOPPlugin.Log.LogInfo("[NM] === Начинаю подключение к " + capturedIP + ":" + capturedPort + " ===");

            EnqueueMainThread(delegate
            {
                if (OnStatusMessage != null)
                    OnStatusMessage("Подключение к " + capturedIP + ":" + capturedPort + "...");
            });

            _connectThread = new Thread(delegate ()
            {
                DoConnect(capturedIP, capturedPort);
            });
            _connectThread.IsBackground = true;
            _connectThread.Start();
        }

        private void DoConnect(string ip, int port)
        {
            TcpClient socket = null;
            try
            {
                FarmCOOPPlugin.Log.LogInfo("[NM] Создаю TCP сокет...");

                socket = new TcpClient();
                socket.NoDelay = true;
                socket.SendTimeout = 5000;

                // Подключаемся с таймаутом
                FarmCOOPPlugin.Log.LogInfo("[NM] BeginConnect к " + ip + ":" + port);

                IAsyncResult ar = socket.BeginConnect(ip, port, null, null);
                bool connected = ar.AsyncWaitHandle.WaitOne(NetworkHelper.CONNECT_TIMEOUT_MS);

                if (!connected)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] TCP connect timeout (" + NetworkHelper.CONNECT_TIMEOUT_MS + "ms)");
                    try { socket.Close(); } catch { }

                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Таймаут подключения. Проверьте:\n" +
                                "1) IP адрес правильный\n" +
                                "2) Хост запущен\n" +
                                "3) Оба ПК в одной сети\n" +
                                "4) Файрвол выключен на ОБОИХ ПК");
                    });
                    return;
                }

                try
                {
                    socket.EndConnect(ar);
                }
                catch (Exception ex)
                {
                    FarmCOOPPlugin.Log.LogError("[NM] EndConnect error: " + ex.Message);
                    try { socket.Close(); } catch { }
                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Ошибка подключения: " + ex.Message);
                    });
                    return;
                }

                FarmCOOPPlugin.Log.LogInfo("[NM] TCP подключение установлено!");

                // Отправляем запрос
                FarmCOOPPlugin.Log.LogInfo("[NM] Отправляю ConnectionRequest...");
                NetworkPacket requestPacket = new NetworkPacket(PacketType.ConnectionRequest, 0,
                    NetworkPacket.StringToData(LocalPlayerName));
                byte[] requestData = requestPacket.Serialize();

                NetworkStream stream = socket.GetStream();
                stream.Write(requestData, 0, requestData.Length);
                stream.Flush();

                FarmCOOPPlugin.Log.LogInfo("[NM] Запрос отправлен (" + requestData.Length + " байт), жду ответ...");

                // Ждём ответ с таймаутом
                socket.ReceiveTimeout = 10000;
                byte[] buffer = new byte[NetworkHelper.BUFFER_SIZE];
                int bytesRead = 0;

                try
                {
                    bytesRead = stream.Read(buffer, 0, buffer.Length);
                }
                catch (IOException ioEx)
                {
                    FarmCOOPPlugin.Log.LogError("[NM] Read timeout/error: " + ioEx.Message);
                    try { socket.Close(); } catch { }
                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Сервер не ответил (таймаут чтения)");
                    });
                    return;
                }

                socket.ReceiveTimeout = 0;

                FarmCOOPPlugin.Log.LogInfo("[NM] Получен ответ: " + bytesRead + " байт");

                if (bytesRead <= 0)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Пустой ответ");
                    try { socket.Close(); } catch { }
                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Пустой ответ от сервера");
                    });
                    return;
                }

                byte[] responseData = new byte[bytesRead];
                Array.Copy(buffer, responseData, bytesRead);
                NetworkPacket response = NetworkPacket.Deserialize(responseData);

                if (response == null)
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Не удалось десериализовать ответ");
                    try { socket.Close(); } catch { }
                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Некорректный ответ от сервера");
                    });
                    return;
                }

                FarmCOOPPlugin.Log.LogInfo("[NM] Тип ответа: " + response.Type);

                if (response.Type == PacketType.ConnectionAccepted)
                {
                    using (MemoryStream ms = new MemoryStream(response.Data))
                    using (BinaryReader reader = new BinaryReader(ms))
                    {
                        LocalPlayerId = reader.ReadInt32();
                    }

                    _clientSocket = socket;
                    _sessionRunning = true;
                    IsHost = false;
                    IsConnected = true;
                    IsInSession = true;

                    // Останавливаем discovery ПОСЛЕ успешного подключения
                    StopDiscovery();

                    _listenThread = new Thread(ClientReceiveThread);
                    _listenThread.IsBackground = true;
                    _listenThread.Start();

                    FarmCOOPPlugin.Log.LogInfo("[NM] === Подключен! ID=" + LocalPlayerId + " ===");

                    EnqueueMainThread(delegate
                    {
                        if (OnSessionStarted != null) OnSessionStarted();
                    });
                }
                else if (response.Type == PacketType.ConnectionDenied)
                {
                    string reason = response.GetDataAsString();
                    FarmCOOPPlugin.Log.LogWarning("[NM] Отклонено: " + reason);
                    try { socket.Close(); } catch { }
                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Отклонено: " + reason);
                    });
                }
                else
                {
                    FarmCOOPPlugin.Log.LogWarning("[NM] Неожиданный тип: " + response.Type);
                    try { socket.Close(); } catch { }
                    EnqueueMainThread(delegate
                    {
                        if (OnConnectionFailed != null)
                            OnConnectionFailed("Неожиданный ответ: " + response.Type);
                    });
                }
            }
            catch (SocketException se)
            {
                FarmCOOPPlugin.Log.LogError("[NM] Socket error: " + se.SocketErrorCode + " - " + se.Message);
                if (socket != null) try { socket.Close(); } catch { }
                string errorMsg = "Ошибка сети: ";
                switch (se.SocketErrorCode)
                {
                    case SocketError.ConnectionRefused:
                        errorMsg += "Подключение отклонено. Сервер не запущен?";
                        break;
                    case SocketError.TimedOut:
                        errorMsg += "Таймаут. ПК не в одной сети?";
                        break;
                    case SocketError.NetworkUnreachable:
                        errorMsg += "Сеть недоступна.";
                        break;
                    case SocketError.HostUnreachable:
                        errorMsg += "Хост недоступен.";
                        break;
                    default:
                        errorMsg += se.SocketErrorCode + " - " + se.Message;
                        break;
                }
                EnqueueMainThread(delegate
                {
                    if (OnConnectionFailed != null) OnConnectionFailed(errorMsg);
                });
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[NM] Connect exception: " + ex);
                if (socket != null) try { socket.Close(); } catch { }
                EnqueueMainThread(delegate
                {
                    if (OnConnectionFailed != null)
                        OnConnectionFailed("Ошибка: " + ex.Message);
                });
            }
        }

        private void ClientReceiveThread()
        {
            byte[] buffer = new byte[NetworkHelper.BUFFER_SIZE];
            FarmCOOPPlugin.Log.LogInfo("[NM] Client receive thread started");
            try
            {
                NetworkStream stream = _clientSocket.GetStream();
                while (_sessionRunning && _clientSocket != null && _clientSocket.Connected)
                {
                    try
                    {
                        if (stream.DataAvailable)
                        {
                            int bytesRead = stream.Read(buffer, 0, buffer.Length);
                            if (bytesRead > 0)
                            {
                                byte[] data = new byte[bytesRead];
                                Array.Copy(buffer, data, bytesRead);
                                ProcessReceivedData(data, 0, false);
                            }
                            else
                            {
                                break;
                            }
                        }
                    }
                    catch (IOException)
                    {
                        break;
                    }
                    Thread.Sleep(5);
                }
            }
            catch (Exception ex)
            {
                if (_sessionRunning)
                    FarmCOOPPlugin.Log.LogWarning("[NM] Client receive error: " + ex.Message);
            }

            if (_sessionRunning)
            {
                FarmCOOPPlugin.Log.LogWarning("[NM] Потеряно соединение с сервером");
                EnqueueMainThread(delegate { Disconnect(); });
            }
        }

        private void SendToHost(NetworkPacket packet)
        {
            if (_clientSocket == null || !_clientSocket.Connected) return;
            try
            {
                SendTcpPacket(_clientSocket, packet);
            }
            catch { }
        }

        #endregion

        #region Discovery

        public void StartDiscovery()
        {
            StopDiscovery();
            _discoveredServers.Clear();

            try
            {
                _discoveryRunning = true;

                _discoveryListener = new UdpClient();
                _discoveryListener.Client.SetSocketOption(SocketOptionLevel.Socket,
                    SocketOptionName.ReuseAddress, true);
                _discoveryListener.Client.Bind(new IPEndPoint(IPAddress.Any, NetworkHelper.DISCOVERY_PORT));
                _discoveryListener.EnableBroadcast = true;

                _discoveryThread = new Thread(DiscoveryListenThread);
                _discoveryThread.IsBackground = true;
                _discoveryThread.Start();

                FarmCOOPPlugin.Log.LogInfo("[NM] Discovery запущен");
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[NM] Discovery start error: " + ex.Message);
                _discoveryRunning = false;
            }
        }

        public void StopDiscovery()
        {
            _discoveryRunning = false;
            try
            {
                if (_discoveryListener != null)
                {
                    _discoveryListener.Close();
                    _discoveryListener = null;
                }
            }
            catch { }
        }

        private void DiscoveryListenThread()
        {
            FarmCOOPPlugin.Log.LogInfo("[NM] Discovery thread started");
            try
            {
                IPEndPoint endPoint = new IPEndPoint(IPAddress.Any, 0);
                while (_discoveryRunning && _discoveryListener != null)
                {
                    try
                    {
                        if (_discoveryListener != null && _discoveryListener.Available > 0)
                        {
                            byte[] data = _discoveryListener.Receive(ref endPoint);
                            string message = Encoding.UTF8.GetString(data);

                            if (message.StartsWith("FCOP_DISCOVER|"))
                            {
                                ProcessDiscoveryMessage(message, endPoint.Address.ToString());
                            }
                        }
                        Thread.Sleep(50);
                    }
                    catch (SocketException) { break; }
                    catch (ObjectDisposedException) { break; }
                }
            }
            catch (Exception ex)
            {
                if (_discoveryRunning)
                    FarmCOOPPlugin.Log.LogWarning("[NM] Discovery error: " + ex.Message);
            }
            FarmCOOPPlugin.Log.LogInfo("[NM] Discovery thread stopped");
        }

        private void ProcessDiscoveryMessage(string message, string senderIP)
        {
            string[] parts = message.Split('|');
            if (parts.Length < 5) return;

            string hostName = parts[1];
            int port = int.Parse(parts[2]);
            int pCount = int.Parse(parts[3]);
            int maxP = int.Parse(parts[4]);

            // Парсим все IP хоста
            List<string> hostIPs = new List<string>();
            if (parts.Length >= 6)
            {
                string[] ips = parts[5].Split(';');
                foreach (string hip in ips)
                {
                    string trimmed = hip.Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                        hostIPs.Add(trimmed);
                }
            }
            if (!hostIPs.Contains(senderIP))
                hostIPs.Add(senderIP);

            // Не показываем свой сервер
            if (IsHost && IsInSession) return;

            // Проверяем - это не мы сами?
            List<string> myIPs = NetworkHelper.GetAllLocalIPs();
            bool isSelf = true;
            foreach (string hip in hostIPs)
            {
                if (!myIPs.Contains(hip))
                {
                    isSelf = false;
                    break;
                }
            }
            // Если ВСЕ IP хоста — это наши IP, пропускаем
            if (isSelf && hostIPs.Count > 0) return;

            // Находим лучший IP для подключения - тот что в нашей подсети
            string bestIP = FindBestConnectIP(hostIPs);

            string capturedName = hostName;
            string capturedBestIP = bestIP;
            int capturedPort = port;
            int capturedPCount = pCount;
            int capturedMaxP = maxP;

            EnqueueMainThread(delegate
            {
                // Удаляем все старые записи этого хоста
                _discoveredServers.RemoveAll(delegate (DiscoveredServer s)
                {
                    return s.HostName == capturedName && s.Port == capturedPort;
                });

                DiscoveredServer server = new DiscoveredServer();
                server.HostName = capturedName;
                server.IP = capturedBestIP;
                server.Port = capturedPort;
                server.PlayerCount = capturedPCount;
                server.MaxPlayers = capturedMaxP;
                server.LastSeen = Time.realtimeSinceStartup;

                _discoveredServers.Add(server);

                if (OnServersUpdated != null) OnServersUpdated();
            });
        }

        /// <summary>
        /// Из списка IP хоста выбирает тот, до которого мы сможем дотянуться
        /// </summary>
        private string FindBestConnectIP(List<string> hostIPs)
        {
            if (hostIPs.Count == 0) return "127.0.0.1";
            if (hostIPs.Count == 1) return hostIPs[0];

            // Получаем наши интерфейсы
            List<NetworkInterfaceInfo> myInterfaces = NetworkHelper.GetAllNetworkInterfaces();

            // Для каждого IP хоста проверяем, есть ли у нас интерфейс в той же подсети
            foreach (string hostIP in hostIPs)
            {
                foreach (NetworkInterfaceInfo myIf in myInterfaces)
                {
                    if (NetworkHelper.AreInSameSubnet(hostIP, myIf.IP, myIf.SubnetMask))
                    {
                        FarmCOOPPlugin.Log.LogInfo("[NM] Лучший IP: " + hostIP +
                            " (в подсети с " + myIf.IP + ")");
                        return hostIP;
                    }
                }
            }

            // Если не нашли общую подсеть, берём первый LAN IP
            foreach (string hip in hostIPs)
            {
                if (NetworkHelper.IsLanIP(hip))
                    return hip;
            }

            return hostIPs[0];
        }

        #endregion

        #region World Sync

        public void SendWorldSyncRequest()
        {
            if (IsHost) return;
            NetworkPacket packet = new NetworkPacket(PacketType.WorldSyncRequest, LocalPlayerId);
            SendToHost(packet);
        }

        public void BroadcastWorldData(byte[] batchData, bool isFirst, bool isLast)
        {
            if (!IsHost) return;
            PacketType type = isLast ? PacketType.WorldSyncComplete : PacketType.WorldObjectBatch;
            NetworkPacket packet = new NetworkPacket(type, 0, batchData);
            BroadcastToClients(packet);
        }

        public void SendWorldDataToPlayer(int playerId, byte[] batchData, bool isLast)
        {
            if (!IsHost) return;
            PacketType type = isLast ? PacketType.WorldSyncComplete : PacketType.WorldObjectBatch;
            NetworkPacket packet = new NetworkPacket(type, 0, batchData);
            SendToPlayer(playerId, packet);
        }

        #endregion

        #region Packet Handling

        private void ProcessReceivedData(byte[] data, int fromPlayerId, bool isOnHost)
        {
            NetworkPacket packet = NetworkPacket.Deserialize(data);
            if (packet == null) return;

            switch (packet.Type)
            {
                case PacketType.Heartbeat:
                    HandleHeartbeat(fromPlayerId);
                    break;
                case PacketType.HeartbeatResponse:
                    break;
                case PacketType.PlayerPosition:
                    HandlePlayerPosition(packet, fromPlayerId, isOnHost);
                    break;
                case PacketType.PlayerList:
                    HandlePlayerList(packet);
                    break;
                case PacketType.PlayerJoined:
                    HandlePlayerJoinedPacket(packet);
                    break;
                case PacketType.PlayerLeft:
                    HandlePlayerLeftPacket(packet);
                    break;
                case PacketType.Kick:
                    HandleKicked(packet);
                    break;
                case PacketType.Disconnect:
                    if (isOnHost) RemovePlayer(fromPlayerId);
                    break;
                case PacketType.ChatMessage:
                    HandleChatMessage(packet, fromPlayerId, isOnHost);
                    break;
                case PacketType.WorldSyncRequest:
                    if (isOnHost) HandleWorldSyncRequest(fromPlayerId);
                    break;
                case PacketType.WorldObjectBatch:
                    if (!isOnHost) HandleWorldObjectBatch(packet);
                    break;
                case PacketType.WorldSyncComplete:
                    if (!isOnHost) HandleWorldSyncComplete(packet);
                    break;
            }
        }

        private void HandleHeartbeat(int fromPlayerId)
        {
            TcpClient client;
            lock (_lock)
            {
                _clientConnections.TryGetValue(fromPlayerId, out client);
                if (ConnectedPlayers.ContainsKey(fromPlayerId))
                    ConnectedPlayers[fromPlayerId].LastHeartbeat = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            if (client != null)
            {
                NetworkPacket response = new NetworkPacket(PacketType.HeartbeatResponse, 0);
                try { SendTcpPacket(client, response); } catch { }
            }
        }

        private void HandlePlayerPosition(NetworkPacket packet, int fromPlayerId, bool isOnHost)
        {
            try
            {
                PlayerData pd = PlayerData.Deserialize(packet.Data);
                int actualId = isOnHost ? fromPlayerId : pd.PlayerId;

                lock (_lock)
                {
                    if (ConnectedPlayers.ContainsKey(actualId))
                    {
                        ConnectedPlayers[actualId].PosX = pd.PosX;
                        ConnectedPlayers[actualId].PosY = pd.PosY;
                        ConnectedPlayers[actualId].PosZ = pd.PosZ;
                        ConnectedPlayers[actualId].RotY = pd.RotY;
                    }
                }

                int cId = actualId;
                Vector3 cPos = pd.GetPosition();
                float cRot = pd.RotY;
                EnqueueMainThread(delegate
                {
                    if (OnPlayerPositionUpdated != null)
                        OnPlayerPositionUpdated(cId, cPos, cRot);
                });

                if (isOnHost)
                {
                    pd.PlayerId = fromPlayerId;
                    NetworkPacket relay = new NetworkPacket(PacketType.PlayerPosition, fromPlayerId, pd.Serialize());
                    BroadcastToClients(relay, fromPlayerId);
                }
            }
            catch { }
        }

        private void HandlePlayerList(NetworkPacket packet)
        {
            if (IsHost) return;
            try
            {
                PlayerData[] players = PlayerData.DeserializeMultiple(packet.Data);
                EnqueueMainThread(delegate
                {
                    lock (_lock)
                    {
                        List<int> oldKeys = ConnectedPlayers.Keys.ToList();
                        ConnectedPlayers.Clear();
                        foreach (PlayerData p in players)
                        {
                            ConnectedPlayers[p.PlayerId] = p;
                            if (!oldKeys.Contains(p.PlayerId))
                                if (OnPlayerJoined != null) OnPlayerJoined(p);
                        }
                        foreach (int key in oldKeys)
                        {
                            if (!ConnectedPlayers.ContainsKey(key))
                                if (OnPlayerLeft != null) OnPlayerLeft(key);
                        }
                    }
                });
            }
            catch { }
        }

        private void HandlePlayerJoinedPacket(NetworkPacket packet)
        {
            try
            {
                PlayerData p = PlayerData.Deserialize(packet.Data);
                EnqueueMainThread(delegate
                {
                    lock (_lock) { ConnectedPlayers[p.PlayerId] = p; }
                    if (OnPlayerJoined != null) OnPlayerJoined(p);
                });
            }
            catch { }
        }

        private void HandlePlayerLeftPacket(NetworkPacket packet)
        {
            int id = packet.SenderId;
            EnqueueMainThread(delegate
            {
                lock (_lock) { ConnectedPlayers.Remove(id); }
                if (OnPlayerLeft != null) OnPlayerLeft(id);
            });
        }

        private void HandleKicked(NetworkPacket packet)
        {
            string reason = packet.GetDataAsString();
            EnqueueMainThread(delegate
            {
                Disconnect();
                if (OnConnectionFailed != null)
                    OnConnectionFailed("Кикнуты: " + reason);
            });
        }

        private void HandleChatMessage(NetworkPacket packet, int fromPlayerId, bool isOnHost)
        {
            string msg = packet.GetDataAsString();
            EnqueueMainThread(delegate
            {
                if (OnChatMessage != null) OnChatMessage(msg);
            });
            if (isOnHost) BroadcastToClients(packet, fromPlayerId);
        }

        private void HandleWorldSyncRequest(int fromPlayerId)
        {
            int cId = fromPlayerId;
            EnqueueMainThread(delegate
            {
                if (WorldSyncManager.Instance != null)
                    WorldSyncManager.Instance.SendWorldStateToPlayer(cId);
            });
        }

        private void HandleWorldObjectBatch(NetworkPacket packet)
        {
            _pendingWorldBatches.Add(packet.Data);
        }

        private void HandleWorldSyncComplete(NetworkPacket packet)
        {
            if (packet.Data != null && packet.Data.Length > 0)
                _pendingWorldBatches.Add(packet.Data);

            List<byte[]> batches = new List<byte[]>(_pendingWorldBatches);
            _pendingWorldBatches.Clear();

            EnqueueMainThread(delegate
            {
                List<WorldObjectData> objects = new List<WorldObjectData>();
                foreach (byte[] b in batches)
                {
                    try
                    {
                        objects.AddRange(WorldObjectData.DeserializeBatch(b));
                    }
                    catch { }
                }
                if (WorldSyncManager.Instance != null)
                    WorldSyncManager.Instance.ApplyWorldState(objects);
            });
        }

        #endregion

        #region Common

        private void SendHeartbeat()
        {
            if (!IsHost)
            {
                SendToHost(new NetworkPacket(PacketType.Heartbeat, LocalPlayerId));
            }
        }

        private void CheckHeartbeatTimeouts()
        {
            if (!IsHost) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            List<int> timedOut = new List<int>();
            lock (_lock)
            {
                foreach (KeyValuePair<int, PlayerData> kvp in ConnectedPlayers)
                {
                    if (kvp.Key == LocalPlayerId) continue;
                    if (now - kvp.Value.LastHeartbeat > (long)(NetworkHelper.HEARTBEAT_TIMEOUT * 1000))
                        timedOut.Add(kvp.Key);
                }
            }
            foreach (int id in timedOut)
                RemovePlayer(id);
        }

        private void SendLocalPlayerPosition()
        {
            if (PlayerSyncManager.Instance == null) return;
            GameObject go = PlayerSyncManager.Instance.GetLocalPlayerObject();
            if (go == null) return;

            PlayerData pd = new PlayerData();
            pd.PlayerId = LocalPlayerId;
            pd.PosX = go.transform.position.x;
            pd.PosY = go.transform.position.y;
            pd.PosZ = go.transform.position.z;
            pd.RotY = go.transform.eulerAngles.y;

            NetworkPacket pkt = new NetworkPacket(PacketType.PlayerPosition, LocalPlayerId, pd.Serialize());
            if (IsHost) BroadcastToClients(pkt);
            else SendToHost(pkt);
        }

        public void SendChatMessage(string message)
        {
            if (!IsInSession) return;
            string full = LocalPlayerName + ": " + message;
            NetworkPacket pkt = new NetworkPacket(PacketType.ChatMessage, LocalPlayerId,
                NetworkPacket.StringToData(full));
            if (IsHost)
            {
                BroadcastToClients(pkt);
                if (OnChatMessage != null) OnChatMessage(full);
            }
            else
            {
                SendToHost(pkt);
                if (OnChatMessage != null) OnChatMessage(full);
            }
        }

        private void RemovePlayer(int playerId)
        {
            int cId = playerId;
            EnqueueMainThread(delegate
            {
                lock (_lock)
                {
                    ConnectedPlayers.Remove(cId);
                    if (_clientConnections.ContainsKey(cId))
                    {
                        try { _clientConnections[cId].Close(); } catch { }
                        _clientConnections.Remove(cId);
                    }
                }
                if (OnPlayerLeft != null) OnPlayerLeft(cId);
                if (IsHost) BroadcastPlayerList();
            });
        }

        public void Disconnect()
        {
            if (!IsInSession && !_sessionRunning) return;

            FarmCOOPPlugin.Log.LogInfo("[NM] Отключение...");
            _sessionRunning = false;

            if (!IsHost && _clientSocket != null && _clientSocket.Connected)
            {
                try
                {
                    SendTcpPacket(_clientSocket, new NetworkPacket(PacketType.Disconnect, LocalPlayerId));
                }
                catch { }
            }

            lock (_lock)
            {
                foreach (KeyValuePair<int, TcpClient> kvp in _clientConnections)
                    try { kvp.Value.Close(); } catch { }
                _clientConnections.Clear();
                ConnectedPlayers.Clear();
            }

            try { if (_clientSocket != null) _clientSocket.Close(); } catch { }
            _clientSocket = null;
            try { if (_tcpListener != null) _tcpListener.Stop(); } catch { }
            _tcpListener = null;
            try { if (_udpClient != null) _udpClient.Close(); } catch { }
            _udpClient = null;

            StopDiscovery();

            IsHost = false;
            IsConnected = false;
            IsInSession = false;
            _pendingWorldBatches.Clear();

            if (OnSessionEnded != null) OnSessionEnded();
        }

        private void SendTcpPacket(TcpClient client, NetworkPacket packet)
        {
            if (client == null || !client.Connected) return;
            byte[] data = packet.Serialize();
            NetworkStream stream = client.GetStream();
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        private void EnqueueMainThread(Action action)
        {
            lock (_mainThreadActions)
            {
                _mainThreadActions.Enqueue(action);
            }
        }

        #endregion
    }
}