using Lab9;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using static UnityEngine.GraphicsBuffer;

public class SocketsUDPClient : MonoBehaviour
{
    public string serverIp = "127.0.0.1";
    public int port = 9050;
    public string userName = "Player";
    public bool autoStart = true;

    private bool gameStarted = false;

    // =============================================================================================
    //  GIVEN CODE - nothing to modify until the TODO area
    // =============================================================================================

    const int MaxPacketSize = 64 * 1024;

    Socket m_socket;                                          // the only socket
    NetSim m_sim;
    [SerializeField] float simLatency = 0.1f;
    [SerializeField] float simJitter = 0.03f;
    [SerializeField] float simDropChance = 0.1f;
    volatile bool m_joinRequested;
    EndPoint m_serverEndPoint;                                // where your messages go
    readonly List<Thread> m_threads = new List<Thread>();
    readonly ConcurrentQueue<byte[]> m_inbox = new ConcurrentQueue<byte[]>();
    readonly List<string> m_log = new List<string>();
    readonly HashSet<int> m_warned = new HashSet<int>();
    volatile bool m_running;
    bool m_joinConfirmed = false;
    string m_playerList = "";
    string m_roomInfo = "";
    string m_joinError = "";

    // Reliable UDP
    DeliveryNotificationManager m_delivery;
    ReliableChannel m_eventsChannel;
    ReliableChannel m_inputChannel;
    ReliableChannel m_replicationChannel;
    float m_reliableTimer = 0f;
    const float ReliableInterval = 0.05f;

    // TCP chat integration
    [SerializeField] private SocketsTCPClient tcpChatClient;


    //World Replication
    [SerializeField] GameObject[] m_prefabs;
    LinkingContext m_linking = new LinkingContext();
    ReplicationManagerClient m_replication;
    int m_PlayerNetId = 0;
    bool m_sceneReady;
    float m_readyTimer;

    [SerializeField] Transform m_localPlayerCube;
    [SerializeField] Transform m_serverNpcCube;
    private float m_sendPlayerDataTimer;

    [SerializeField]
    private float m_secondsBetweenUpdate = 0.1f;

    [SerializeField] KeyCode m_shootKey = KeyCode.F;
    Vector3 m_lastMoveDirection = Vector3.forward;
    [SerializeField] AudioClip m_shotSound;
    [SerializeField] bool m_showOverlayInGame = true;
    float m_lastLocalShot = -999f;

    //Ping / timeout
    [SerializeField] float m_pingInterval = 1f;     // send PING: every second
    [SerializeField] float m_serverTimeout = 5f;    // nothing from the server in this time: it is gone
    float m_pingTimer;
    float m_lastHeardFromServer;

    //Predict/Reconcile
    PredictedPlayer m_predicted = new PredictedPlayer();
    bool m_isPredictionReady;
    float m_inputTimer;

    public bool IsRunning { get { return m_running; } }

    void RegisterNetworkOverlay()
    {
        NetDebugOverlay.AddSlider("Client Latency (s)",() => simLatency,v => simLatency = v,0f, 0.5f);

        NetDebugOverlay.AddSlider("Client Jitter (s)",() => simJitter,v => simJitter = v,0f, 0.1f);

        NetDebugOverlay.AddSlider("Client Packet Loss",() => simDropChance,v => simDropChance = v,0f, 0.5f);
    }

    void UpdateNetworkOverlay()
    {
        if (!m_running || m_delivery == null)
            return;

        int unacked = 0;

        if (m_eventsChannel != null)
            unacked += m_eventsChannel.Unacked;

        if (m_inputChannel != null)
            unacked += m_inputChannel.Unacked;

        NetDebugOverlay.SetLine("Client RTT",(m_delivery.rtt * 1000f).ToString("F1") + " ms");

        NetDebugOverlay.SetLine("Client Observed Loss",(m_delivery.Loss * 100f).ToString("F1") + "%");

        NetDebugOverlay.SetLine("Client In Flight",m_delivery.InFlight.ToString());

        NetDebugOverlay.SetLine("Client Unacked",unacked.ToString());

        NetDebugOverlay.SetLine("Client Pending ACKs",m_delivery.PendingAcks.ToString());

        NetDebugOverlay.SetLine("Client Sim Queue",m_sim != null ? m_sim.Pending.ToString() : "0");
    }

