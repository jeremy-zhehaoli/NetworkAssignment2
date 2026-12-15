using Lab9;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Windows;

public class SocketsUDPServer : MonoBehaviour
{
    public int port = 9050;
    public string serverName = "MyServer";
    public bool autoStart = true;
    public int maxPlayers = 3;

    private bool startRequested = false;
    private bool gameStarted = false;

    const int MaxPacketSize = 64 * 1024;

    struct Packet { public byte[] data; public EndPoint from; }

    class ClientConnection
    {
        public readonly DeliveryNotificationManager delivery = new DeliveryNotificationManager();

        public readonly ReliableChannel events = new ReliableChannel(MsgType.Events);

        public readonly ReliableChannel input = new ReliableChannel(MsgType.Input);

        public readonly ReliableChannel replication = new ReliableChannel(MsgType.ReliableReplication);

        public readonly Queue<PlayerInput> inputs = new Queue<PlayerInput>();

        public bool sceneReady = false;

        public ClientConnection()
        {
            delivery.onDeliverySuccess += events.HandleDeliverySuccess;

            delivery.onDeliveryFailure += events.HandleDeliveryFailure;

            delivery.onDeliverySuccess += input.HandleDeliverySuccess;

            delivery.onDeliveryFailure += input.HandleDeliveryFailure;

            delivery.onDeliverySuccess += replication.HandleDeliverySuccess;

            delivery.onDeliveryFailure += replication.HandleDeliveryFailure;
        }
    }

    Socket m_socket;                                                       // the only socket
    NetSim m_sim;
    [SerializeField] float simLatency = 0.1f;
    [SerializeField] float simJitter = 0.03f;
    [SerializeField] float simDropChance = 0.1f;
    readonly HashSet<string> m_clientOverlayLines = new HashSet<string>();
    [SerializeField] bool m_showOverlayInGame = true;
    readonly HashSet<EndPoint> m_knownClients = new HashSet<EndPoint>();   // your client list
    readonly Dictionary<EndPoint, ClientConnection> m_connections = new Dictionary<EndPoint, ClientConnection>(); //reliable UDP
    float m_reliableTimer = 0f;
    const float ReliableInterval = 0.05f;
    readonly Dictionary<EndPoint, string> m_playerNames = new Dictionary<EndPoint, string>();
    readonly Dictionary<EndPoint, float> m_lastHeard = new Dictionary<EndPoint, float>();   // last time each client wrote
    readonly List<Thread> m_threads = new List<Thread>();
    readonly ConcurrentQueue<Packet> m_inbox = new ConcurrentQueue<Packet>();
    readonly List<string> m_log = new List<string>();
    readonly HashSet<int> m_warned = new HashSet<int>();
    volatile bool m_running;

