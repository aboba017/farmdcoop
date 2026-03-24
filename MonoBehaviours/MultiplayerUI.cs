using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using FarmCOOP.Utils;

namespace FarmCOOP.MonoBehaviours
{
    public class MultiplayerUI : MonoBehaviour
    {
        public static MultiplayerUI Instance { get; private set; }

        private enum UIState
        {
            Hidden,
            MainMenu,
            HostSetup,
            JoinMenu,
            InGame
        }

        private UIState _state = UIState.Hidden;
        private bool _showUI = false;
        private bool _isConnecting = false;

        private string _playerName = "";
        private string _connectIP = "";
        private string _connectPort = "7777";
        private string _chatInput = "";

        private List<string> _chatMessages;
        private Vector2 _chatScrollPos;
        private bool _showChat = false;

        private Vector2 _playerListScroll;
        private Vector2 _serverListScroll;

        private Rect _mainWindowRect;
        private Rect _playerListRect;
        private Rect _chatRect;

        private string _statusMessage = "";
        private float _statusTimer;

        private KeyCode _toggleKey = KeyCode.F2;
        private KeyCode _chatKey = KeyCode.T;

        private Texture2D _darkBg;
        private Texture2D _btnBg;
        private Texture2D _btnHover;
        private Texture2D _btnActive;
        private Texture2D _kickBg;
        private Texture2D _kickHover;
        private Texture2D _fieldBg;
        private Texture2D _disconnectBg;
        private Texture2D _disconnectHover;

        private void Awake()
        {
            Instance = this;
            _chatMessages = new List<string>();
            _mainWindowRect = new Rect(20, 20, 420, 520);
            _playerListRect = new Rect(Screen.width - 280, 20, 260, 350);
            _chatRect = new Rect(20, Screen.height - 250, 350, 230);

            _darkBg = MakeTex(2, 2, new Color(0.1f, 0.1f, 0.15f, 0.95f));
            _btnBg = MakeTex(2, 2, new Color(0.2f, 0.4f, 0.2f, 1f));
            _btnHover = MakeTex(2, 2, new Color(0.3f, 0.6f, 0.3f, 1f));
            _btnActive = MakeTex(2, 2, new Color(0.15f, 0.35f, 0.15f, 1f));
            _kickBg = MakeTex(2, 2, new Color(0.6f, 0.15f, 0.15f, 1f));
            _kickHover = MakeTex(2, 2, new Color(0.8f, 0.2f, 0.2f, 1f));
            _fieldBg = MakeTex(2, 2, new Color(0.15f, 0.15f, 0.2f, 1f));
            _disconnectBg = MakeTex(2, 2, new Color(0.6f, 0.15f, 0.15f, 1f));
            _disconnectHover = MakeTex(2, 2, new Color(0.8f, 0.2f, 0.2f, 1f));
        }

        private void Start()
        {
            if (NetworkManager.Instance != null)
                _playerName = NetworkManager.Instance.LocalPlayerName;
            else
                _playerName = "Player_" + UnityEngine.Random.Range(1000, 9999);

            NetworkManager nm = NetworkManager.Instance;
            if (nm != null)
            {
                nm.OnSessionStarted += delegate
                {
                    _state = UIState.InGame;
                    _isConnecting = false;
                };
                nm.OnSessionEnded += delegate
                {
                    _state = _showUI ? UIState.MainMenu : UIState.Hidden;
                    _isConnecting = false;
                    SetStatus("Отключён от сессии");
                };
                nm.OnConnectionFailed += delegate (string reason)
                {
                    _isConnecting = false;
                    SetStatus("Ошибка: " + reason);
                };
                nm.OnStatusMessage += delegate (string msg)
                {
                    SetStatus(msg);
                };
                nm.OnChatMessage += delegate (string msg) { AddChatMessage(msg); };
                nm.OnPlayerJoined += delegate (PlayerData p)
                {
                    AddChatMessage("[Система] " + p.PlayerName + " подключился");
                };
                nm.OnPlayerLeft += delegate (int id)
                {
                    AddChatMessage("[Система] Игрок " + id + " отключился");
                };
            }
        }