    void InitializeSimulator()
    {
        if (m_sim != null || m_socket == null)
            return;

        m_sim = new NetSim(m_socket);

        m_sim.latency = simLatency;
        m_sim.jitter = simJitter;
        m_sim.dropChance = simDropChance;

        RegisterNetworkOverlay();
    }

    void InitializeReliability()
    {
        m_reliableTimer = 0f;

        m_delivery = new DeliveryNotificationManager();

        m_eventsChannel = new ReliableChannel(MsgType.Events);

        m_inputChannel = new ReliableChannel(MsgType.Input);

        m_replicationChannel = new ReliableChannel(MsgType.ReliableReplication);

        m_delivery.onDeliverySuccess += m_eventsChannel.HandleDeliverySuccess;

        m_delivery.onDeliveryFailure += m_eventsChannel.HandleDeliveryFailure;

        m_delivery.onDeliverySuccess += m_inputChannel.HandleDeliverySuccess;

        m_delivery.onDeliveryFailure += m_inputChannel.HandleDeliveryFailure;
    }

    void Start()
    {
        Application.runInBackground = true;
        ParseCommandLine();
        if (autoStart) StartNetwork();
    }

    public void StartNetwork()
    {
        if (m_running) return;
        InitializeReliability();
        m_joinConfirmed = false;
        m_playerList = "";
        m_running = true;
        m_pingTimer = 0f;
        m_lastHeardFromServer = Time.realtimeSinceStartup;

        m_PlayerNetId = 0;

        StartThread(ClientThread);
    }

    public void Disconnect()
    {
        if (!m_running) return;
        m_running = false;
        m_joinConfirmed = false;

        if (tcpChatClient != null)
        {
            tcpChatClient.DisconnectChat();
        }

        if (m_localPlayerCube != null)
        {
            Destroy(m_localPlayerCube.gameObject);

            m_localPlayerCube = null;
        }

        gameStarted = false;

        m_roomInfo = "";
        m_playerList = "";

        m_PlayerNetId = 0;

        if (m_socket != null) { try { m_socket.Close(); } catch { } m_socket = null; }
        ResetWorld();
        Thread[] threads;
        lock (m_threads) { threads = m_threads.ToArray(); m_threads.Clear(); }
        foreach (Thread t in threads) if (t != Thread.CurrentThread) t.Join(500);

        m_delivery = null;
        m_eventsChannel = null;
        m_inputChannel = null;
        m_replicationChannel = null;
        m_sim = null;
        m_joinRequested = false;
        m_reliableTimer = 0f;

        while (m_inbox.TryDequeue(out _))
        {
        }

        NetDebugOverlay.RemoveSlider("Client Latency (s)");
        NetDebugOverlay.RemoveSlider("Client Jitter (s)");
        NetDebugOverlay.RemoveSlider("Client Packet Loss");

        NetDebugOverlay.SetLine("Client RTT", null);
        NetDebugOverlay.SetLine("Client Observed Loss", null);
        NetDebugOverlay.SetLine("Client In Flight", null);
        NetDebugOverlay.SetLine("Client Unacked", null);
        NetDebugOverlay.SetLine("Client Pending ACKs", null);
        NetDebugOverlay.SetLine("Client Sim Queue", null);

        Log("[CLIENT] Stopped");
    }

