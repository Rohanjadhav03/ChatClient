using ChatClient.Helpers;
using ChatClient.Models;
using ChatClient.Services;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;



namespace ChatClient.ViewModels
{
    public class ChatViewModel : INotifyPropertyChanged
    {
        // Public MVVM properties
        public ObservableCollection<ChatMessage> Messages { get; private set; }

        private string _serverHostPort = "localhost:5000";
        public string ServerHostPort
        {
            get { return _serverHostPort; }
            set { _serverHostPort = value; OnPropertyChanged("ServerHostPort"); }
        }

        private string _username = "User";
        public string Username
        {
            get { return _username; }
            set { _username = value; OnPropertyChanged("Username"); }
        }

        private string _outgoingText = "";
        public string OutgoingText
        {
            get { return _outgoingText; }
            set { _outgoingText = value; OnPropertyChanged("OutgoingText"); }
        }

        private bool _isConnected = false;
        public bool IsConnected
        {
            get { return _isConnected; }
            private set { _isConnected = value; OnPropertyChanged("IsConnected"); }
        }

        // Commands
        public RelayCommand ConnectCommand { get; private set; }
        public RelayCommand DisconnectCommand { get; private set; }
        public RelayCommand SendCommand { get; private set; }
        public RelayCommand SaveHistoryCommand { get; private set; }

        // Services and cancellation
        private readonly TcpChatService _chatService = new TcpChatService();
        private CancellationTokenSource _cts;

        // Local persistence file
        private readonly string _historyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "chat_history.json");

        // Dispatcher for UI thread updates
        private readonly Dispatcher _uiDispatcher = Application.Current.Dispatcher;

        public ChatViewModel()
        {
            Messages = new ObservableCollection<ChatMessage>();

            ConnectCommand = new RelayCommand(async (o) => await ConnectAsync());
            DisconnectCommand = new RelayCommand(async (o) => await DisconnectAsync());
            SendCommand = new RelayCommand(async (o) => await SendAsync(), (o) => IsConnected);
            SaveHistoryCommand = new RelayCommand(async (o) => await SaveHistoryAsync());

            // Try load saved history
            LoadHistory();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name)
        {
            var handler = PropertyChanged;
            if (handler != null)
                handler(this, new PropertyChangedEventArgs(name));

            // update command state (RelayCommand exposes RaiseCanExecuteChanged)
            if (SendCommand != null) SendCommand.RaiseCanExecuteChanged();
            if (ConnectCommand != null) ConnectCommand.RaiseCanExecuteChanged();
            if (DisconnectCommand != null) DisconnectCommand.RaiseCanExecuteChanged();
        }

        private void LoadHistory()
        {
            try
            {
                if (File.Exists(_historyPath))
                {
                    var json = File.ReadAllText(_historyPath);
                    var loaded = JsonConvert.DeserializeObject<ChatMessage[]>(json);
                    if (loaded != null)
                    {
                        foreach (var m in loaded)
                            Messages.Add(m);
                    }
                }
            }
            catch
            {
                // ignore load errors
            }
        }

        private Task SaveHistoryAsync()
        {
            try
            {
                var arr = new ChatMessage[Messages.Count];
                Messages.CopyTo(arr, 0);
                var json = JsonConvert.SerializeObject(arr, Formatting.Indented);
                File.WriteAllText(_historyPath, json);
            }
            catch
            {
                // ignore save errors
            }
            return Task.FromResult(0);
        }

        public async Task ConnectAsync()
        {
            if (IsConnected) return;

            var parts = ServerHostPort.Split(':');
            string host = parts[0];
            int port = 5000;
            if (parts.Length > 1)
            {
                int parsedPort;
                if (int.TryParse(parts[1], out parsedPort))
                    port = parsedPort;
            }

            _cts = new CancellationTokenSource();

            try
            {
                await _chatService.ConnectAsync(host, port, async (payload) =>
                {
                    // This runs on background thread: marshal to UI thread
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        HandleIncoming(payload);
                    });
                }, _cts.Token);

                // After connected, send Join
                var join = new TcpChatService.ChatPayload
                {
                    Type = "Join",
                    Sender = Username
                };
                await _chatService.SendAsync(join);

                IsConnected = true;
            }
            catch (Exception ex)
            {
                // show minimal feedback
                MessageBox.Show("Failed to connect: " + ex.Message, "Connection Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                try
                {
                    if (_cts != null) _cts.Cancel();
                }
                catch { }
                _cts = null;
                IsConnected = false;
            }
        }

        public async Task DisconnectAsync()
        {
            if (!IsConnected) return;

            try
            {
                var leave = new TcpChatService.ChatPayload { Type = "Leave", Sender = Username };
                await _chatService.SendAsync(leave);
            }
            catch { /* ignore */ }

            try
            {
                if (_cts != null) _cts.Cancel();
            }
            catch { }

            _chatService.Disconnect();
            IsConnected = false;
        }

        public async Task SendAsync()
        {
            if (!IsConnected) return;
            if (string.IsNullOrWhiteSpace(OutgoingText)) return;

            var msg = new TcpChatService.ChatPayload
            {
                Type = "Message",
                Sender = Username,
                Text = OutgoingText,
                Timestamp = DateTime.UtcNow.ToString("o")
            };

            try
            {
                await _chatService.SendAsync(msg);

                // optimistic add to UI
                var local = new ChatMessage
                {
                    Sender = Username,
                    Text = OutgoingText,
                    SentAt = DateTime.UtcNow
                };

                Messages.Add(local);
                OutgoingText = "";
                OnPropertyChanged("OutgoingText");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Send failed: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void HandleIncoming(TcpChatService.ChatPayload payload)
        {
            if (payload == null) return;

            switch (payload.Type)
            {
                case "Welcome":
                    Messages.Add(new ChatMessage { Sender = "System", Text = payload.Text ?? "", SentAt = DateTime.UtcNow });
                    break;

                case "System":
                    Messages.Add(new ChatMessage { Sender = "System", Text = payload.Text ?? "", SentAt = DateTime.UtcNow });
                    break;

                case "Message":
                    DateTime sentAt = DateTime.UtcNow;
                    if (!string.IsNullOrWhiteSpace(payload.Timestamp))
                    {
                        DateTime parsed;
                        if (DateTime.TryParse(payload.Timestamp, out parsed))
                            sentAt = parsed;
                        else
                            sentAt = DateTime.UtcNow;
                    }
                    var msg = new ChatMessage
                    {
                        Sender = string.IsNullOrEmpty(payload.Sender) ? "Unknown" : payload.Sender,
                        Text = payload.Text ?? "",
                        SentAt = sentAt.ToLocalTime()
                    };
                    Messages.Add(msg);
                    break;

                default:
                    // ignore unknown types
                    break;
            }
        }
    }
}