        private void Update()
        {
            if (UnityEngine.Input.GetKeyDown(_toggleKey))
            {
                _showUI = !_showUI;
                if (_showUI && NetworkManager.Instance != null && !NetworkManager.Instance.IsInSession)
                    _state = UIState.MainMenu;
                else if (!_showUI && NetworkManager.Instance != null && !NetworkManager.Instance.IsInSession)
                    _state = UIState.Hidden;
            }

            if (UnityEngine.Input.GetKeyDown(_chatKey) && NetworkManager.Instance != null && NetworkManager.Instance.IsInSession)
            {
                _showChat = !_showChat;
            }

            if (_statusTimer > 0)
                _statusTimer -= Time.deltaTime;
        }

        private void OnGUI()
        {
            if (NetworkManager.Instance != null && NetworkManager.Instance.IsInSession)
            {
                DrawConnectionInfo();

                if (_showChat)
                    _chatRect = GUILayout.Window(102, _chatRect, DrawChatWindow, "Чат", CreateWindowStyle());

                if (UnityEngine.Input.GetKey(KeyCode.Tab))
                    _playerListRect = GUILayout.Window(101, _playerListRect, DrawPlayerListWindow, "Игроки", CreateWindowStyle());
            }

            if (!_showUI && (NetworkManager.Instance == null || !NetworkManager.Instance.IsInSession)) return;
            if (_state == UIState.Hidden) return;

            if (_state != UIState.InGame || _showUI)
            {
                _mainWindowRect = GUILayout.Window(100, _mainWindowRect, DrawMainWindow,
                    "FarmCOOP - LAN Мультиплеер", CreateWindowStyle());
            }
        }