    //WorldReplication
    const byte m_prefabType = 0;
    const byte m_bulletPrefabType = 1;
    [SerializeField] GameObject[] m_prefabs; //[0] has to be player
    [SerializeField] Vector3[] m_spawnPositions = { new Vector3(-2f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(0f, 1f, 2f), new Vector3(0f, 1f, -2f) };

    [SerializeField] float m_bulletSpeed = 15f;
    [SerializeField] float m_bulletSpawnDistance = 0.6f;
    [SerializeField] float m_bulletHeight = 0.25f;
    LinkingContext m_linking = new LinkingContext();
    ReplicationManagerServer m_replication;
    readonly Dictionary<EndPoint, int> m_clientNetId = new Dictionary<EndPoint, int>();   
    bool m_worldReady;

    public Transform m_cube;
    public Transform m_clientCube;
    private float m_sendPlayerDataTimer;
    [SerializeField] private float m_secondsBetweenUpdate = 0.1f;
    // Player spawning
    [SerializeField] private GameObject playerPrefab;

    private readonly Dictionary<EndPoint, GameObject>
        m_playerCubes = new Dictionary<EndPoint, GameObject>();

    private int m_nextSpawnIndex = 0;

    //Timeout
    [SerializeField] private float m_clientTimeout = 5f;   // nothing from a client in this time: remove it
    private float m_timeoutCheckTimer;

    public bool IsRunning { get { return m_running; } }
    public int ClientCount { get { lock (m_knownClients) return m_knownClients.Count; } }

    // TCP chat integration
    [SerializeField] private SocketsTCPServer tcpChatServer;
    private readonly Dictionary<EndPoint, string>
        m_chatSessions = new Dictionary<EndPoint, string>();

    //Input stuff
    ClientConnection m_inputConnection;   
    private void SendChatSession(EndPoint client)
    {
        if (!m_playerNames.ContainsKey(client))
            return;

        if (!m_chatSessions.TryGetValue(client, out string token))
        {
            token = Guid.NewGuid().ToString("N");

            m_chatSessions[client] = token;
        }

        SendString("SESSION:" + token, client);
    }

    public bool TryResolveChatSession(string token, out EndPoint client)
    {
        client = null;

        foreach (var entry in m_chatSessions)
        {
            if (entry.Value == token && m_knownClients.Contains(entry.Key))
            {
                client = entry.Key;
                return true;
            }
        }

        return false;
    }

    public bool TryGetChatPlayerName(EndPoint client, out string playerName)
    {
        return m_playerNames.TryGetValue(client, out playerName);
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

        m_running = true;

        StartThread(ServerThread);

        if (tcpChatServer != null)
        {
            tcpChatServer.StartChat(this);
        }
    }

    public void Disconnect()
    {
        if (!m_running) return;
        m_running = false;

        if (tcpChatServer != null)
        {
            tcpChatServer.Disconnect();
        }

        m_chatSessions.Clear();

        foreach (GameObject cube in m_playerCubes.Values)
        {
            if (cube != null)
                Destroy(cube);
        }

        m_playerCubes.Clear();

        m_nextSpawnIndex = 0;
        gameStarted = false;
        startRequested = false;

        // Closing the socket unblocks the thread waiting in ReceiveFrom() (slide 14).
        // No Shutdown() here: UDP has no connection to shut down.
        if (m_socket != null) { try { m_socket.Close(); } catch { } m_socket = null; }

        lock (m_knownClients)
        {
            m_knownClients.Clear();
            m_playerNames.Clear();
            m_lastHeard.Clear();
        }

        m_connections.Clear();

        m_sim = null;
        m_reliableTimer = 0f;

        Reset_();

        gameStarted = false;
        startRequested = false;

        Thread[] threads;
        lock (m_threads) { threads = m_threads.ToArray(); m_threads.Clear(); }
        foreach (Thread t in threads) if (t != Thread.CurrentThread) t.Join(500);

        while (m_inbox.TryDequeue(out _))
        {
        }

        NetDebugOverlay.RemoveSlider("Server Latency (s)");
        NetDebugOverlay.RemoveSlider("Server Jitter (s)");
        NetDebugOverlay.RemoveSlider("Server Packet Loss");

        NetDebugOverlay.SetLine("Server RTT", null);
        NetDebugOverlay.SetLine("Server Observed Loss", null);
        NetDebugOverlay.SetLine("Server In Flight", null);
        NetDebugOverlay.SetLine("Server Unacked", null);
        NetDebugOverlay.SetLine("Server Pending ACKs", null);
        NetDebugOverlay.SetLine("Server Sim Queue", null);

        foreach (string line in m_clientOverlayLines)
            NetDebugOverlay.SetLine(line, null);
        m_clientOverlayLines.Clear();

        Log("[SERVER] Stopped");
    }

    void Awake()
    {
        DontDestroyOnLoad(gameObject);

        Reset_();

        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        Disconnect();
    }
    private void Reset_()
    {
        foreach (KeyValuePair<int, GameObject> kv in m_linking.Objects)
            if (kv.Value != null) Destroy(kv.Value);

        m_linking = new LinkingContext();
        m_replication = new ReplicationManagerServer(m_linking);

        m_clientNetId.Clear();
        m_worldReady = false;
        m_sendPlayerDataTimer = 0f;
    }
    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "GameScene")
            return;

        Reset_();

        if (m_showOverlayInGame)
        {
            NetDebugOverlay overlay = GetComponent<NetDebugOverlay>();
            if (overlay != null) overlay.visible = true;
        }

        List<EndPoint> clients;
        lock (m_knownClients) { clients = new List<EndPoint>(m_playerNames.Keys); }

        for (int i = 0; i < clients.Count; i++)
        {
            GameObject player = SpawnPlayer(GetSpawnPosition(i));
            if (player == null) continue;

            NetPlayer netPlayer = player.GetComponent<NetPlayer>();
            if (netPlayer != null)
            {
                string playerName;
                lock (m_knownClients) { m_playerNames.TryGetValue(clients[i], out playerName); }
                netPlayer.playerName = playerName;
                netPlayer.slot = (byte)Mathf.Min(i, ScoreboardUI.MaxSlots - 1);
                netPlayer.respawnPosition = player.transform.position;
            }

            int netId = player.GetComponent<NetObject>().id;
            m_clientNetId[clients[i]] = netId;
        }

