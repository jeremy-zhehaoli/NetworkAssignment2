using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

public class SocketsTCPServer : MonoBehaviour
{
    public int port = 9050;
    public string serverName = "MyServer";

    private SocketsUDPServer m_udpServer;

    const int MaxPacketSize = 64 * 1024;

    struct Packet { public byte[] data; public Socket from; }

    Socket m_listener;                                        // only accepts connections
    readonly List<Socket> m_clients = new List<Socket>();     // one socket per connected client

    readonly Dictionary<Socket, EndPoint> m_chatClients = new Dictionary<Socket, EndPoint>();

    readonly List<Thread> m_threads = new List<Thread>();
    readonly ConcurrentQueue<Packet> m_inbox = new ConcurrentQueue<Packet>();
    readonly List<string> m_log = new List<string>();
    string messageInput = "";
    readonly List<string> m_chatHistory = new List<string>();
    Vector2 m_chatScroll;
    private bool m_chatOpen = false;
    private bool m_focusChatInput = false;
    readonly HashSet<int> m_warned = new HashSet<int>();
    volatile bool m_running;
    public bool IsRunning { get { return m_running; } }
        
    public void StartNetwork()
    {
        if (m_running) return;
        m_running = true;
        StartThread(ServerThread);
    }

    public void StartChat(SocketsUDPServer udpServer)
    {
        if (m_running)
            return;

        m_udpServer = udpServer;
        serverName = udpServer.serverName;

        StartNetwork();
    }

    // Closing the sockets is what unblocks the threads waiting in Accept() or Receive() 
    public void Disconnect()
    {
        if (!m_running) return;
        m_running = false;

        Socket[] clients;
        lock (m_clients) { clients = m_clients.ToArray(); m_clients.Clear(); }
        foreach (Socket c in clients) CloseSocket(c);

        CloseSocket(m_listener); m_listener = null;

        Thread[] threads;
        lock (m_threads) { threads = m_threads.ToArray(); m_threads.Clear(); }
        foreach (Thread t in threads) if (t != Thread.CurrentThread) t.Join(500);

        m_chatClients.Clear();

        while (m_inbox.TryDequeue(out _))
        {
        }

        m_chatHistory.Clear();
        messageInput = "";

        Log("[SERVER] Stopped");
    }

    void OnDestroy() { Disconnect(); }

    // Main thread: the only safe place to touch the Unity API.
    void Update()
    {
        Packet packet;

        while (m_inbox.TryDequeue(out packet))
        {
            if (packet.data == null)
            {
                m_chatClients.Remove(packet.from);
            }
            else
            {
                OnPacketReceived(packet.data, packet.from);
            }
        }
    }

