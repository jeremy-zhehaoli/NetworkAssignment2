// =================================================================================================
//  Lab 2 - Sockets: UDP SERVER
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  THE EXERCISE
//    Same as the TCP one: the client sends its user name, the server answers with the server name.
//    What changes is the protocol, and that is what you are here to see (slides 7, 9 and 24):
//
//      - ONE socket. There is no Accept(), so the server never gets a second socket.
//      - The address travels with every message: ReceiveFrom() tells you who wrote, SendTo() says
//        where the answer goes.
//      - No framing needed: one datagram is one message (compare with the TCP file).
//      - Nothing tells you that a client is gone. There is no "Receive returns 0" here.
//
//  Scene: S_UDP_Server. The client is in S_UDP_Client.
//  The 4 TODOs are at the bottom. Unfinished ones print a [TODO n] warning instead of crashing.
//
// =================================================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

public class SocketsUDPServer : MonoBehaviour
{
    public int port = 9050;
    public string serverName = "MyServer";
    public bool autoStart = true;
    public int maxPlayers = 3;

    private bool startRequested = false;
    private bool gameStarted = false;

    // =============================================================================================
    //  GIVEN CODE - nothing to modify until the TODO area
    // =============================================================================================

    const int MaxPacketSize = 64 * 1024;

    struct Packet { public byte[] data; public EndPoint from; }

    Socket m_socket;                                                       // the only socket
    readonly HashSet<EndPoint> m_knownClients = new HashSet<EndPoint>();   // your client list
    readonly Dictionary<EndPoint, string> m_playerNames = new Dictionary<EndPoint, string>();
    readonly Dictionary<EndPoint, float> m_lastHeard = new Dictionary<EndPoint, float>();   // last time each client wrote
    readonly List<Thread> m_threads = new List<Thread>();
    readonly ConcurrentQueue<Packet> m_inbox = new ConcurrentQueue<Packet>();
    readonly List<string> m_log = new List<string>();
    readonly HashSet<int> m_warned = new HashSet<int>();
    volatile bool m_running;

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

        Thread[] threads;
        lock (m_threads) { threads = m_threads.ToArray(); m_threads.Clear(); }
        foreach (Thread t in threads) if (t != Thread.CurrentThread) t.Join(500);