        private GUIStyle CreateWindowStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.window);
            style.normal.background = _darkBg;
            style.padding = new RectOffset(10, 10, 25, 10);
            return style;
        }

        private GUIStyle CreateButtonStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.button);
            style.normal.background = _btnBg;
            style.hover.background = _btnHover;
            style.active.background = _btnActive;
            style.normal.textColor = Color.white;
            style.fontSize = 14;
            style.padding = new RectOffset(8, 8, 6, 6);
            style.margin = new RectOffset(4, 4, 3, 3);
            return style;
        }

        private GUIStyle CreateLabelStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.normal.textColor = Color.white;
            style.fontSize = 14;
            return style;
        }

        private GUIStyle CreateHeaderStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.normal.textColor = new Color(0.4f, 0.8f, 1f);
            style.fontSize = 18;
            style.fontStyle = UnityEngine.FontStyle.Bold;
            style.alignment = UnityEngine.TextAnchor.MiddleCenter;
            return style;
        }

        private GUIStyle CreateTextFieldStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.textField);
            style.normal.background = _fieldBg;
            style.normal.textColor = Color.white;
            style.fontSize = 14;
            style.padding = new RectOffset(6, 6, 4, 4);
            return style;
        }

        private GUIStyle CreateKickButtonStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.button);
            style.normal.background = _kickBg;
            style.hover.background = _kickHover;
            style.normal.textColor = Color.white;
            style.fontSize = 12;
            return style;
        }

        private GUIStyle CreateChatStyle()
        {
            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.normal.textColor = new Color(0.9f, 0.9f, 0.9f);
            style.fontSize = 12;
            style.wordWrap = true;
            return style;
        }

        private void DrawMainWindow(int windowId)
        {
            switch (_state)
            {
                case UIState.MainMenu:
                    DrawMainMenu();
                    break;
                case UIState.HostSetup:
                    DrawHostSetup();
                    break;
                case UIState.JoinMenu:
                    DrawJoinMenu();
                    break;
                case UIState.InGame:
                    DrawInGameMenu();
                    break;
            }

            if (_statusTimer > 0 && !string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(10);
                GUIStyle statusStyle = CreateLabelStyle();
                statusStyle.normal.textColor = Color.yellow;
                statusStyle.alignment = UnityEngine.TextAnchor.MiddleCenter;
                statusStyle.wordWrap = true;
                statusStyle.fontSize = 12;
                GUILayout.Label(_statusMessage, statusStyle);
            }

            GUILayout.Space(5);
            GUIStyle hintStyle = CreateLabelStyle();
            hintStyle.fontSize = 11;
            hintStyle.normal.textColor = new Color(0.6f, 0.6f, 0.6f);
            hintStyle.alignment = UnityEngine.TextAnchor.MiddleCenter;
            GUILayout.Label("F2 - меню | Tab - игроки | T - чат", hintStyle);

            GUI.DragWindow(new Rect(0, 0, 10000, 25));
        }

        private void DrawMainMenu()
        {
            GUIStyle labelStyle = CreateLabelStyle();
            GUIStyle headerStyle = CreateHeaderStyle();
            GUIStyle buttonStyle = CreateButtonStyle();
            GUIStyle textFieldStyle = CreateTextFieldStyle();

            GUILayout.Space(10);
            GUILayout.Label("LAN Кооператив", headerStyle);
            GUILayout.Space(15);

            GUILayout.Label("Имя игрока:", labelStyle);
            _playerName = GUILayout.TextField(_playerName, 20, textFieldStyle);
            if (NetworkManager.Instance != null)
                NetworkManager.Instance.LocalPlayerName = _playerName;

            GUILayout.Space(20);

            if (GUILayout.Button("Создать сервер", buttonStyle, GUILayout.Height(40)))
            {
                _state = UIState.HostSetup;
            }

            GUILayout.Space(8);

            if (GUILayout.Button("Присоединиться", buttonStyle, GUILayout.Height(40)))
            {
                _state = UIState.JoinMenu;
                if (NetworkManager.Instance != null)
                    NetworkManager.Instance.StartDiscovery();
            }

            GUILayout.Space(20);

            GUIStyle infoStyle = CreateLabelStyle();
            infoStyle.fontSize = 12;
            infoStyle.normal.textColor = new Color(0.7f, 0.7f, 0.7f);
            infoStyle.wordWrap = true;
            GUILayout.Label("Ваш IP: " + NetworkHelper.GetLocalIPAddress(), infoStyle);
            GUILayout.Label("Макс. игроков: " + NetworkHelper.MAX_PLAYERS, infoStyle);
        }

        private void DrawHostSetup()
        {
            GUIStyle labelStyle = CreateLabelStyle();
            GUIStyle headerStyle = CreateHeaderStyle();
            GUIStyle buttonStyle = CreateButtonStyle();

            GUILayout.Space(10);
            GUILayout.Label("Создание сервера", headerStyle);
            GUILayout.Space(15);

            GUILayout.Label("Ваше имя: " + _playerName, labelStyle);
            GUILayout.Label("IP: " + NetworkHelper.GetLocalIPAddress(), labelStyle);
            GUILayout.Label("Порт: " + NetworkHelper.DEFAULT_PORT, labelStyle);
            GUILayout.Label("Макс. игроков: " + NetworkHelper.MAX_PLAYERS, labelStyle);

            GUILayout.Space(20);

            if (GUILayout.Button("Запустить сервер", buttonStyle, GUILayout.Height(40)))
            {
                if (NetworkManager.Instance != null)
                {
                    NetworkManager.Instance.StartHost();
                    SetStatus("Сервер запущен!");
                }
            }

            GUILayout.Space(10);

            if (GUILayout.Button("Назад", buttonStyle, GUILayout.Height(30)))
            {
                _state = UIState.MainMenu;
            }
        }

        private void DrawJoinMenu()
        {
            GUIStyle labelStyle = CreateLabelStyle();
            GUIStyle headerStyle = CreateHeaderStyle();
            GUIStyle buttonStyle = CreateButtonStyle();
            GUIStyle textFieldStyle = CreateTextFieldStyle();

            GUILayout.Space(10);
            GUILayout.Label("Подключение к серверу", headerStyle);
            GUILayout.Space(15);

            // Блокируем кнопки если идёт подключение
            GUI.enabled = !_isConnecting;

            GUILayout.Label("IP адрес сервера:", labelStyle);
            _connectIP = GUILayout.TextField(_connectIP, 15, textFieldStyle);

            GUILayout.Label("Порт:", labelStyle);
            _connectPort = GUILayout.TextField(_connectPort, 5, textFieldStyle);

            GUILayout.Space(5);

            if (_isConnecting)
            {
                GUIStyle connectingStyle = CreateLabelStyle();
                connectingStyle.normal.textColor = Color.yellow;
                connectingStyle.alignment = UnityEngine.TextAnchor.MiddleCenter;
                GUILayout.Label("Подключение...", connectingStyle, GUILayout.Height(35));
            }
            else
            {
                if (GUILayout.Button("Подключиться", buttonStyle, GUILayout.Height(35)))
                {
                    int port;
                    if (!int.TryParse(_connectPort, out port))
                        port = NetworkHelper.DEFAULT_PORT;

                    if (!string.IsNullOrEmpty(_connectIP.Trim()))
                    {
                        _isConnecting = true;
                        SetStatus("Подключение к " + _connectIP + ":" + port + "...");
                        if (NetworkManager.Instance != null)
                        {
                            NetworkManager.Instance.ConnectToHost(_connectIP.Trim(), port);
                        }
                    }
                    else
                    {
                        SetStatus("Введите IP адрес!");
                    }
                }
            }

            GUILayout.Space(15);

            GUILayout.Label("Найденные серверы в LAN:", headerStyle);
            GUILayout.Space(5);

            if (GUILayout.Button("Обновить", buttonStyle, GUILayout.Height(25)))
            {
                if (NetworkManager.Instance != null)
                    NetworkManager.Instance.StartDiscovery();
                SetStatus("Поиск серверов...");
            }

            GUILayout.Space(5);

            _serverListScroll = GUILayout.BeginScrollView(_serverListScroll, GUILayout.Height(120));

            IReadOnlyList<NetworkManager.DiscoveredServer> servers = null;
            if (NetworkManager.Instance != null)
                servers = NetworkManager.Instance.DiscoveredServers;

            if (servers != null && servers.Count > 0)
            {
                foreach (NetworkManager.DiscoveredServer server in servers)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(server.HostName + " (" + server.IP + ") [" +
                        server.PlayerCount + "/" + server.MaxPlayers + "]", labelStyle);

                    if (!_isConnecting)
                    {
                        if (GUILayout.Button(">", buttonStyle, GUILayout.Width(30)))
                        {
                            _connectIP = server.IP;
                            _isConnecting = true;
                            SetStatus("Подключение к " + server.HostName + "...");
                            if (NetworkManager.Instance != null)
                            {
                                NetworkManager.Instance.ConnectToHost(server.IP, server.Port);
                            }
                        }
                    }
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                GUIStyle emptyStyle = CreateLabelStyle();
                emptyStyle.normal.textColor = Color.gray;
                emptyStyle.alignment = UnityEngine.TextAnchor.MiddleCenter;
                GUILayout.Label("Серверы не найдены...", emptyStyle);
            }

            GUILayout.EndScrollView();

            GUI.enabled = true;

            GUILayout.Space(10);

            if (GUILayout.Button("Назад", buttonStyle, GUILayout.Height(30)))
            {
                _isConnecting = false;
                if (NetworkManager.Instance != null)
                    NetworkManager.Instance.StopDiscovery();
                _state = UIState.MainMenu;
            }
        }

        private void DrawInGameMenu()
        {
            GUIStyle labelStyle = CreateLabelStyle();
            GUIStyle headerStyle = CreateHeaderStyle();
            GUIStyle buttonStyle = CreateButtonStyle();
            GUIStyle kickButtonStyle = CreateKickButtonStyle();

            GUILayout.Space(10);
            GUILayout.Label("В игре", headerStyle);
            GUILayout.Space(10);

            NetworkManager nm = NetworkManager.Instance;
            if (nm == null) return;

            GUILayout.Label("Роль: " + (nm.IsHost ? "Хост" : "Клиент"), labelStyle);
            GUILayout.Label("Ваш ID: " + nm.LocalPlayerId, labelStyle);

            int playerCount;
            lock (nm.ConnectedPlayers)
            {
                playerCount = nm.ConnectedPlayers.Count;
            }
            GUILayout.Label("Игроков: " + playerCount + "/" + NetworkHelper.MAX_PLAYERS, labelStyle);

            if (nm.IsHost)
            {
                GUILayout.Label("IP: " + NetworkHelper.GetLocalIPAddress() + ":" + NetworkHelper.DEFAULT_PORT, labelStyle);
            }

            GUILayout.Space(10);

            _playerListScroll = GUILayout.BeginScrollView(_playerListScroll, GUILayout.Height(150));

            KeyValuePair<int, PlayerData>[] players;
            lock (nm.ConnectedPlayers)
            {
                players = nm.ConnectedPlayers.ToArray();
            }

            foreach (KeyValuePair<int, PlayerData> kvp in players)
            {
                PlayerData player = kvp.Value;
                GUILayout.BeginHorizontal();

                string role = player.IsHost ? " [Хост]" : "";
                string you = (kvp.Key == nm.LocalPlayerId) ? " (Вы)" : "";
                Color nameColor = player.IsHost ? new Color(1f, 0.85f, 0.3f) : Color.white;

                GUIStyle playerStyle = CreateLabelStyle();
                playerStyle.normal.textColor = nameColor;
                GUILayout.Label("* " + player.PlayerName + role + you, playerStyle);

                if (nm.IsHost && kvp.Key != nm.LocalPlayerId)
                {
                    if (GUILayout.Button("Кик", kickButtonStyle, GUILayout.Width(50), GUILayout.Height(22)))
                    {
                        nm.KickPlayer(kvp.Key);
                        SetStatus("Игрок " + player.PlayerName + " кикнут");
                    }
                }

                GUILayout.EndHorizontal();
            }

            GUILayout.EndScrollView();

            GUILayout.Space(10);

            GUIStyle disconnectStyle = new GUIStyle(GUI.skin.button);
            disconnectStyle.normal.background = _disconnectBg;
            disconnectStyle.hover.background = _disconnectHover;
            disconnectStyle.normal.textColor = Color.white;
            disconnectStyle.fontSize = 14;

            if (GUILayout.Button("Отключиться", disconnectStyle, GUILayout.Height(35)))
            {
                nm.Disconnect();
                _state = UIState.MainMenu;
            }

            GUILayout.Space(5);

            if (GUILayout.Button("Скрыть меню", buttonStyle, GUILayout.Height(25)))
            {
                _showUI = false;
            }
        }

        private void DrawPlayerListWindow(int windowId)
        {
            GUIStyle labelStyle = CreateLabelStyle();
            GUIStyle headerStyle = CreateHeaderStyle();
            GUIStyle kickButtonStyle = CreateKickButtonStyle();

            NetworkManager nm = NetworkManager.Instance;
            if (nm == null) return;

            GUILayout.Space(5);
            GUILayout.Label("Подключённые игроки", headerStyle);
            GUILayout.Space(10);

            KeyValuePair<int, PlayerData>[] players;
            lock (nm.ConnectedPlayers)
            {
                players = nm.ConnectedPlayers.ToArray();
            }

            foreach (KeyValuePair<int, PlayerData> kvp in players)
            {
                PlayerData player = kvp.Value;
                GUILayout.BeginHorizontal();

                string role = player.IsHost ? " *" : "";
                string you = (kvp.Key == nm.LocalPlayerId) ? " (Вы)" : "";

                Color nameColor = player.IsHost ? new Color(1f, 0.85f, 0.3f) : Color.white;
                GUIStyle playerStyle = CreateLabelStyle();
                playerStyle.normal.textColor = nameColor;
                playerStyle.fontSize = 15;

                GUILayout.Label(role + " " + player.PlayerName + you, playerStyle);

                if (nm.IsHost && kvp.Key != nm.LocalPlayerId)
                {
                    if (GUILayout.Button("X", kickButtonStyle, GUILayout.Width(30), GUILayout.Height(22)))
                    {
                        nm.KickPlayer(kvp.Key);
                    }
                }

                GUILayout.EndHorizontal();
                GUILayout.Space(3);
            }

            GUILayout.FlexibleSpace();

            GUIStyle countStyle = CreateLabelStyle();
            countStyle.alignment = UnityEngine.TextAnchor.MiddleCenter;
            countStyle.normal.textColor = Color.gray;
            GUILayout.Label(players.Length + "/" + NetworkHelper.MAX_PLAYERS + " игроков", countStyle);

            GUI.DragWindow(new Rect(0, 0, 10000, 25));
        }

        private void DrawChatWindow(int windowId)
        {
            GUIStyle chatStyle = CreateChatStyle();
            GUIStyle buttonStyle = CreateButtonStyle();
            GUIStyle textFieldStyle = CreateTextFieldStyle();

            _chatScrollPos = GUILayout.BeginScrollView(_chatScrollPos, GUILayout.Height(160));
            foreach (string msg in _chatMessages)
            {
                GUILayout.Label(msg, chatStyle);
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            _chatInput = GUILayout.TextField(_chatInput, 100, textFieldStyle, GUILayout.Height(22));

            bool sendPressed = GUILayout.Button(">>", buttonStyle, GUILayout.Width(35), GUILayout.Height(22));
            bool enterPressed = Event.current.isKey && Event.current.keyCode == KeyCode.Return;

            if ((sendPressed || enterPressed) && !string.IsNullOrEmpty(_chatInput) && _chatInput.Trim().Length > 0)
            {
                if (NetworkManager.Instance != null)
                    NetworkManager.Instance.SendChatMessage(_chatInput);
                _chatInput = "";
            }
            GUILayout.EndHorizontal();

            GUI.DragWindow(new Rect(0, 0, 10000, 25));
        }

        private void DrawConnectionInfo()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm == null || !nm.IsInSession) return;

            int playerCount;
            lock (nm.ConnectedPlayers)
            {
                playerCount = nm.ConnectedPlayers.Count;
            }

            string info = "FarmCOOP | " + (nm.IsHost ? "Хост" : "Клиент") +
                " | Игроков: " + playerCount + "/" + NetworkHelper.MAX_PLAYERS;

            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.normal.textColor = new Color(0.5f, 1f, 0.5f, 0.8f);
            style.fontSize = 12;
            style.alignment = UnityEngine.TextAnchor.UpperRight;

            GUI.Label(new Rect(Screen.width - 350, 5, 340, 20), info, style);
        }

        private void AddChatMessage(string msg)
        {
            _chatMessages.Add("[" + DateTime.Now.ToString("HH:mm") + "] " + msg);
            if (_chatMessages.Count > 100)
                _chatMessages.RemoveAt(0);
            _chatScrollPos.y = float.MaxValue;
        }

        private void SetStatus(string message)
        {
            _statusMessage = message;
            _statusTimer = 8f;
        }

        private Texture2D MakeTex(int width, int height, Color col)
        {
            Color[] pix = new Color[width * height];
            for (int i = 0; i < pix.Length; i++)
                pix[i] = col;
            Texture2D result = new Texture2D(width, height);
            result.SetPixels(pix);
            result.Apply();
            return result;
        }
    }
}