using UnityEngine;
using UnityEngine.UI;
using System;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;

public class Client : MonoBehaviour
{
    // Класс для сообщений в формате JSON
    [System.Serializable]
    public class NetworkMessage
    {
        public string type;     // тип: connect, message, ping, disconnect, user_joined и т.д.
        public string name;     // имя отправителя
        public string content;  // текст сообщения или список клиентов
    }

    // Ссылки на UI-элементы 
    [Header("UI элементы")]
    public GameObject loginPanel;      // панель входа
    public GameObject chatPanel;       // панель чата
    public InputField nameInput;       // поле для имени
    public InputField hostInput;       // поле для IP-адреса сервера
    public InputField portInput;       // поле для порта
    public InputField messageInput;    // поле для ввода сообщений
    public Button connectButton;       // кнопка "Подключиться"
    public Button disconnectButton;    // кнопка "Отключиться"
    public Button sendButton;          // кнопка "Отправить"
    public ScrollRect chatScrollRect;  // скролл чата
    public Text chatText;              // текст чата

    // Сетевые переменные
    private TcpClient socket;
    private NetworkStream stream;
    private StreamWriter writer;
    private StreamReader reader;
    private bool isConnected = false;
    private string clientName = "";

    // Пинг каждые 5 секунд, чтобы сервер не отключил нас по таймауту
    private const float PING_INTERVAL = 5f;
    private float pingTimer = 0f;

    private void Start()
    {

        // Начальное состояние интерфейса
        loginPanel.SetActive(true);
        chatPanel.SetActive(false);

        // Назначаем обработчики кнопок
        connectButton.onClick.AddListener(ConnectToServer);
        disconnectButton.onClick.AddListener(DisconnectFromServer);
        sendButton.onClick.AddListener(SendMessageToServer);

        // Нажатие Enter в поле сообщения — отправить
        messageInput.onEndEdit.AddListener(text =>
        {
            if (!string.IsNullOrEmpty(text)) SendMessageToServer();
        });

   
    }

    private void Update()
    {
        // Отправка пинга каждые 5 секунд
        if (isConnected)
        {
            pingTimer += Time.deltaTime;
            if (pingTimer >= PING_INTERVAL)
            {
                pingTimer = 0f;
                SendPing();
            }
        }
    }

    // Подключение к серверу
    public void ConnectToServer()
    {
        if (isConnected)
        {
            AppendMessage("Уже подключены!");
            return;
        }

        clientName = nameInput.text.Trim();
        if (string.IsNullOrEmpty(clientName))
        {
            AppendMessage("Введите имя!");
            return;
        }

        string host = hostInput.text.Trim();
        if (string.IsNullOrEmpty(host))
        {
            AppendMessage("Введите адрес сервера!");
            return;
        }

        if (!int.TryParse(portInput.text.Trim(), out int port) || port <= 0 || port > 65535)
        {
            AppendMessage("Неверный порт!");
            return;
        }

        try
        {
            socket = new TcpClient();
            socket.Connect(host, port);
            stream = socket.GetStream();
            writer = new StreamWriter(stream, System.Text.Encoding.UTF8) { AutoFlush = true };
            reader = new StreamReader(stream, System.Text.Encoding.UTF8);

            isConnected = true;

            // Сообщаем серверу о подключении
            SendMessageJson(new NetworkMessage
            {
                type = "connect",
                name = clientName
            });

            // Переключаем интерфейс
            loginPanel.SetActive(false);
            chatPanel.SetActive(true);

            AppendMessage($"Подключено к {host}:{port}");
            AppendMessage($"Ваше имя: {clientName}");

            // Запускаем цикл чтения сообщений
            _ = ReadMessagesLoop();
        }
        catch (Exception e)
        {
            AppendMessage($"[ОШИБКА] Не удалось подключиться: {e.Message}");
            CleanupConnection();
        }
    }

    // Цикл чтения сообщений от сервера
    private async Task ReadMessagesLoop()
    {
        try
        {
            while (isConnected && socket.Connected)
            {
                string data = await reader.ReadLineAsync();
                if (data == null)
                {
                    AppendMessage("Сервер отключился.");
                    DisconnectFromServer();
                    break;
                }

                ProcessReceivedMessage(data);
            }
        }
        catch (Exception e)
        {
            if (isConnected)
            {
                AppendMessage($"[ОШИБКА СОЕДИНЕНИЯ] {e.Message}");
                DisconnectFromServer();
            }
        }
    }

    // Обработка входящих сообщений
    private void ProcessReceivedMessage(string json)
    {
        try
        {
            NetworkMessage msg = JsonUtility.FromJson<NetworkMessage>(json);

            switch (msg.type)
            {
                case "client_list":
                    AppendMessage("Подключенные пользователи");
                    AppendMessage(clientName + " (вы)");
                    if (!string.IsNullOrEmpty(msg.content))
                    {
                        string[] others = msg.content.Split(',');
                        foreach (string c in others)
                            if (!string.IsNullOrWhiteSpace(c))
                                AppendMessage(c.Trim());
                    }
                    break;

                case "user_joined":
                    AppendMessage($"[+] {msg.name} подключился");
                    break;

                case "user_left":
                    AppendMessage($"[-] {msg.name} отключился");
                    break;

                case "message":
                    AppendMessage($"{msg.name}: {msg.content}");
                    break;
            }
        }
        catch
        {
            // Игнорируем битые сообщения
        }
    }

    // Отправка сообщения в чат
    public void SendMessageToServer()
    {
        if (!isConnected)
        {
            AppendMessage("Не подключены к серверу!");
            return;
        }

        string text = messageInput.text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        SendMessageJson(new NetworkMessage
        {
            type = "message",
            name = clientName,
            content = text
        });

        AppendMessage($"{clientName}: {text}");
        messageInput.text = "";
        messageInput.ActivateInputField();
    }

    // Отправка пинга
    private void SendPing()
    {
        SendMessageJson(new NetworkMessage
        {
            type = "ping"
        });
    }

    // Универсальная отправка JSON-сообщения
    private void SendMessageJson(NetworkMessage msg)
    {
        if (!isConnected || writer == null) return;
        try
        {
            string json = JsonUtility.ToJson(msg);
            writer.WriteLine(json);
        }
        catch
        {
            AppendMessage("[ОШИБКА] Не удалось отправить сообщение");
            DisconnectFromServer();
        }
    }

    // Отключение от сервера
    public void DisconnectFromServer()
    {
        if (!isConnected) return;

        try
        {
            SendMessageJson(new NetworkMessage { type = "disconnect", name = clientName });
        }
        catch { }

        CleanupConnection();

        AppendMessage("Отключено от сервера");
        chatPanel.SetActive(false);
        loginPanel.SetActive(true);
    }

    // Очистка соединения
    private void CleanupConnection()
    {
        isConnected = false;
        pingTimer = 0f;

        writer?.Close();
        reader?.Close();
        stream?.Close();
        socket?.Close();

        writer = null;
        reader = null;
        stream = null;
        socket = null;
    }

    // Добавление строки в чат с автопрокруткой
    private void AppendMessage(string text)
    {
        if (chatText != null)
        {
            chatText.text += text + "\n";
            Canvas.ForceUpdateCanvases();
            chatScrollRect.verticalNormalizedPosition = 0f;
        }
    }

    // Автоотключение при выходе
    private void OnApplicationQuit()
    {
        DisconnectFromServer();
    }

    private void OnDisable()
    {
        DisconnectFromServer();
    }
}