    void Awake()
    {
        DontDestroyOnLoad(gameObject);
        ResetWorld();
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        Disconnect();
    }
    void ResetWorld()
    {
        foreach (KeyValuePair<int, GameObject> kv in m_linking.Objects)
            if (kv.Value != null) Destroy(kv.Value);

        m_linking = new LinkingContext();
        m_replication = new ReplicationManagerClient(m_linking, m_prefabs);
        m_replication.OnCreated = ApplyOwnership;
        m_localPlayerCube = null;
        m_sceneReady = false;
        m_sendPlayerDataTimer = 0f;
        m_predicted = new PredictedPlayer(); 
        m_isPredictionReady = false; 
        m_inputTimer = 0f;
    }
    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "GameScene")
            return;

        ResetWorld();
        m_sceneReady = true;
        m_readyTimer = 0.5f;

        if (m_showOverlayInGame)
        {
            NetDebugOverlay overlay = GetComponent<NetDebugOverlay>();
            if (overlay != null) overlay.visible = true;
        }

    }


    void ApplyOwnership(NetObject netObject)
    {
        
        bool mine = m_PlayerNetId != 0 && netObject.id == m_PlayerNetId;
        netObject.isMine = mine;

        CubeRotate cubeRotate = netObject.GetComponent<CubeRotate>();
        if (cubeRotate != null) cubeRotate.enabled = false; //Movement will come by calling Move function

        Rigidbody rb = netObject.GetComponent<Rigidbody>();
        if (rb != null) rb.isKinematic = true;

        if (mine) 
        {
            m_localPlayerCube = netObject.transform;
            ShotTell tell = netObject.GetComponent<ShotTell>();
            if (tell == null) tell = netObject.gameObject.AddComponent<ShotTell>();
            if (m_shotSound != null) tell.sound = m_shotSound;
            NetPlayer netPlayer = (NetPlayer)netObject;
            if (netPlayer != null) 
            {
                netPlayer.OnOwnState = OnOwnPlayerState;
            }

        }
    }
    void OnOwnPlayerState(Vector3 serverPosition, int lastInput)
    {
        m_predicted.Reconcile(serverPosition, lastInput);
        m_isPredictionReady = true;                         
    }

    void Update()
    {
        byte[] data;
        while (m_inbox.TryDequeue(out data)) { OnPacketReceived(data); }

        if (m_running)
        {
            InitializeSimulator();

            if (m_joinRequested)
            {
                m_joinRequested = false;

                SendString("JOIN:" + userName);
            }

            if (m_sim != null)
            {
                m_sim.latency = simLatency;
                m_sim.jitter = simJitter;
                m_sim.dropChance = simDropChance;

                try
                {
                    m_sim.Update();
                }
                catch (SocketException e)
                {
                    Log("[CLIENT] NetSim send failed: " + e.SocketErrorCode);
                }
                catch (ObjectDisposedException) { }
            }

            if (m_delivery != null)
            {
                m_delivery.ProcessTimedOutPackets();
            }

            m_reliableTimer += Time.unscaledDeltaTime;

            if (m_reliableTimer >= ReliableInterval)
            {
                m_reliableTimer = 0f;

                TickReliable();
            }

            if (m_localPlayerCube != null)
            {
                


                    if (m_sceneReady && m_replication != null)
                    {
                        
                        if (m_localPlayerCube != null && m_isPredictionReady) //owned player
                        {
                            m_inputTimer += Time.deltaTime;
                            if (m_inputTimer > 0.25f) m_inputTimer = 0f;
                            if (m_inputTimer >= Movement.tick) 
                            {
                                m_inputTimer -= Movement.tick; 
                                InputTick(); 
                            }
                            m_localPlayerCube.position = Vector3.MoveTowards( m_localPlayerCube.position, m_predicted.position, Movement.speed * Time.deltaTime ); //smoothing mvement
                    }

                        m_replication.clock.Update(Time.deltaTime); //other client's
                        foreach (KeyValuePair<int, GameObject> kv in m_linking.Objects)
                        {
                            if (kv.Value == null) continue;
                            NetPlayer player = kv.Value.GetComponent<NetPlayer>();
                            if (player == null || player.isMine || player.interpolation.Count == 0) continue;
                            player.transform.position = player.interpolation.At(m_replication.clock.ShownTick);
                        }
                    }
                
            }

            if (m_localPlayerCube != null)
            {
                UpdateShooting();
            }

            if (m_joinConfirmed && gameStarted && m_sceneReady && m_PlayerNetId == 0)
            {
                m_readyTimer += Time.unscaledDeltaTime;

                if (m_readyTimer >= 0.5f)
                {
                    m_readyTimer = 0f;

                    SendString("READY:");
                }
            }
            else
            {
                m_readyTimer = 0f;
            }

            // Keep telling the server we are still here
            m_pingTimer += Time.unscaledDeltaTime;

            if (m_pingTimer >= m_pingInterval)
            {
                m_pingTimer = 0f;
                if (!m_joinConfirmed)
                {
                    SendString("JOIN:" + userName);
                }
                else
                {
                    SendString("PING:");
                }
            }

            // Same trick the other way: if the server stops sending, it is gone
            if (Time.realtimeSinceStartup - m_lastHeardFromServer > m_serverTimeout)
            {
                Log("[CLIENT] Server not responding, disconnected");
                Disconnect();
                m_joinConfirmed = false;
            }
        }
        UpdateNetworkOverlay();
    }

    void InputTick()
    {
        Vector2 axes = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
        PlayerInput input = m_predicted.Predict(axes.x, axes.y);

        using MemoryStream stream = new MemoryStream();
        using BinaryWriter writer = new BinaryWriter(stream);

        input.Write(writer);
        m_inputChannel.Send(stream.ToArray());

        FlushReliableChannel(m_inputChannel);
    }
    
    void ClientThread()
    {
        m_socket = StartClient();                                                    // TODO 1
        if (m_socket == null) { WarnTodo(1, "StartClient() returned null"); return; }

        m_serverEndPoint = ServerEndPoint();                                         // TODO 2
        if (m_serverEndPoint == null) { WarnTodo(2, "ServerEndPoint() returned null"); return; }

        Log("[CLIENT] Ready, server is " + m_serverEndPoint);

        OnStarted();                                                                 // TODO 3
        ReceiveLoop();
    }

    void FlushReliableChannel(ReliableChannel channel)
    {
        if (channel == null)
            return;

        byte[] payload = channel.WritePacket();

        if (payload == null)
            return;

        int sequence = SendPacket(payload);

        if (sequence >= 0)
        {
            channel.OnSent(sequence);
        }
    }

    void TickReliable()
    {
        if (m_delivery == null)
            return;

        FlushReliableChannel(m_eventsChannel);

        FlushReliableChannel(m_inputChannel);

        if (m_delivery.PendingAcks > 0)
        {
            SendPacket(new byte[]
            {
            (byte)MsgType.AckOnly
            });
        }
    }

    public int SendPacket(byte[] payload)
    {
        if (m_socket == null || m_serverEndPoint == null || payload == null || m_delivery == null)
        {
            return -1;
        }

        InitializeSimulator();

        byte[] packet = ReliablePacket.Wrap(payload,m_delivery,out int sequence);

        NetDebugOverlay.CountSent(packet.Length);

        m_sim.Send(packet, m_serverEndPoint);

        return sequence;
    }

    public void SendString(string text)
    {
        SendPacket(Serializer.SerializeText(text));
    }
    
    void ReceiveLoop()
    {
        byte[] buffer = new byte[MaxPacketSize];

        while (m_running)
        {
            // Blank endpoint: ReceiveFrom fills it with the sender. Here it is always the server,
            // so you do not really need it, but the API asks for it anyway (slide 10).
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);

            int received;
            try { received = ReceiveRaw(m_socket, buffer, ref from); }                // TODO 5
            catch (SocketException e)
            {
                // Windows reports "nobody is listening there" as an error on receive, which is the
                // closest thing UDP has to "the server is down".
                if (e.SocketErrorCode == SocketError.ConnectionReset)
                {
                    Log("[CLIENT] No server on " + m_serverEndPoint + " (slide 34)");
                    return;
                }
                if (m_running) Log("[CLIENT] Receive failed: " + e.SocketErrorCode);
                return;
            }
            catch (ObjectDisposedException) { return; }

            if (received < 0) { WarnTodo(5, "ReceiveRaw() is not implemented yet"); return; }
            if (received == 0) continue;
            if (!from.Equals(m_serverEndPoint)) continue;

            byte[] payload = new byte[received];
            Array.Copy(buffer, payload, received);

            m_inbox.Enqueue(payload);
        }
    }

    void OnPacketReceived(byte[] data)
    {
        if (m_delivery == null || data == null)
            return;

        NetDebugOverlay.CountReceived(data.Length);

        if (!ReliablePacket.TryUnwrap(data,m_delivery,out byte[] payload))
        {
            return;
        }

        data = payload;

        m_lastHeardFromServer = Time.realtimeSinceStartup;

        MsgType type = Serializer.GetMessageType(data);

        if (type == MsgType.AckOnly)
            return;

        switch (type) 
        {
            case MsgType.Events:
                {
                    if (m_eventsChannel == null)
                        break;

                    using (MemoryStream stream = new MemoryStream(data))
                    using (BinaryReader eventsReader = new BinaryReader(stream))
                    {
                        eventsReader.ReadByte();

                        m_eventsChannel.ReadPacket(eventsReader, message =>
                        {
                            if (message == null || message.Length == 0)
                            {
                                return;
                            }

                            if (Serializer.GetMessageType(message) == MsgType.Text)
                            {
                                HandleTextMessage(message);
                            }
                        });
                    }

                    break;
                }

            case MsgType.Text:
                {
                    HandleTextMessage(data);
                    break;
                }

            case MsgType.Player:

                PlayerVarsDTO dto = Serializer.DeserializePlayerVars(data);
                break;

            case MsgType.ReliableReplication:
                {
                    if (!m_sceneReady || m_replication == null || m_replicationChannel == null)
                    {
                        break;
                    }

                    using (MemoryStream stream = new MemoryStream(data))

                    using (BinaryReader reliableReader = new BinaryReader(stream))
                    {
                        reliableReader.ReadByte();

                        m_replicationChannel.ReadPacket(reliableReader,message => m_replication.ReadReliableMessage(message));
                    }

                    break;
                }

            case MsgType.Replication:
                if (!m_sceneReady) break;
                BinaryReader reader = new BinaryReader(new MemoryStream(data));
                reader.ReadByte();
                m_replication.ReadPacket(reader);
                break;
            default:
                break;

        }

    }

    void HandleTextMessage(byte[] data)
    {
        string text = Serializer.DeserializeText(data);

        if (text.StartsWith("SESSION:"))
        {
            string token = text.Substring("SESSION:".Length);

            if (string.IsNullOrEmpty(token))
                return;

            m_joinConfirmed = true;

            if (tcpChatClient != null && !tcpChatClient.IsRunning)
            {
                tcpChatClient.ConnectChat(serverIp, userName, token);
            }

            return;
        }

        if (text.StartsWith("YOUR_ID:"))
        {
            int myId;

            if (int.TryParse(text.Substring("YOUR_ID:".Length),out myId))
            {
                m_PlayerNetId = myId;

                Log("[CLIENT] My player is network object " + m_PlayerNetId);

                foreach (KeyValuePair<int, GameObject>keyValuePair in m_linking.Objects)
                {
                    if (keyValuePair.Value == null)
                        continue;

                    NetObject existing = keyValuePair.Value.GetComponent<NetObject>();

                    if (existing != null)
                    {
                        ApplyOwnership(existing);
                    }
                }
            }

            return;
        }

        if (text.StartsWith("PONG:"))
        {
            return;
        }

        if (text == "START_THE_GAME")
        {
            if (!gameStarted)
            {
                gameStarted = true;

                Debug.Log("[CLIENT] Starting GameScene");

                SceneManager.LoadScene("GameScene");
            }

            return;
        }

        if (text.StartsWith("ROOM:"))
        {
            m_roomInfo = text.Substring("ROOM:".Length);
        }

        if (text.StartsWith("FULL:"))
        {
            m_joinError = text.Substring("FULL:".Length).Trim();

            Log("[CLIENT] Join rejected: " + m_joinError);

            m_joinConfirmed = false;

            Disconnect();

            return;
        }

        if (text.StartsWith("PLAYERS:"))
        {
            m_playerList = text.Substring("PLAYERS:".Length);

            return;
        }
    }

    void UpdateShooting()
    {
        Vector3 move = new Vector3(Input.GetAxisRaw("Horizontal"), 0f, Input.GetAxisRaw("Vertical"));
        if (move.sqrMagnitude > 0.01f) m_lastMoveDirection = move.normalized;

        bool clicked = Input.GetMouseButtonDown(0) && GUIUtility.hotControl == 0;
        bool key = Input.GetKeyDown(m_shootKey) && GUIUtility.keyboardControl == 0;
        if (!clicked && !key) return;

        if (m_eventsChannel == null) return;

        NetPlayer me = m_localPlayerCube.GetComponent<NetPlayer>();
        if (me != null)
        {
            if (!me.IsAlive) return;
            if (Time.time - m_lastLocalShot < me.fireCooldown) return;
        }
        m_lastLocalShot = Time.time;

        Vector3 aim = GetAimDirection();
        m_eventsChannel.Send(Serializer.SerializeShoot(aim));
        FlushReliableChannel(m_eventsChannel);

        ShotTell tell = m_localPlayerCube.GetComponent<ShotTell>();
        if (tell != null) tell.Fire(aim);
    }

    Vector3 GetAimDirection()
    {
        Camera cam = Camera.main;
        Vector3 origin = m_localPlayerCube.position;
        if (cam != null)
        {
            Ray ray = cam.ScreenPointToRay(Input.mousePosition);
            Plane plane = new Plane(Vector3.up, origin);
            float enter;
            if (plane.Raycast(ray, out enter))
            {
                Vector3 direction = ray.GetPoint(enter) - origin;
                direction.y = 0f;
                if (direction.sqrMagnitude > 0.01f) return direction.normalized;
            }
        }
        return m_lastMoveDirection;
    }

    //void SendLocalPlayerState()
    //{
    //    if (!m_joinConfirmed ||
    //    !gameStarted ||
    //    m_localPlayerCube == null)
    //        return;

    //    Vector3 position = m_localPlayerCube.position;
    //    Vector3 rotation = m_localPlayerCube.eulerAngles;

    //    PlayerVarsDTO dto = new PlayerVarsDTO
    //    {

    //        Posx = position.x,
    //        Posy = position.y,
    //        Posz = position.z,

    //        Rotx = rotation.x,
    //        Roty = rotation.y,
    //        Rotz = rotation.z
    //    };

    //    SendPacket(Serializer.Serialize(dto));
    //}

    void StartThread(ThreadStart work)
    {
        Thread t = new Thread(work);
        t.IsBackground = true;
        lock (m_threads) m_threads.Add(t);
        t.Start();
    }

    public void Log(string message)
    {
        Debug.Log(message);
        lock (m_log) { m_log.Add(message); if (m_log.Count > 100) m_log.RemoveAt(0); }
    }

    void WarnTodo(int number, string detail)
    {
        lock (m_warned) { if (!m_warned.Add(number)) return; }
        Log("[TODO " + number + "] not done yet: " + detail);
    }

    void ParseCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-ip" && i + 1 < args.Length) serverIp = args[++i];
            else if (args[i] == "-port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
            else if (args[i] == "-name" && i + 1 < args.Length) userName = args[++i];
            else if (args[i] == "-autostart") autoStart = true;
            else if (args[i] == "-noautostart") autoStart = false;
            else if (args[i] == "-latency" && i + 1 < args.Length) simLatency = ParseSimValue(args[++i], simLatency);
            else if (args[i] == "-jitter" && i + 1 < args.Length) simJitter = ParseSimValue(args[++i], simJitter);
            else if (args[i] == "-loss" && i + 1 < args.Length) simDropChance = ParseSimValue(args[++i], simDropChance);
            else if (args[i] == "-nosim") simLatency = simJitter = simDropChance = 0f;
        }
    }

    static float ParseSimValue(string text, float fallback)
    {
        float value;
        if (!float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
            return fallback;
        return Mathf.Max(0f, value);
    }

    void OnGUI()
    {
        if (gameStarted && SceneManager.GetActiveScene().name == "GameScene")
        {
            return;
        }

        GUILayout.BeginArea(new Rect(10, 10, Screen.width - 20, Screen.height - 20));

        GUILayout.Label("UDP CLIENT");

        GUILayout.Space(10);

        if (!m_running)
        {
            GUILayout.Label("Player Name:");

            userName = GUILayout.TextField(userName,GUILayout.Width(200));

            GUILayout.Space(5);

            GUILayout.Label("Server IP:");

            serverIp = GUILayout.TextField(serverIp,GUILayout.Width(200));

            GUILayout.Space(10);

            if (GUILayout.Button("Join Game", GUILayout.Width(150)))
            {
                m_joinError = "";

                IPAddress address;

                if (string.IsNullOrWhiteSpace(userName))
                {
                    Log("[CLIENT] Please enter your name.");
                }
                else if (!IPAddress.TryParse(serverIp, out address) ||
                         address.AddressFamily != AddressFamily.InterNetwork)
                {
                    Log("[CLIENT] Invalid server IP.");
                }
                else
                {
                    userName = userName.Trim();
                    m_joinConfirmed = false;

                    StartNetwork();
                }
            }
            if (!string.IsNullOrEmpty(m_joinError))
            {
                GUILayout.Space(10);
                GUILayout.Label("Join failed: " + m_joinError);
            }
        }
        else
        {
            if (m_joinConfirmed)
            {
                GUILayout.Label("WAITING ROOM");
                GUILayout.Label("Joined as: " + userName);
                GUILayout.Label("Players: " + (string.IsNullOrEmpty(m_roomInfo) ? "Loading..." : m_roomInfo));

                GUILayout.Space(10);
                GUILayout.Label("PLAYERS:");

                if (string.IsNullOrEmpty(m_playerList))
                {
                    GUILayout.Label("No players");
                }
                else
                {
                    string[] players = m_playerList.Split(',');

                    foreach (string player in players)
                    {
                        if (!string.IsNullOrWhiteSpace(player))
                        {
                            GUILayout.Label("- " + player.Trim());
                        }
                    }
                }
                GUILayout.Space(10);
            }
            else
            {
                GUILayout.Label("Waiting for server response...");
            }

            GUILayout.Space(10);

            if (GUILayout.Button("Disconnect", GUILayout.Width(150)))
            {
                SendString("LEAVE:");
                Disconnect();
                m_joinConfirmed = false;
            }
        }

        GUILayout.Space(10);

        lock (m_log)
        {
            for (int i = Mathf.Max(0, m_log.Count - 4);i < m_log.Count; i++)
            {
                GUILayout.Label(m_log[i]);
            }
        }

        GUILayout.EndArea();
    }


    Socket StartClient()
    {
        Socket socket = new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));

        return socket;   
    }

    EndPoint ServerEndPoint()
    {
        return new IPEndPoint(IPAddress.Parse(serverIp),port);   
    }

    void OnStarted()
    {
        m_joinRequested = true;
    }

    int SendRaw(Socket socket, byte[] data, EndPoint to)
    {
        return socket.SendTo(data, to);   
    }

    int ReceiveRaw(Socket socket, byte[] buffer, ref EndPoint from)
    {
        return socket.ReceiveFrom(buffer, ref from);   
    }
}
