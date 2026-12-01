using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

public class SocketsTCPClient : MonoBehaviour
{
    public string serverIp = "127.0.0.1";
    public int port = 9050;
    public string userName = "Player";

    private string m_sessionToken = "";
    private bool m_chatReady = false;
    private volatile bool m_connectionEnded = false;

    const int MaxPacketSize = 64 * 1024;

    Socket m_connection;                                      // the connection to the server
    readonly List<Thread> m_threads = new List<Thread>();
    readonly ConcurrentQueue<byte[]> m_inbox = new ConcurrentQueue<byte[]>();
    readonly List<string> m_log = new List<string>();
    readonly HashSet<int> m_warned = new HashSet<int>();
    volatile bool m_running;

    //Chat
    private string messageInput = "";
    readonly List<string> m_chatHistory = new List<string>();
    Vector2 m_chatScroll;
    private bool m_chatOpen = false;
    private bool m_focusChatInput = false;

    public bool IsRunning { get { return m_running; } }

    public void StartNetwork()
    {
        if (m_running) return;
        m_running = true;
        StartThread(ClientThread);
    }

    public void ConnectChat(string ip,string playerName,string sessionToken)
    {
        if (m_running)
            return;

        serverIp = ip;
        userName = playerName;
        m_sessionToken = sessionToken;

        m_chatReady = false;
        m_connectionEnded = false;

        StartNetwork();
    }

    public void DisconnectChat()
    {
        Disconnect();
    }

    // Closing the socket is what unblocks the thread waiting in Receive() (slide 14).
    public void Disconnect()
    {
        if (!m_running) return;

        m_running = false;
        m_chatReady = false;

        CloseSocket(m_connection);
        m_connection = null;

        Thread[] threads;

        lock (m_threads) { threads = m_threads.ToArray(); m_threads.Clear(); }
        foreach (Thread t in threads) if (t != Thread.CurrentThread) t.Join(500);

        while (m_inbox.TryDequeue(out _))
        {
        }

        m_connectionEnded = false;

        Log("[TCP CLIENT] Disconnected");
    }

    void OnDestroy() { Disconnect(); }

    // Main thread: the only safe place to touch the Unity API.
    void Update()
    {
        byte[] data;
        while (m_inbox.TryDequeue(out data)) { OnPacketReceived(data); }

        if (m_connectionEnded && m_running)
        {
            Disconnect();
        }
    }

    void ClientThread()
    {
        try
        {
            Socket connection = StartClient();

            if (connection == null || !m_running)
                return;

            Log("[TCP CLIENT] Connected to " + serverIp + ":" + port);

            OnConnected();

            ReceiveLoop(connection);
        }
        catch (SocketException e)
        {
            Log("[TCP CLIENT] Connection failed: " + e.SocketErrorCode);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            m_connectionEnded = true;
        }
    }

    public void SendPacket(byte[] payload)
    {
        if (m_connection == null || payload == null) return;

        byte[] framed = new byte[4 + payload.Length];
        BitConverter.GetBytes(payload.Length).CopyTo(framed, 0);
        payload.CopyTo(framed, 4);

        try
        {
            int sent = SendRaw(m_connection, framed);                                
            if (sent < 0) WarnTodo(3, "SendRaw() is not implemented yet");
        }
        catch (SocketException e) { Log("[CLIENT] Send failed: " + e.SocketErrorCode); }
        catch (ObjectDisposedException) { }
    }

    public void SendString(string text)
    {
        SendPacket(Encoding.UTF8.GetBytes(text));
    }

    public void SendChat()
    {
        if (!m_running || !m_chatReady)
            return;

        string message = (messageInput ?? "").Trim();

        if (string.IsNullOrEmpty(message))
            return;

        SendString("CHAT:" + message);

        messageInput = "";
    }

    void ReceiveLoop(Socket socket)
    {
        byte[] header = new byte[4];
        while (m_running)
        {
            if (!ReadExactly(socket, header, 4)) return;

            int size = BitConverter.ToInt32(header, 0);
            if (size <= 0 || size > MaxPacketSize) { Log("[CLIENT] Invalid packet size: " + size); return; }

            byte[] payload = new byte[size];
            if (!ReadExactly(socket, payload, size)) return;

            m_inbox.Enqueue(payload);
        }
    }

    bool ReadExactly(Socket socket, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read;
            try { read = ReceiveRaw(socket, buffer, total, count - total); }         
            catch (SocketException e) { Log("[CLIENT] Connection lost: " + e.SocketErrorCode); return false; }
            catch (ObjectDisposedException) { return false; }

            if (read < 0) { WarnTodo(4, "ReceiveRaw() is not implemented yet"); return false; }
            if (read == 0) return false;   
            total += read;
        }
        return true;
    }

    void OnPacketReceived(byte[] data)
    {
        string text = Encoding.UTF8.GetString(data);

        if (text == "CHAT_READY:")
        {
            m_chatReady = true;

            Log("[TCP CLIENT] Chat connected");
        }
        else if (text.StartsWith("CHAT:"))
        {
            string message = text.Substring(
                "CHAT:".Length
            );

            AddChatLine(message);
        }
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

    void AddChatLine(string message)
    {
        m_chatHistory.Add(message);

        if (m_chatHistory.Count > 30)
        {
            m_chatHistory.RemoveAt(0);
        }

        m_chatScroll.y = float.MaxValue;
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

        GUILayout.Label(m_chatReady? "CHAT ROOM (TCP Connected)": "CHAT ROOM (Connecting...)");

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

        bool previousEnabled = GUI.enabled;

        GUI.enabled = previousEnabled && m_chatReady;

        if (GUILayout.Button("Send", GUILayout.Width(60)))
        {
            SendChat();
        }

        GUI.enabled = previousEnabled;

        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    Socket StartClient()
    {
        Socket socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);

        m_connection = socket;

        try
        {
            if (!m_running)
            {
                CloseSocket(socket);
                return null;
            }

            socket.Connect(new IPEndPoint(IPAddress.Parse(serverIp),port));

            return socket;
        }
        catch
        {
            CloseSocket(socket);
            throw;
        }
    }

    void OnConnected()
    {
        SendString("CHAT_JOIN:" + m_sessionToken);

    }

    int SendRaw(Socket socket, byte[] data)
    {
        return socket.Send(data);
    }


    int ReceiveRaw(Socket socket, byte[] buffer, int offset, int count)
    {
        return socket.Receive(
            buffer,
            offset,
            count,
            SocketFlags.None);
    }
}