    void ServerThread()
    {
        try { m_listener = StartServer(); }                                         
        catch (SocketException e)
        {
            Log("[SERVER] Could not start: " + e.SocketErrorCode +
                (e.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? " (port " + port + " is still used by another instance, slide 34)" : ""));
            return;
        }

        if (m_listener == null) { WarnTodo(1, "StartServer() returned null"); return; }
        Log("[SERVER] Listening on " + port);

        while (m_running)
        {
            Socket client;
            try { client = AcceptClient(); }                                        
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }

            if (client == null) { WarnTodo(2, "AcceptClient() returned null"); return; }

            lock (m_clients) m_clients.Add(client);
            Log("[SERVER] Client connected: " + client.RemoteEndPoint);

            Socket captured = client;
            StartThread(delegate { ClientThread(captured); });
        }
    }

    // One of these per connected client: in TCP every client has its own socket 
    void ClientThread(Socket client)
    {
        ReceiveLoop(client);
        lock (m_clients)
        { 
            m_clients.Remove(client); 
        }
        m_inbox.Enqueue(new Packet
        {
            data = null,
            from = client
        });

        Log("[SERVER] Client disconnected");
        CloseSocket(client);
    }

    // Sends one packet to one client. Lab 3 will call it with serialized data instead of text.
    public void SendPacket(byte[] payload, Socket to)
    {
        if (to == null || payload == null) return;

        byte[] framed = new byte[4 + payload.Length];
        BitConverter.GetBytes(payload.Length).CopyTo(framed, 0);
        payload.CopyTo(framed, 4);

        try
        {
            int sent = SendRaw(to, framed);                                          
            if (sent < 0) WarnTodo(3, "SendRaw() is not implemented yet");
        }
        catch (SocketException e) { Log("[SERVER] Send failed: " + e.SocketErrorCode); }
        catch (ObjectDisposedException) { }
    }

    public void SendString(string text, Socket to)
    {
        SendPacket(Encoding.UTF8.GetBytes(text), to);
    }

    void ReceiveLoop(Socket socket)
    {
        byte[] header = new byte[4];
        while (m_running)
        {
            if (!ReadExactly(socket, header, 4)) return;

            int size = BitConverter.ToInt32(header, 0);
            if (size <= 0 || size > MaxPacketSize) { Log("[SERVER] Invalid packet size: " + size); return; }

            byte[] payload = new byte[size];
            if (!ReadExactly(socket, payload, size)) return;

            m_inbox.Enqueue(new Packet { data = payload, from = socket });
        }
    }

    // One Receive() can return less than you asked for, so we insist until we have it all.
    bool ReadExactly(Socket socket, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read;
            try { read = ReceiveRaw(socket, buffer, total, count - total); }         
            catch (SocketException e) { Log("[SERVER] Connection lost: " + e.SocketErrorCode); return false; }
            catch (ObjectDisposedException) { return false; }

            if (read < 0) { WarnTodo(4, "ReceiveRaw() is not implemented yet"); return false; }
            if (read == 0) return false;   // 0 bytes = the client closed the connection (slide 8)
            total += read;
        }
        return true;
    }

    void StartThread(ThreadStart work)
    {
        Thread t = new Thread(work);
        t.IsBackground = true;
        lock (m_threads) m_threads.Add(t);
        t.Start();
    }

    void CloseSocket(Socket socket)
    {
        if (socket == null) return;
        try { socket.Shutdown(SocketShutdown.Both); } catch { }
        try { socket.Close(); } catch { }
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

    // Temporary debug view, so you can also see what happens in a build.
    // In the deliverable you replace it with your own scenes and UI.
    void OnGUI()
    {
        if (!m_running)
            return;

        bool inGame = SceneManager.GetActiveScene().name == "GameScene";

        if (!inGame)
        {
            DrawChatPanel();
            return;
        }

        Event e = Event.current;

        if (e.type == EventType.KeyDown)
        {
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                if (!m_chatOpen)
                {
                    m_chatOpen = true;
                    m_focusChatInput = true;
                }
                else
                {
                    SendChat();

                    m_chatOpen = false;

                    GUI.FocusControl(null);
                    GUIUtility.keyboardControl = 0;
                }

                e.Use();
                return;
            }

            if (e.keyCode == KeyCode.Escape && m_chatOpen)
            {
                m_chatOpen = false;

                GUI.FocusControl(null);
                GUIUtility.keyboardControl = 0;

                e.Use();
                return;
            }
        }

        if (m_chatOpen)
        {
            DrawChatPanel();
        }
        else
        {
            GUI.Label(
                new Rect(Screen.width - 210, 10, 200, 30),
                "Press Enter to chat"
            );
        }
    }

    void DrawChatPanel()
    {
        if (!m_running)
            return;

        float width = 300f;

        Rect chatRect = new Rect(
            Screen.width - width - 10,
            10,
            width,
            250
        );

        GUILayout.BeginArea(chatRect, GUI.skin.box);

        GUILayout.Label("CHAT ROOM");

        m_chatScroll = GUILayout.BeginScrollView(
            m_chatScroll,
            GUILayout.Height(165)
        );

        foreach (string message in m_chatHistory)
        {
            GUILayout.Label(message);
        }

        GUILayout.EndScrollView();

        GUILayout.Space(5);

        GUILayout.BeginHorizontal();

        GUI.SetNextControlName("ChatInput");

        messageInput = GUILayout.TextField(
            messageInput,
            160,
            GUILayout.ExpandWidth(true)
        );

        if (m_focusChatInput && Event.current.type == EventType.Repaint)
        {
            GUI.FocusControl("ChatInput");

            m_focusChatInput = false;
        }

        if (GUILayout.Button("Send", GUILayout.Width(60)))
        {
            SendChat();
        }

        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    Socket StartServer()
    {
        Socket socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Stream,
            ProtocolType.Tcp);

        socket.Bind(
            new IPEndPoint(IPAddress.Any, port));

        socket.Listen(10);
        return socket;  
    }

    Socket AcceptClient()
    {
        return m_listener.Accept();  
    }

    int SendRaw(Socket socket, byte[] data)
    {
        return socket.Send(data);   
    }

    int ReceiveRaw(Socket socket, byte[] buffer, int offset, int count)
    {
        return socket.Receive(buffer, offset, count, SocketFlags.None);   
    }   
    
    void BroadcastMessage(string player, string message)
    {
        string text = "CHAT:" + player + ": " + message;

        Socket[] targets = new List<Socket>(m_chatClients.Keys).ToArray();

        foreach (Socket c in targets)
        {
            SendString(text, c);
        }

        AddChatLine(player + ": " + message);
    }

    void AddChatLine(string message)
    {
        m_chatHistory.Add(message);

        if (m_chatHistory.Count > 30)
        {
            m_chatHistory.RemoveAt(0);
        }

        m_chatScroll.y = float.MaxValue;
    }

    public void SendChat()
    {
        if (!m_running)
            return;

        string message = messageInput.Trim();

        if (string.IsNullOrEmpty(message))
            return;

        BroadcastMessage(serverName, message);

        messageInput = "";
    }

    void HandleChatJoin(Socket socket, string token)
    {
        if (m_udpServer == null || !m_udpServer.TryResolveChatSession(token, out EndPoint udpClient))
        {
            CloseSocket(socket);
            return;
        }

        if (m_chatClients.TryGetValue(socket, out EndPoint existing) && existing.Equals(udpClient))
        {
            SendString("CHAT_READY:", socket);
            return;
        }

        DisconnectPlayer(udpClient);

        m_chatClients[socket] = udpClient;

        SendString("CHAT_READY:", socket);

        Log("[TCP SERVER] Chat client registered");
    }

    public void DisconnectPlayer(EndPoint udpClient)
    {
        Socket[] sockets = new List<Socket>(m_chatClients.Keys).ToArray();

        foreach (Socket socket in sockets)
        {
            if (m_chatClients[socket].Equals(udpClient))
            {
                m_chatClients.Remove(socket);

                CloseSocket(socket);
            }
        }
    }

    void OnPacketReceived(byte[] data, Socket from)
    {
        string text = Encoding.UTF8.GetString(data);

        if (text.StartsWith("CHAT_JOIN:"))
        {
            string token = text.Substring(
                "CHAT_JOIN:".Length
            ).Trim();

            HandleChatJoin(from, token);
        }
        else if (text.StartsWith("CHAT:"))
        {
            string message = text.Substring(
                "CHAT:".Length
            ).Trim();

            if (string.IsNullOrEmpty(message))
                return;

            if (!m_chatClients.TryGetValue(from, out EndPoint udpClient))
                return;

            if (m_udpServer == null || !m_udpServer.TryGetChatPlayerName(udpClient, out string playerName))
                return;

            BroadcastMessage(playerName, message);
        }
    }
}
