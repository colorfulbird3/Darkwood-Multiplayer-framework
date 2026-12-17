using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;

namespace DarkwoodMultiplayerFramework.Network;

// This Telepathy version only queues Disconnected. The socket exception is available
// as text on its receive thread just before that event. Never issue a second connection
// to guess the cause. If the log format or platform differs, use TCP_CONNECT_FAILED.
internal sealed class TelepathyConnectDiagnostics : IDisposable
{
    private static readonly object Gate = new object();
    private static readonly SocketError[] Known =
    {
        SocketError.ConnectionRefused, SocketError.TimedOut, SocketError.NetworkUnreachable,
        SocketError.HostUnreachable, SocketError.NetworkDown, SocketError.HostNotFound,
        SocketError.NoData, SocketError.TryAgain, SocketError.AccessDenied
    };
    private readonly object client;
    private readonly FieldInfo? receiveThread;
    private readonly List<FieldInfo> subscriptions = new List<FieldInfo>();
    private volatile string? error;
    public string? Error => error;

    public TelepathyConnectDiagnostics(object client)
    {
        this.client = client;
        var type = client.GetType();
        receiveThread = type.GetField("receiveThread", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        var logger = type.Assembly.GetType("Telepathy.Logger");
        if (logger == null || receiveThread == null) return;
        lock (Gate)
        {
            foreach (var field in logger.GetFields(BindingFlags.Static | BindingFlags.Public))
            {
                if (field.FieldType != typeof(Action<string>) || field.IsInitOnly) continue;
                try
                {
                    var current = (Action<string>?)field.GetValue(null);
                    field.SetValue(null, current + Observe);
                    subscriptions.Add(field);
                }
                catch (MemberAccessException) { }
            }
        }
    }

    private void Observe(string line)
    {
        try
        {
            if (line == null || !line.StartsWith("Client Recv: failed to connect", StringComparison.Ordinal)
                || !ReferenceEquals(receiveThread?.GetValue(client), Thread.CurrentThread)) return;
            var start = line.IndexOf("reason=", StringComparison.Ordinal);
            if (start < 0) return;
            // Use the current runtime's localized socket messages, including Chinese Mono/Windows.
            foreach (var code in Known)
            {
                var message = new SocketException((int)code).Message;
                if (message.Length > 0 && line.IndexOf(message, start, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    error = ConnectionErrors.SocketCode(code);
                    return;
                }
            }
        }
        catch (Exception) { /* Optional diagnostics must not interrupt Telepathy's receive loop. */ }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            foreach (var field in subscriptions)
            {
                try
                {
                    var current = (Action<string>?)field.GetValue(null);
                    field.SetValue(null, current - Observe);
                }
                catch (MemberAccessException) { }
            }
            subscriptions.Clear();
        }
    }
}