        Log("[SERVER] Stopped");
    }

    void Awake()
    {
        DontDestroyOnLoad(gameObject);

        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        Disconnect();
    }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "GameScene")
            return;

        if (!m_running || !gameStarted)
            return;

        foreach (EndPoint client in m_knownClients.ToArray())
        {
            SpawnPlayer(client);

            SendGameStart(client);
        }
    }

    private void SpawnPlayer(EndPoint client)
    {
        if (m_playerCubes.TryGetValue(client, out GameObject existing)
            && existing != null)
            return;

        if (playerPrefab == null)
        {
            Debug.LogError("[SERVER] Player Prefab is missing!");
            return;
        }

        Vector3 spawnPosition = new Vector3(m_nextSpawnIndex * 2f,0.5f,0f);

        m_nextSpawnIndex++;

        GameObject cube = Instantiate(playerPrefab,spawnPosition,Quaternion.identity);

        cube.name = "Player_" + m_playerNames[client];

        CubeRotate rotateScript = cube.GetComponent<CubeRotate>();

        if (rotateScript != null)
        {
            rotateScript.enabled = false;
        }

        m_playerCubes[client] = cube;

        Debug.Log("[SERVER] Spawned player: " + client);
    }

    private void SendGameStart(EndPoint client)
    {
        if (!m_playerCubes.TryGetValue(client, out GameObject cube)
            || cube == null)
            return;

        Vector3 pos = cube.transform.position;

        string message = FormattableString.Invariant($"START_THE_GAME:{pos.x},{pos.y},{pos.z}");

        SendString(message, client);
    }

    void Update()
    {
        Packet packet;
        while (m_inbox.TryDequeue(out packet))
        {
            OnPacketReceived(packet.data, packet.from);
        }
        if (startRequested && !gameStarted && m_running && m_socket != null)
        {
            startRequested = false;
            gameStarted = true;

            Debug.Log("[SERVER] Starting GameScene");

            SceneManager.LoadScene("GameScene");
        }

        m_timeoutCheckTimer += Time.deltaTime;

        if (m_timeoutCheckTimer >= 0.5f)
        {
            m_timeoutCheckTimer = 0f;
            CheckTimeouts();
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

    // Sends one datagram. Note the difference with TCP: you must say WHERE every single time.
    public void SendPacket(byte[] payload, EndPoint to)
    {
        if (m_socket == null || to == null || payload == null) return;

        try
        {
            int sent = SendRaw(m_socket, payload, to);                               // TODO 2
            if (sent < 0) WarnTodo(2, "SendRaw() is not implemented yet");
        }
        catch (SocketException e) { Log("[SERVER] Send failed: " + e.SocketErrorCode); }
        catch (ObjectDisposedException) { }
    }

    public void SendString(string text, EndPoint to)
    {
        SendPacket(Serializer.SerializeText(text), to);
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
            try { received = ReceiveRaw(m_socket, buffer, ref from); }                // TODO 3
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
            else if (args[i] == "-autostart") autoStart = true;
            else if (args[i] == "-noautostart") autoStart = false;
        }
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

    // =============================================================================================
    //  TODO AREA - this is the only part you have to write
    // =============================================================================================

    // --------------------------------------------------------------------------------- TODO 1 ---
    //  Goal: leave the server socket ready to receive datagrams on 'port', and return it.
    //  Two steps this time. Compare with the TCP server and ask yourself which of its three steps
    //  does not exist here, and why (slides 7 and 9).
    //  Look it up: slide 9 (UDP sequence), slide 6 (who binds and why), Socket in the docs.
    //  Careful with the socket type and the protocol: UDP works with datagrams, not with streams.
    //  Console when it works:  [SERVER] Listening on 9050
    Socket StartServer()
    {
        Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        socket.Bind(new IPEndPoint(IPAddress.Any, port));

        return socket;   // replace with the socket you prepared
    }

    // --------------------------------------------------------------------------------- TODO 2 ---
    //  Goal: send 'data' through 'socket' to the address 'to', and return how many bytes went out.
    //  Look it up: Socket.SendTo in the docs.
    //  Notice what makes UDP different: the destination is a parameter of every send, because the
    //  socket does not remember anybody (slide 10).
    int SendRaw(Socket socket, byte[] data, EndPoint to)
    {
        return socket.SendTo(data, to);   // replace with the number of bytes sent
    }

    // --------------------------------------------------------------------------------- TODO 3 ---
    //  Goal: receive one datagram into 'buffer' and return its size.
    //  Look it up: Socket.ReceiveFrom in the docs.
    //  'from' arrives blank and must come out filled with the sender's address: that is why it is
    //  passed with 'ref'. Pass it along as it is, do not create a new one here.
    int ReceiveRaw(Socket socket, byte[] buffer, ref EndPoint from)
    {
        return socket.ReceiveFrom(buffer, ref from);   // replace with the number of bytes received
    }

    // --------------------------------------------------------------------------------- TODO 4 ---
    //  Goal: remember who wrote to you, and answer them.
    //    a) Add 'from' to m_knownClients. There is no Accept() in UDP, so this set of addresses IS
    //       your list of clients. In Lab 6 it becomes the ClientProxy list.
    //       HashSet.Add returns true the first time an address appears: that is how you detect a
    //       new player. Log it as "[SERVER] New client: " + from.
    //    b) Reply to 'from' with 'serverName', using SendString(text, endPoint).
    //  Console when it works:
    //      [SERVER] New client: 127.0.0.1:61xxx
    //      and the client prints  [CLIENT] Received: MyServer
    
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

    void OnPacketReceived(byte[] data, EndPoint from)
    {
        MsgType type = Serializer.GetMessageType(data);

        // Any packet from a known client means it is still there
        lock (m_knownClients)
        {
            if (m_knownClients.Contains(from))
                m_lastHeard[from] = Time.realtimeSinceStartup;
        }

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
                    }

                    return;
                }

                Log("[SERVER] Received: " + text + " from " + from);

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

                        roomFull = !alreadyJoined && m_playerNames.Count >= Mathf.Max(1, maxPlayers);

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
                        SendString("FULL:Room is full", from);
                        return;
                    }

                    if (isNewClient)
                    {
                        Log("[SERVER] New client: " + from);
                    }

                    Log("[SERVER] Player joined: " + playerName);

                    BroadcastPlayerList();

                    SendChatSession(from);
                }
                break;

            case MsgType.Player:
                {
                    if (!m_playerCubes.TryGetValue(from, out GameObject cube)
                        || cube == null)
                        break;

                    PlayerVarsDTO dto = Serializer.DeserializePlayerVars(data);

                    cube.transform.position = new Vector3(dto.Posx,dto.Posy,dto.Posz);
                    cube.transform.rotation = Quaternion.Euler(dto.Rotx,dto.Roty,dto.Rotz);

                    break;
                }

            default:

                break;
        }

        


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