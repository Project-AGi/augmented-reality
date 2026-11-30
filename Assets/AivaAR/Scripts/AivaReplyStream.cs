using System;
using System.IO;
using System.Collections;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Aiva.AivaAR
{
    // Mirrors the same text response topic that the Telepathy WebUI subscribes to.
    public sealed class AivaReplyStream : MonoBehaviour
    {
        private const string Topic = "/telepathic/response";
        private const string SubscriptionId = "aiva-ar-replies";
        // The shared reply stream can include Canvas PNG events as well as text.
        private const int MaxMessageBytes = 12 * 1024 * 1024;
        private CancellationTokenSource _connection;
        private Uri _chatEndpoint;
        private UnityWebRequest _chatRequest;
        private string _replyId;
        public bool Connected { get; private set; }
        public bool Sending { get; private set; }
        public string ReplyText { get; private set; } = "Grace’s replies will appear here.";

        public event Action TextArrived;
        public event Action ReplyInterrupted;
        public bool Active => _connection != null;
        public string Status { get; private set; } = "Connect to chat with Grace.";

        public async void Connect(string address)
        {
            if (Active) return;
            if (!Uri.TryCreate((address ?? "").Trim(), UriKind.Absolute, out var url)
                || url.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(url.Host)
                || !string.IsNullOrEmpty(url.UserInfo))
            {
                Status = "Enter the HTTPS address you use for the Telepathy WebUI.";
                return;
            }

            var endpoint = new UriBuilder(url)
            {
                Scheme = "wss",
                Path = "/rosbridge",
                Query = "",
                Fragment = ""
            }.Uri;

            _chatEndpoint = new UriBuilder(url) { Path = "/api/telepathic/send", Query = "", Fragment = "" }.Uri;
            using var connection = new CancellationTokenSource();
            _connection = connection;
            Status = "Connecting to Telepathy…";
            try
            {
                using var socket = new ClientWebSocket();
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.ConnectAsync(endpoint, timeout.Token);
                }

                var subscribe = Encoding.UTF8.GetBytes(
                    "{\"op\":\"subscribe\",\"id\":\"" + SubscriptionId + "\",\"topic\":\"" + Topic + "\",\"type\":\"std_msgs/msg/String\"}");
                await socket.SendAsync(new ArraySegment<byte>(subscribe), WebSocketMessageType.Text, true, connection.Token);
                Connected = true;
                Status = "Connected. Type a message to Grace.";
                await Listen(socket, connection.Token);
                Status = connection.IsCancellationRequested ? "Disconnected." : "Telepathy closed the connection.";
            }
            catch (OperationCanceledException)
            {
                Status = connection.IsCancellationRequested ? "Disconnected." : "Connection timed out.";
            }
            catch (Exception error) when (error is WebSocketException || error is IOException
                || error is PlatformNotSupportedException || error is InvalidOperationException)
            {
                Status = connection.IsCancellationRequested ? "Disconnected." : "Could not listen to Telepathy. Check the address and network.";
            }
            finally
            {
                Connected = false;
                _chatRequest?.Abort();
                _connection = null;
                ReplyInterrupted?.Invoke();
            }
        }

        private async Task Listen(ClientWebSocket socket, CancellationToken token)
        {
            var buffer = new byte[8192];
            using var message = new MemoryStream();
            while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                message.SetLength(0);
                WebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                    if (part.MessageType == WebSocketMessageType.Close) return;
                    if (message.Length + part.Count > MaxMessageBytes)
                        throw new IOException("Telepathy reply exceeded the message size limit.");
                    message.Write(buffer, 0, part.Count);
                } while (!part.EndOfMessage);

                if (token.IsCancellationRequested) return;
                if (part.MessageType == WebSocketMessageType.Text)
                {
                    ReadMessage(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                }
            }
        }

        private void ReadMessage(string json)
        {
            try
            {
                var envelope = JsonUtility.FromJson<Envelope>(json);
                if (envelope?.op == "status" && envelope.id == SubscriptionId && envelope.level == "error")
                    throw new IOException("Telepathy rejected the reply subscription.");

                if (envelope?.op != "publish" || envelope.topic != Topic
                    || string.IsNullOrEmpty(envelope.msg?.data)) return;

                var reply = JsonUtility.FromJson<Reply>(envelope.msg.data);
                if (reply == null) return;
                var id = !string.IsNullOrEmpty(reply.radio_id) ? reply.radio_id : reply.identifier;
                if (reply.type == "start")
                {
                    _replyId = id;
                    ReplyText = "";
                    Status = "Grace is replying…";
                }
                else if (reply.type == "delta" && !string.IsNullOrEmpty(reply.content))
                {
                    if (_replyId != id) { _replyId = id; ReplyText = ""; }
                    // Keep the panel bounded even if another client requests a very long answer.
                    ReplyText += reply.content;
                    if (ReplyText.Length > 12000) ReplyText = ReplyText.Substring(ReplyText.Length - 12000);
                    TextArrived?.Invoke();
                }
                else if (reply.type == "done" && _replyId == id)
                {
                    Status = "Connected. Type a message to Grace.";
                    ReplyInterrupted?.Invoke();
                }
                else if (reply.type == "error")
                {
                    ReplyText = string.IsNullOrWhiteSpace(reply.content) ? "Grace could not answer. Please try again." : reply.content;
                    Status = "Reply failed. Please try again.";
                    ReplyInterrupted?.Invoke();
                }
            }
            catch (ArgumentException)
            {
                // Only structured AIVA reply messages can drive the avatar.
            }
        }

        public void SendText(string text, Action<bool> completed)
        {
            if (!Connected || Sending || string.IsNullOrWhiteSpace(text)) { completed?.Invoke(false); return; }
            StartCoroutine(PostText(text.Trim(), completed));
        }

        private IEnumerator PostText(string text, Action<bool> completed)
        {
            Sending = true;
            Status = "Sending…";
            using var request = new UnityWebRequest(_chatEndpoint, "POST");
            _chatRequest = request;
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(text));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "text/plain; charset=utf-8");
            request.timeout = 20;
            yield return request.SendWebRequest();
            var success = request.result == UnityWebRequest.Result.Success;
            _chatRequest = null;
            Sending = false;
            if (!success) Status = Connected ? $"Send failed ({request.error}). Try again." : "Disconnected. Connect before sending.";
            else if (Status == "Sending…") Status = "Message sent. Waiting for Grace…";
            completed?.Invoke(success);
        }

        public void Disconnect()
        {
            Connected = false;
            _chatRequest?.Abort();
            _connection?.Cancel();
            ReplyInterrupted?.Invoke();
        }

        private void OnDestroy() => Disconnect();

        [Serializable]
        private sealed class Envelope
        {
            public string op;
            public string topic;
            public string id;
            public string level;
            public Payload msg;
        }

        [Serializable]
        private sealed class Payload
        {
            public string data;
        }

        [Serializable]
        private sealed class Reply
        {
            public string type;
            public string content;
            public string identifier;
            public string radio_id;
        }
    }
}