        m_worldReady = true;
        Debug.Log("[SERVER] GameScene ready, " + m_linking.Count + " network objects");
    }
    Vector3 GetSpawnPosition(int index)
    {
        return m_spawnPositions[index % m_spawnPositions.Length];
    }

    public GameObject SpawnOnServer(byte type, Vector3 position)
    {
        if (m_prefabs == null || type >= m_prefabs.Length || m_prefabs[type] == null)
        {
            Log("[SERVER] No prefab for type " + type);
            return null;
        }

        GameObject gameObject = Instantiate(m_prefabs[type], position, Quaternion.identity);

        NetObject netObject = gameObject.GetComponent<NetObject>();
        netObject.prefabType = type;
        netObject.id = m_linking.Register(gameObject);
        m_replication.MarkCreate(netObject.id);

        return gameObject;
    }
    GameObject SpawnPlayer(Vector3 position)
    {
        GameObject gameObject = SpawnOnServer(m_prefabType, position);

        CubeRotate rotate = gameObject.GetComponent<CubeRotate>();
        rotate.enabled = false;

        Rigidbody rb = gameObject.GetComponent<Rigidbody>();
        rb.isKinematic = true; 

        return gameObject;
    }

    public void DestroyOnServer(int id)
    {
        GameObject gameObject = m_linking.Find(id);
        m_linking.Unregister(id);
        m_replication.MarkDestroy(id);
        if (gameObject != null) 
        {
            Destroy(gameObject);
        }

    }

    void Update()
    {
        Packet packet;
        while (m_inbox.TryDequeue(out packet))
        {
            OnPacketReceived(packet.data, packet.from);
        }

        CleanupUnknownConnections();

        InitializeSimulator();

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
                Log("[SERVER] NetSim send failed: " + e.SocketErrorCode);
            }
            catch (ObjectDisposedException) { }
        }

        foreach (ClientConnection connection in m_connections.Values)
        {
            connection.delivery.ProcessTimedOutPackets();
        }

        if (m_running)
        {
            m_reliableTimer += Time.unscaledDeltaTime;

            if (m_reliableTimer >= ReliableInterval)
            {
                m_reliableTimer = 0f;

                TickReliable();
            }
        }

        if (startRequested && !gameStarted && m_running && m_socket != null)
        {
            startRequested = false;
            gameStarted = true;

            BroadcastReliable("START_THE_GAME");

            Debug.Log("[SERVER] Starting GameScene");

            SceneManager.LoadScene("GameScene");
        }
        if (m_worldReady)
        {
            m_sendPlayerDataTimer += Time.deltaTime;
            if (m_sendPlayerDataTimer > 0.25f) m_sendPlayerDataTimer = 0f; //0.25 is like 250ms maximum to catch up
            if (m_sendPlayerDataTimer >= Movement.tick)
            {
                m_sendPlayerDataTimer -= Movement.tick;
                Tick();
            }
        }


        m_timeoutCheckTimer += Time.unscaledDeltaTime;

        if (m_timeoutCheckTimer >= 0.5f)
        {
            m_timeoutCheckTimer = 0f;
            CheckTimeouts();
        }
        UpdateNetworkOverlay();
    }
    void ApplyInputs()
    {
        foreach (var connection_ in m_connections)
        {
            if (!m_clientNetId.TryGetValue(connection_.Key, out int netId)) continue;
            GameObject go = m_linking.Find(netId);
            NetPlayer player = null;
            if (go != null) 
            {
                player = go.GetComponent<NetPlayer>();
            }
            if (player == null) continue;

            Queue<PlayerInput> queue = connection_.Value.inputs;
            while (queue.Count > 0)                      
            {
                PlayerInput input = queue.Dequeue();
                go.transform.position = Movement.Move(go.transform.position, input);
                player.lastInput = input.number;
            }
        }
    }
    void Tick()
    {
        List<byte[]> reliableMessages = m_replication.WriteReliableMessages();

        ApplyInputs();

        foreach (var entry in m_connections)
        {
            ClientConnection connection = entry.Value;

            if (!connection.sceneReady)
                continue;

            foreach (byte[] message in reliableMessages)
            {
                connection.replication.Send(message);
            }
        }

        foreach (KeyValuePair<int, GameObject> keyValuePair in m_linking.Objects)
        {

            m_replication.MarkUpdate(keyValuePair.Key);
        }

        byte[] packet = m_replication.WritePacket();

        if (packet == null)
            return;

        foreach (var entry in m_connections)
        {
            if (entry.Value.sceneReady)
            {
                SendPacket(packet, entry.Key);
            }
        }
    }
    void ServerThread()
    {
        try { m_socket = StartServer(); }                                            // TODO 1
        catch (SocketException e)
        {
            Log("[SERVER] Could not start: " + e.SocketErrorCode +
                (e.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? " (port " + port + " is still used by another instance, slide 34)" : ""));
            return;
        }

        if (m_socket == null) { WarnTodo(1, "StartServer() returned null"); return; }
        Log("[SERVER] Listening on " + port);

        ReceiveLoop();
    }

    void RegisterNetworkOverlay()
    {
        NetDebugOverlay.AddSlider("Server Latency (s)",() => simLatency,v => simLatency = v,0f, 0.5f);

        NetDebugOverlay.AddSlider("Server Jitter (s)",() => simJitter,v => simJitter = v,0f, 0.1f);

        NetDebugOverlay.AddSlider("Server Packet Loss",() => simDropChance,v => simDropChance = v,0f, 0.5f);
    }

    void UpdateNetworkOverlay()
    {
        if (!m_running)
            return;

        int inFlight = 0;
        int unacked = 0;
        int pendingAcks = 0;

        int delivered = 0;
        int dropped = 0;

        float totalRtt = 0f;
        int connections = 0;
        HashSet<string> clientLines = new HashSet<string>();

        foreach (var entry in m_connections)
        {
            ClientConnection connection = entry.Value;

            if (!m_knownClients.Contains(entry.Key))
                continue;

            string clientName;
            if (!m_playerNames.TryGetValue(entry.Key, out clientName)) clientName = entry.Key.ToString();
            string lineKey = "Client " + clientName + " (" + entry.Key + ")";
            NetDebugOverlay.SetLine(lineKey, "RTT " + (connection.delivery.rtt * 1000f).ToString("F1") + " ms, loss " +
                                             (connection.delivery.Loss * 100f).ToString("F1") + "%");
            clientLines.Add(lineKey);

            inFlight += connection.delivery.InFlight;

            pendingAcks += connection.delivery.PendingAcks;

            delivered += connection.delivery.delivered;

            dropped += connection.delivery.dropped;

            unacked += connection.events.Unacked;

            unacked += connection.input.Unacked;

            unacked += connection.replication.Unacked;

            totalRtt += connection.delivery.rtt;

            connections++;
        }

        foreach (string line in m_clientOverlayLines)
            if (!clientLines.Contains(line)) NetDebugOverlay.SetLine(line, null);
        m_clientOverlayLines.Clear();
        m_clientOverlayLines.UnionWith(clientLines);

        float averageRtt = connections > 0 ? totalRtt / connections : 0f;

        float loss = delivered + dropped > 0 ? dropped / (float)(delivered + dropped) : 0f;

        NetDebugOverlay.SetLine("Server RTT",(averageRtt * 1000f).ToString("F1") + " ms");

        NetDebugOverlay.SetLine("Server Observed Loss",(loss * 100f).ToString("F1") + "%");

        NetDebugOverlay.SetLine("Server In Flight",inFlight.ToString());

        NetDebugOverlay.SetLine("Server Unacked",unacked.ToString());

        NetDebugOverlay.SetLine("Server Pending ACKs",pendingAcks.ToString());

        NetDebugOverlay.SetLine("Server Sim Queue",m_sim != null ? m_sim.Pending.ToString() : "0");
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

    void CleanupUnknownConnections()
    {
        List<EndPoint> unknownClients = new List<EndPoint>();

        foreach (var entry in m_connections)
        {
            if (!m_knownClients.Contains(entry.Key))
            {
                unknownClients.Add(entry.Key);
            }
        }

        foreach (EndPoint client in unknownClients)
        {
            m_connections.Remove(client);
        }
    }

    ClientConnection GetOrCreateConnection(EndPoint client)
    {
        if (!m_connections.TryGetValue(client, out ClientConnection connection))
        {
            connection = new ClientConnection();
            m_connections.Add(client, connection);
        }

        return connection;
    }

    void FlushReliableChannel(ReliableChannel channel, EndPoint to)
    {
        if (channel == null)
            return;

        byte[] payload = channel.WritePacket();

        if (payload == null)
            return;

        int sequence = SendPacket(payload, to);

        if (sequence >= 0)
        {
            channel.OnSent(sequence);
        }
    }

    void TickReliable()
    {
        foreach (var entry in m_connections)
        {
            EndPoint target = entry.Key;

            ClientConnection connection = entry.Value;

            FlushReliableChannel(connection.events, target);

            FlushReliableChannel(connection.input, target);

            if (connection.sceneReady)
            {
                FlushReliableChannel(connection.replication, target);
            }

            if (connection.delivery.PendingAcks > 0)
            {
                SendPacket(new byte[]
                {
                (byte)MsgType.AckOnly
                }, target);
            }
        }
    }

    // Sends one datagram. Note the difference with TCP: you must say WHERE every single time.
    public int SendPacket(byte[] payload, EndPoint to)
    {
        if (m_socket == null || to == null || payload == null)
            return -1;

        InitializeSimulator();

        ClientConnection connection = GetOrCreateConnection(to);

        byte[] packet = ReliablePacket.Wrap(payload,connection.delivery,out int sequence);

        NetDebugOverlay.CountSent(packet.Length);

        m_sim.Send(packet, to);

        return sequence;
    }

    public void SendString(string text, EndPoint to)
    {
        SendPacket(Serializer.SerializeText(text), to);
    }

    void SendReliableString(string text, EndPoint to)
    {
        if (!m_connections.TryGetValue(to, out ClientConnection connection))
        {
            return;
        }

        byte[] message = Serializer.SerializeText(text);

        connection.events.Send(message);
    }

    void ReceiveLoop()
    {
        byte[] buffer = new byte[MaxPacketSize];

        while (m_running)
        {
            // A blank endpoint: ReceiveFrom OVERWRITES it with the address of whoever sent the
            // datagram. That is how a UDP server learns where to reply (slides 9 and 10).
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);

            int received;
            try { received = ReceiveRaw(m_socket, buffer, ref from); }                
            catch (SocketException e)
            {
                // Windows reports "a previous SendTo reached a closed port" as an error on receive.
                // Not our problem: keep serving.
                if (e.SocketErrorCode == SocketError.ConnectionReset) continue;
                if (m_running) Log("[SERVER] Receive failed: " + e.SocketErrorCode);
                return;
            }
            catch (ObjectDisposedException) { return; }

            if (received < 0) { WarnTodo(3, "ReceiveRaw() is not implemented yet"); return; }
            if (received == 0) continue;

            byte[] payload = new byte[received];
            Array.Copy(buffer, payload, received);

            m_inbox.Enqueue(new Packet { data = payload, from = from });
        }
    }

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
            if (args[i] == "-port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
            else if (args[i] == "-name" && i + 1 < args.Length) serverName = args[++i];
            else if (args[i] == "-latency" && i + 1 < args.Length) simLatency = ParseSimValue(args[++i], simLatency);
            else if (args[i] == "-jitter" && i + 1 < args.Length) simJitter = ParseSimValue(args[++i], simJitter);
            else if (args[i] == "-loss" && i + 1 < args.Length) simDropChance = ParseSimValue(args[++i], simDropChance);
            else if (args[i] == "-nosim") simLatency = simJitter = simDropChance = 0f;
            else if (args[i] == "-autostart") autoStart = true;
            else if (args[i] == "-noautostart") autoStart = false;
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

        GUILayout.Label("UDP SERVER   port " + port);

        GUILayout.Space(10);

        if (!m_running)
        {
            if (GUILayout.Button("Create Game", GUILayout.Width(150)))
            {
                StartNetwork();
            }
        }
        else
        {
            GUILayout.Label("WAITING ROOM");
            GUILayout.Label("Waiting for players...");
            GUILayout.Label("Clients joined: " + ClientCount);

            GUILayout.Space(10);

            if (m_running && !gameStarted && GUILayout.Button("START GAME", GUILayout.Width(170), GUILayout.Height(40)))
            {
                startRequested = true;
            }

            GUILayout.Space(10);

            if (GUILayout.Button("Stop Server", GUILayout.Width(150)))
            {
                Disconnect();
            }
        }
              
        GUILayout.Space(10);

        lock (m_log)
        {
            for (int i = Mathf.Max(0, m_log.Count - 5); i < m_log.Count; i++)
            {
                GUILayout.Label(m_log[i]);
            }
        }

        GUILayout.EndArea();
    }

    Socket StartServer()
    {
        Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        socket.Bind(new IPEndPoint(IPAddress.Any, port));

        return socket;   
    }

    int SendRaw(Socket socket, byte[] data, EndPoint to)
    {
        return socket.SendTo(data, to); 
    }


    int ReceiveRaw(Socket socket, byte[] buffer, ref EndPoint from)
    {
        return socket.ReceiveFrom(buffer, ref from);  
    }


    
    void Broadcast(string message)
    {
        EndPoint[] targets;

        lock (m_knownClients)
        {
            targets = new List<EndPoint>(m_knownClients).ToArray();
        }

        foreach (EndPoint target in targets)
        {
            SendString(message, target);
        }
    }

    void BroadcastReliable(string message)
    {
        EndPoint[] targets;

        lock (m_knownClients)
        {
            targets = new List<EndPoint>(m_knownClients).ToArray();
        }

        foreach (EndPoint target in targets)
        {
            SendReliableString(message, target);
        }
    }

    void BroadcastPacket(byte[] packet)
    {
        EndPoint[] targets;

        lock (m_knownClients)
        {
            targets = new List<EndPoint>(m_knownClients).ToArray();
        }
        foreach (EndPoint target in targets)
        {
            SendPacket(packet, target);
        }
    }

    void SendLobbyState(EndPoint to)
    {
        string[] names;
        int currentPlayers;

        lock (m_knownClients)
        {
            names = new List<string>(m_playerNames.Values).ToArray();

            currentPlayers = m_playerNames.Count;
        }

        string playersMessage = "PLAYERS:" + string.Join(",", names);

        string roomMessage = "ROOM:" + currentPlayers + "/" + Mathf.Max(1, maxPlayers);

        SendString(playersMessage, to);

        SendString(roomMessage, to);
    }

    void BroadcastPlayerList()
    {
        string[] names;

        lock (m_knownClients)
        {
            names = new List<string>(m_playerNames.Values).ToArray();
        }

        string message ="PLAYERS:" + string.Join(",", names);

        Broadcast(message);

        BroadcastRoomInfo();
    }

    void BroadcastRoomInfo()
    {
        int currentPlayers;

        lock (m_knownClients)
        {
            currentPlayers = m_playerNames.Count;
        }

        string message = "ROOM:" + currentPlayers + "/" + Mathf.Max(1, maxPlayers);

        Broadcast(message);
    }

    void BroadcastMessage(string player, string message) 
    {
        string text = "CHAT:" + player + ": " + message;
        EndPoint[] targets;

        lock(m_knownClients)
        {
            targets = m_knownClients.ToArray();

        }
        foreach (EndPoint target in targets)
        {
            SendString(text, target);
        }

    }

    private void HandleInput(byte[] msg)
    {

        MemoryStream stream = new MemoryStream(msg);
        BinaryReader reader = new BinaryReader(stream);
        PlayerInput input = PlayerInput.Read(reader);

        m_inputConnection.inputs.Enqueue(input);
    }

    void OnPacketReceived(byte[] data, EndPoint from)
    {
        if (data == null)
            return;

        NetDebugOverlay.CountReceived(data.Length);

        ClientConnection connection = GetOrCreateConnection(from);

        if (!ReliablePacket.TryUnwrap(data,connection.delivery,out byte[] payload))
        {
            return;
        }

        data = payload;

        MsgType type = Serializer.GetMessageType(data);

        // Any packet from a known client means it is still there
        lock (m_knownClients)
        {
            if (m_knownClients.Contains(from))
                m_lastHeard[from] = Time.realtimeSinceStartup;
        }
        
        if (type == MsgType.AckOnly)
            return;

        switch (type)
        {
            case MsgType.Text:
                string text = Serializer.DeserializeText(data);

                if (text.StartsWith("PING:"))
                {
                    if (m_knownClients.Contains(from))
                    {
                        SendString("PONG:", from);

                        SendChatSession(from);

                        if (gameStarted)
                        {
                            SendString("START_THE_GAME", from);
                        }
                        else
                        {
                            SendLobbyState(from);
                        }
                    }

                    return;
                }

                Log("[SERVER] Received: " + text + " from " + from);
                if (text.StartsWith("READY:"))
                {
                    if (!m_worldReady)
                        return;

                    if (!m_knownClients.Contains(from))
                        return;

                    int readyId;

                    if (!m_clientNetId.TryGetValue(from, out readyId))
                        return;

                    ClientConnection readyConnection = GetOrCreateConnection(from);

                    if (!readyConnection.sceneReady)
                    {
                        List<byte[]> snapshot = m_replication.WriteFullSnapshot();

                        foreach (byte[] message in snapshot)
                        {
                            readyConnection.replication.Send(message);
                        }

                        readyConnection.sceneReady = true;
                    }

                    SendString("YOUR_ID:" + readyId, from);

                    return;
                }

                if (text.StartsWith("LEAVE:"))
                {
                    RemoveClient(from, "left");
                    return;
                }

                if (text.StartsWith("JOIN:"))
                {
                    string playerName = text.Substring("JOIN:".Length).Trim();

                    if (string.IsNullOrEmpty(playerName))
                        return;

                    bool roomFull;
                    bool isNewClient = false;

                    lock (m_knownClients)
                    {
                        bool alreadyJoined = m_playerNames.ContainsKey(from);

                        roomFull = !alreadyJoined && (gameStarted || m_playerNames.Count >= Mathf.Max(1, maxPlayers));

                        if (!roomFull)
                        {
                            isNewClient = m_knownClients.Add(from);
                            m_playerNames[from] = playerName;
                            m_lastHeard[from] = Time.realtimeSinceStartup;
                        }
                    }
                    if (roomFull)
                    {
                        Log("[SERVER] Room is full. Rejected: " + playerName);
                        SendString(gameStarted ? "FULL: Game already started" : "FULL: Room is full",from);
                        return;
                    }

                    if (isNewClient)
                    {
                        GetOrCreateConnection(from);

                        Log("[SERVER] New client: " + from);
                    }

                    Log("[SERVER] Player joined: " + playerName);

                    SendChatSession(from);

                    BroadcastPlayerList();

                    if (gameStarted)
                    {
                        SendString("START_THE_GAME", from);
                    }
                }

                else if (text.StartsWith("CHAT:"))
                {
                    string message = text.Substring("CHAT:".Length).Trim();

                    string playerName = "ERRORNoNameFound";

                    if (m_playerNames.TryGetValue(from, out string name))
                    {
                        playerName = name;
                    }
                    BroadcastMessage(playerName, message);


                    SendChatSession(from);
                }
                break;

            //case MsgType.Player:
            //{
    
            //    int netId;
            //    if (!m_clientNetId.TryGetValue(from, out netId)) 
            //    break;

            //    GameObject player = m_linking.Find(netId);
            //    if (player == null) break;

            //    PlayerVarsDTO dto = Serializer.DeserializePlayerVars(data);
            //    Vector3 newPosition = new Vector3(dto.Posx, dto.Posy, dto.Posz);

            //    NetPlayer netPlayer = player.GetComponent<NetPlayer>();
            //    if (netPlayer != null && !netPlayer.AcceptClientPosition(newPosition)) break;

            //    player.transform.SetPositionAndRotation
            //        (
            //        newPosition,
            //        Quaternion.Euler(dto.Rotx, dto.Roty, dto.Rotz)
            //        );

            //    break;
            //}
            case MsgType.Input:
                {
                    if (!m_worldReady || !m_knownClients.Contains(from))
                        break;

                    MemoryStream stream = new MemoryStream(data);
                    BinaryReader reader = new BinaryReader(stream);

                    reader.ReadByte();                          

                    m_inputConnection = connection;             
                    connection.input.ReadPacket(reader, HandleInput);
                    m_inputConnection = null;

                    break;
                }

            case MsgType.Events:
                {
                    if (!m_knownClients.Contains(from))
                        break;

                    using (MemoryStream stream = new MemoryStream(data))
                    using (BinaryReader reader = new BinaryReader(stream))
                    {
                        reader.ReadByte();

                        connection.events.ReadPacket(reader,message => HandleReliableEvent(message, from));
                    }

                    break;
                }

            default:

                break;
        }
        }

    void HandleReliableEvent(byte[] data, EndPoint from)
    {
        if (data == null || data.Length == 0)
            return;

        if (!m_knownClients.Contains(from))
            return;

        MsgType type = Serializer.GetMessageType(data);

        switch (type)
        {
            case MsgType.Shoot:

                if (data.Length != 9)
                    return;

                HandleShoot(from,Serializer.DeserializeShoot(data));
                break;

            default:
                break;
        }
    }

    void HandleShoot(EndPoint from, Vector3 direction)
    {
        if (!m_worldReady) return;

        int netId;
        if (!m_clientNetId.TryGetValue(from, out netId)) return;

        GameObject playerGo = m_linking.Find(netId);
        if (playerGo == null) return;
        NetPlayer shooter = playerGo.GetComponent<NetPlayer>();
        if (shooter == null || !shooter.CanShoot()) return;

        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) direction = playerGo.transform.forward;
        direction.Normalize();

        Vector3 position = playerGo.transform.position + direction * m_bulletSpawnDistance + Vector3.up * m_bulletHeight;

        GameObject bulletGo = SpawnOnServer(m_bulletPrefabType, position);
        if (bulletGo == null) return;

        bulletGo.transform.rotation = Quaternion.LookRotation(direction);
        NetBullet bullet = bulletGo.GetComponent<NetBullet>();
        bullet.server = this;
        bullet.ownerId = netId;
        bullet.direction = direction;
        bullet.speed = m_bulletSpeed;
    }

    public void OnBulletHit(NetBullet bullet, NetPlayer victim)
    {
        int ownerId = bullet.ownerId;
        int damage = 25;
        Bullet bulletLogic = bullet.GetComponent<Bullet>();
        if (bulletLogic != null) damage = bulletLogic.damage;

        DestroyOnServer(bullet.id);

        if (victim == null) return;

        bool killed = victim.TakeDamage(damage);
        if (!killed) return;

        GameObject killerGo = m_linking.Find(ownerId);
        NetPlayer killer = killerGo != null ? killerGo.GetComponent<NetPlayer>() : null;
        if (killer != null) killer.kills++;

        victim.Respawn(GetRespawnPosition(victim));

        string killerName = killer != null ? killer.playerName : "Someone";
        Log("[SERVER] " + killerName + " killed " + victim.playerName);
        BroadcastMessage("SERVER", killerName + " killed " + victim.playerName);
    }

    Vector3 GetRespawnPosition(NetPlayer victim)
    {
        Vector3 best = GetSpawnPosition(0);
        float bestDistance = -1f;
        foreach (Vector3 spawn in m_spawnPositions)
        {
            float closest = float.MaxValue;
            foreach (KeyValuePair<int, GameObject> kv in m_linking.Objects)
            {
                if (kv.Value == null || kv.Value == victim.gameObject) continue;
                if (kv.Value.GetComponent<NetPlayer>() == null) continue;
                closest = Mathf.Min(closest, (kv.Value.transform.position - spawn).sqrMagnitude);
            }
            if (closest > bestDistance) { bestDistance = closest; best = spawn; }
        }
        return best;
    }

    // Removes every client we have not heard from in m_clientTimeout seconds
    // (closed window or crash: no LEAVE arrives)
    void CheckTimeouts()
    {
        float now = Time.realtimeSinceStartup;
        List<EndPoint> expired = new List<EndPoint>();

        lock (m_knownClients)
        {
            foreach (KeyValuePair<EndPoint, float> entry in m_lastHeard)
            {
                if (now - entry.Value > m_clientTimeout)
                    expired.Add(entry.Key);
            }
        }

        foreach (EndPoint client in expired)
        {
            RemoveClient(client, "timed out");
        }
    }

    void RemoveClient(EndPoint client, string reason)
    {
        string playerName;
        bool removed;

        lock (m_knownClients)
        {
            removed = m_knownClients.Remove(client);
            m_playerNames.TryGetValue(client, out playerName);
            m_playerNames.Remove(client);
            m_lastHeard.Remove(client);
        }

        if (!removed)
            return;

        m_connections.Remove(client);

        int netId;
        if (m_clientNetId.TryGetValue(client, out netId))
        {
            DestroyOnServer(netId);
            m_clientNetId.Remove(client);
        }
        if (tcpChatServer != null)
        {
            tcpChatServer.DisconnectPlayer(client);
        }

        m_chatSessions.Remove(client);

        if (m_playerCubes.TryGetValue(client, out GameObject cube))
        {
            if (cube != null)
            {
                Destroy(cube);
            }

            m_playerCubes.Remove(client);
        }

        Log("[SERVER] Player " + reason + ": " + playerName + " (" + client + ")");

        BroadcastPlayerList();
    }
    

}