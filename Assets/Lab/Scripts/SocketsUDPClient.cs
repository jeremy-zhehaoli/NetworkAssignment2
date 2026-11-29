// =================================================================================================
//  Lab 2 - Sockets: UDP CLIENT
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  THE EXERCISE
//    Same as the TCP one: you send your user name, the server answers with its name.
//    What changes (slides 7, 9 and 24):
//
//      - There is no Connect(). Your first message IS the handshake.
//      - You do not bind either: the first SendTo() makes the system pick a local port for you.
//      - You must write the server address on every message you send.
//
//  Scene: S_UDP_Client. The server is in S_UDP_Server. Start the server first.
//  The 5 TODOs are at the bottom. Unfinished ones print a [TODO n] warning instead of crashing.
//
// =================================================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using static UnityEngine.GraphicsBuffer;
using UnityEngine.SceneManagement;
using System.Globalization;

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

    // TCP chat integration
    [SerializeField] private SocketsTCPClient tcpChatClient;

    // Player spawning
    [SerializeField] private GameObject playerPrefab;

    private Transform m_localPlayerCube;

    private Vector3 m_spawnPosition;

    private float m_sendPlayerDataTimer;

    [SerializeField]
    private float m_secondsBetweenUpdate = 0.1f;

    //Ping / timeout
    [SerializeField] float m_pingInterval = 1f;     // send PING: every second
    [SerializeField] float m_serverTimeout = 5f;    // nothing from the server in this time: it is gone
    float m_pingTimer;
    float m_lastHeardFromServer;

    public bool IsRunning { get { return m_running; } }

    void Start()
    {
        Application.runInBackground = true;
        ParseCommandLine();
        if (autoStart) StartNetwork();
    }

    public void StartNetwork()
    {
        if (m_running) return;
        m_joinConfirmed = false;
        m_playerList = "";
        m_running = true;
        m_pingTimer = 0f;
        m_lastHeardFromServer = Time.realtimeSinceStartup;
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

        if (m_socket != null) { try { m_socket.Close(); } catch { } m_socket = null; }

        Thread[] threads;
        lock (m_threads) { threads = m_threads.ToArray(); m_threads.Clear(); }
        foreach (Thread t in threads) if (t != Thread.CurrentThread) t.Join(500);

        Log("[CLIENT] Stopped");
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

        if (!gameStarted || !m_joinConfirmed)
            return;

        SpawnLocalPlayer();
    }

    private void SpawnLocalPlayer()
    {
        if (m_localPlayerCube != null)
            return;

        if (playerPrefab == null)
        {
            Debug.LogError("[CLIENT] Player Prefab is missing");
            return;
        }

        GameObject cube = Instantiate(playerPrefab,m_spawnPosition,Quaternion.identity);

        cube.name = "LocalPlayer_" + userName;

        m_localPlayerCube = cube.transform;

        CubeRotate rotateScript = cube.GetComponent<CubeRotate>();

        if (rotateScript != null)
        {
            rotateScript.enabled = true;
        }

        Debug.Log("[CLIENT] Local player spawned");
    }

    void Update()
    {
        byte[] data;
        while (m_inbox.TryDequeue(out data)) { OnPacketReceived(data); }

        if (m_running)
        {

            m_sendPlayerDataTimer += Time.deltaTime;

            if (m_sendPlayerDataTimer >= m_secondsBetweenUpdate)
            {
                m_sendPlayerDataTimer = 0f;
                SendLocalPlayerState();
            }

            // Keep telling the server we are still here
            m_pingTimer += Time.deltaTime;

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

    public void SendPacket(byte[] payload)
    {
        if (m_socket == null || m_serverEndPoint == null || payload == null) return;

        try
        {
            int sent = SendRaw(m_socket, payload, m_serverEndPoint);                 // TODO 4
            if (sent < 0) WarnTodo(4, "SendRaw() is not implemented yet");
        }
        catch (SocketException e) { Log("[CLIENT] Send failed: " + e.SocketErrorCode); }
        catch (ObjectDisposedException) { }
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
        m_lastHeardFromServer = Time.realtimeSinceStartup;

        MsgType type = Serializer.GetMessageType(data);
        switch (type) 
        {
            case MsgType.Text:
                string text = Serializer.DeserializeText(data);

                if (text.StartsWith("SESSION:"))
                {
                    string token = text.Substring("SESSION:".Length);

                    if (string.IsNullOrEmpty(token))
                        return;

                    m_joinConfirmed = true;

                    if (tcpChatClient != null && !tcpChatClient.IsRunning)
                    {
                        tcpChatClient.ConnectChat(serverIp,userName,token);
                    }

                    return;
                }

                if (text.StartsWith("PONG:"))
                {
                    return;
                }

                if (text.StartsWith("START_THE_GAME:"))
                {
                    if (gameStarted)
                        return;

                    string[] values = text.Substring("START_THE_GAME:".Length).Split(',');

                    if (values.Length != 3)
                        return;

                    if (!float.TryParse(values[0], NumberStyles.Float,CultureInfo.InvariantCulture, out float x))
                        return;

                    if (!float.TryParse(values[1], NumberStyles.Float,CultureInfo.InvariantCulture, out float y))
                        return;

                    if (!float.TryParse(values[2], NumberStyles.Float,CultureInfo.InvariantCulture, out float z))
                        return;

                    m_spawnPosition = new Vector3(x, y, z);

                    m_joinConfirmed = true;
                    gameStarted = true;

                    Debug.Log("[CLIENT] Starting GameScene");

                    SceneManager.LoadScene("GameScene");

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
                    m_joinConfirmed = true;
                }
                
                break;
            case MsgType.Player:
                break;
            default:
                break;

        }

    }

    void SendLocalPlayerState()
    {
        if (!m_joinConfirmed ||
        !gameStarted ||
        m_localPlayerCube == null)
            return;

        Vector3 position = m_localPlayerCube.position;
        Vector3 rotation = m_localPlayerCube.eulerAngles;

        PlayerVarsDTO dto = new PlayerVarsDTO
        {
            id = 1,

            Posx = position.x,
            Posy = position.y,
            Posz = position.z,

            Rotx = rotation.x,
            Roty = rotation.y,
            Rotz = rotation.z
        };

        SendPacket(Serializer.Serialize(dto));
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
            if (args[i] == "-ip" && i + 1 < args.Length) serverIp = args[++i];
            else if (args[i] == "-port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
            else if (args[i] == "-name" && i + 1 < args.Length) userName = args[++i];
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

    // =============================================================================================
    //  TODO AREA - this is the only part you have to write
    // =============================================================================================

    // --------------------------------------------------------------------------------- TODO 1 ---
    //  Goal: create the client socket and return it.
    //  Shorter than you expect: no Connect(), and no Bind() either, because the first SendTo()
    //  makes the system choose a local port for you (slide 6).
    //  Careful with the socket type and the protocol: datagrams, not streams.
    Socket StartClient()
    {
        Socket socket = new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);

        return socket;   // replace with the socket you created
    }

    // --------------------------------------------------------------------------------- TODO 2 ---
    //  Goal: build and return the address of the server, using 'serverIp' and 'port'.
    //  This is the envelope you will write on every message you send (slide 10).
    //  Look it up: IPEndPoint and IPAddress in the docs. IPAddress.Parse turns "127.0.0.1" into an
    //  IPAddress. The return type is EndPoint, and IPEndPoint is an EndPoint.
    //  Console when it works:  [CLIENT] Ready, server is 127.0.0.1:9050
    EndPoint ServerEndPoint()
    {
        return new IPEndPoint(IPAddress.Parse(serverIp),port);   // replace with the server address
    }

    // --------------------------------------------------------------------------------- TODO 3 ---
    //  Goal: introduce yourself by sending 'userName' to the server.
    //  In TCP the connection was made by Connect(). Here there is no connection: this first
    //  message is the only thing that tells the server that you exist (slide 9).
    //  Use the helper that is already written: SendString(text).
    //  Console when it works: the server prints  [SERVER] Received: Player
    void OnStarted()
    {
        SendString("JOIN:" + userName);      // your code here
    }

    // --------------------------------------------------------------------------------- TODO 4 ---
    //  Goal: send 'data' through 'socket' to the address 'to', and return how many bytes went out.
    //  Look it up: Socket.SendTo in the docs.
    int SendRaw(Socket socket, byte[] data, EndPoint to)
    {
        return socket.SendTo(data, to);   // replace with the number of bytes sent
    }

    // --------------------------------------------------------------------------------- TODO 5 ---
    //  Goal: receive one datagram into 'buffer' and return its size.
    //  Look it up: Socket.ReceiveFrom in the docs. 'from' is passed with 'ref' because the method
    //  fills it with the address of the sender.
    //  Console when it works:  [CLIENT] Received: MyServer
    int ReceiveRaw(Socket socket, byte[] buffer, ref EndPoint from)
    {
        return socket.ReceiveFrom(buffer, ref from);   // replace with the number of bytes received
    }
}
