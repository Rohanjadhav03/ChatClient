using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using Newtonsoft.Json;

namespace ChatClient.Services
{
    public class TcpChatService : IDisposable
    {
        public class ChatPayload
        {
            public string Type { get; set; }
            public string Sender { get; set; }
            public string Text { get; set; }
            public string Timestamp { get; set; }

            public ChatPayload()
            {
                Type = "";
                Sender = "";
                Text = "";
                Timestamp = "";
            }
        }

        private TcpClient _tcp;
        private StreamReader _reader;
        private StreamWriter _writer;
        private readonly object _writeLock = new object();

        public bool IsConnected
        {
            get
            {
                try
                {
                    return _tcp != null && _tcp.Connected;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Connects to tcp server and starts a receive loop. The receiveHandler is invoked for every valid payload line.
        /// </summary>
        public async Task ConnectAsync(string host, int port, Func<ChatPayload, Task> receiveHandler, CancellationToken cancellationToken)
        {
            Disconnect(); // ensure clean

            _tcp = new TcpClient();
            await _tcp.ConnectAsync(host, port).ConfigureAwait(false);

            var stream = _tcp.GetStream();
            _reader = new StreamReader(stream, Encoding.UTF8);
            _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };

            // Start receive loop
            Task.Run(async () =>
            {
                try
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        string line = null;
                        try
                        {
                            line = await _reader.ReadLineAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // read error
                        }

                        if (line == null) break;

                        if (string.IsNullOrWhiteSpace(line)) continue;

                        ChatPayload payload = null;
                        try
                        {
                            payload = JsonConvert.DeserializeObject<ChatPayload>(line);
                        }
                        catch
                        {
                            // ignore parse errors
                        }

                        if (payload != null)
                        {
                            try
                            {
                                await receiveHandler(payload).ConfigureAwait(false);
                            }
                            catch
                            {
                                // swallow handler errors
                            }
                        }
                    }
                }
                catch
                {
                    // disconnected or error - handled by caller
                }
            }, cancellationToken);
        }

        /// <summary>
        /// Send a ChatPayload object (serialized as JSON with newline).
        /// Thread-safe.
        /// </summary>
        public Task SendAsync(ChatPayload payload)
        {
            if (_writer == null)
                throw new InvalidOperationException("Not connected");

            var json = JsonConvert.SerializeObject(payload);
            lock (_writeLock)
            {
                _writer.WriteLine(json);
            }
            return Task.FromResult(0);
        }

        public void Disconnect()
        {
            try
            {
                if (_tcp != null)
                {
                    try { _tcp.Close(); } catch { }
                }
            }
            catch { }

            _tcp = null;
            _reader = null;
            _writer = null;
        }

        public void Dispose()
        {
            Disconnect();
        }
    }
}
