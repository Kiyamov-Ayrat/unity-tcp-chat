using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Threading.Tasks;
using System.Text.Json;
using System.Linq;

namespace ChatServer
{
    // Класс для сообщений (JSON)
    class NetworkMessage
    {
        public string type { get; set; } // connect, message, ping, disconnect
        public string name { get; set; } // имя пользователя
        public string content { get; set; } // текст или список клиентов
    }

    // Класс для клиента
    class ServerClient
    {
        public TcpClient Tcp { get; set; }
        public string ClientName { get; set; } = "Guest";
        public long LastPingTime { get; set; } // время последнего пинга

        public ServerClient(TcpClient client)
        {
            Tcp = client;
            LastPingTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var stream = client.GetStream();
            Writer = new StreamWriter(stream, System.Text.Encoding.UTF8) { AutoFlush = true };
            Reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        }

        public StreamWriter Writer { get; set; }
        public StreamReader Reader { get; set; }
    }

    class Program
    {
        private static List<ServerClient> clients = new List<ServerClient>(); // список подключенных клиентов
        private static TcpListener server;
        private static bool isRunning = false;
        private const long PING_TIMEOUT = 15000; // таймаут без пинга (15 сек)

        static async Task Main(string[] args)
        {
            try
            {
                // Порт 0 — система выберет свободный порт автоматически
                server = new TcpListener(IPAddress.Any, 0);
                server.Start();

                // Получаем реальный порт, который выделила система
                int selectedPort = ((IPEndPoint)server.LocalEndpoint).Port;

                isRunning = true;
                Console.WriteLine($"Server started on port {selectedPort}. Waiting for connections...");

                // Запускаем задачи
                _ = AcceptClientsLoop();
                _ = PingCheckLoop();

                // Бесконечное ожидание (остановка через Ctrl+C)
                await Task.Delay(-1);
            }
            catch (Exception e)
            {
                Console.WriteLine($"Error starting server: {e.Message}");
            }
            finally
            {
                Shutdown();
            }
        }

        // Принимаем новых клиентов
        static async Task AcceptClientsLoop()
        {
            while (isRunning)
            {
                try
                {
                    TcpClient newClient = await server.AcceptTcpClientAsync();
                    _ = HandleNewClient(new ServerClient(newClient));
                }
                catch { }
            }
        }

        // Обработка нового клиента
        static async Task HandleNewClient(ServerClient client)
        {
            try
            {
                string firstMessage = await client.Reader.ReadLineAsync();
                if (firstMessage != null)
                {
                    var msg = JsonSerializer.Deserialize<NetworkMessage>(firstMessage);
                    if (msg.type == "connect")
                    {
                        client.ClientName = msg.name;
                        lock (clients)
                        {
                            clients.Add(client);
                        }
                        Console.WriteLine($"Client connected: {client.ClientName}");

                        // Отправляем список других клиентов
                        lock (clients)
                        {
                            var existing = clients.Where(c => c != client).Select(c => c.ClientName).ToList();
                            SendToClient(client, JsonSerializer.Serialize(new NetworkMessage
                            {
                                type = "client_list",
                                content = string.Join(",", existing)
                            }));
                        }

                        // Уведомляем всех о новом
                        BroadcastExcept(JsonSerializer.Serialize(new NetworkMessage
                        {
                            type = "user_joined",
                            name = client.ClientName
                        }), client);

                        // Обрабатываем сообщения от клиента
                        await HandleClientMessages(client);
                    }
                }
            }
            catch
            {
                DisconnectClient(client);
            }
        }

        // Обработка сообщений от клиента
        static async Task HandleClientMessages(ServerClient client)
        {
            try
            {
                while (isRunning)
                {
                    string data = await client.Reader.ReadLineAsync();
                    if (data == null) break;
                    ProcessMessage(client, data);
                }
            }
            finally
            {
                DisconnectClient(client);
            }
        }

        // Обработка одного сообщения
        static void ProcessMessage(ServerClient client, string data)
        {
            try
            {
                var msg = JsonSerializer.Deserialize<NetworkMessage>(data);
                switch (msg.type)
                {
                    case "message":
                        Console.WriteLine($"{client.ClientName}: {msg.content}");
                        BroadcastExcept(JsonSerializer.Serialize(new NetworkMessage
                        {
                            type = "message",
                            name = client.ClientName,
                            content = msg.content
                        }), client);
                        break;
                    case "ping":
                        client.LastPingTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        break;
                    case "disconnect":
                        DisconnectClient(client);
                        break;
                }
            }
            catch { }
        }

        // Проверка пингов (отключаем неактивных)
        static async Task PingCheckLoop()
        {
            while (isRunning)
            {
                await Task.Delay(5000); // проверяем каждые 5 сек
                long currentTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                List<ServerClient> toDisconnect = new List<ServerClient>();
                lock (clients)
                {
                    foreach (var c in clients)
                    {
                        if (currentTime - c.LastPingTime > PING_TIMEOUT)
                        {
                            toDisconnect.Add(c);
                        }
                    }
                }
                foreach (var c in toDisconnect)
                {
                    DisconnectClient(c);
                }
            }
        }

        // Отключение клиента
        static void DisconnectClient(ServerClient client)
        {
            lock (clients)
            {
                if (!clients.Contains(client)) return;
                clients.Remove(client);
            }
            Console.WriteLine($"Client disconnected: {client.ClientName}");
            try { client.Tcp.Close(); } catch { }
            Broadcast(JsonSerializer.Serialize(new NetworkMessage
            {
                type = "user_left",
                name = client.ClientName
            }));
        }

        // Рассылка всем
        static void Broadcast(string jsonMsg)
        {
            lock (clients)
            {
                foreach (var client in clients.ToList())
                {
                    if (!SendToClient(client, jsonMsg))
                    {
                        DisconnectClient(client);
                    }
                }
            }
        }

        // Рассылка всем, кроме одного
        static void BroadcastExcept(string jsonMsg, ServerClient except)
        {
            lock (clients)
            {
                foreach (var client in clients.ToList())
                {
                    if (client == except) continue;
                    if (!SendToClient(client, jsonMsg))
                    {
                        DisconnectClient(client);
                    }
                }
            }
        }

        // Отправка одному клиенту
        static bool SendToClient(ServerClient client, string jsonMsg)
        {
            try
            {
                client.Writer.WriteLine(jsonMsg);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Остановка сервера
        static void Shutdown()
        {
            isRunning = false;
            lock (clients)
            {
                foreach (var client in clients)
                {
                    try { client.Tcp.Close(); } catch { }
                }
                clients.Clear();
            }
            try { server?.Stop(); } catch { }
            Console.WriteLine("Server stopped.");
        }
    }
}