// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Fernlight;

/// <summary>
/// Presses play, pause and skip on the phone (Apple's DACP protocol). The phone names its remote-control
/// service after an id it sent us; we look that name up on the network and send commands with its token.
/// </summary>
sealed class PhoneRemote(IPEndPoint? mdns = null)
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
    { Timeout = TimeSpan.FromSeconds(3) };

    readonly SemaphoreSlim _gate = new(1, 1);
    string _id = "", _token = "";
    IPEndPoint? _phone;

    /// <summary>Takes the id and token from a new connection. Anything malformed is ignored.</summary>
    public void Use(string id, string token)
    {
        if (id.Length is 0 or > 16 || !id.All(char.IsAsciiHexDigit) || token.Length is 0 or > 20 || !token.All(char.IsAsciiDigit)) return;
        (_id, _token, _phone) = (id, token, null);
        _ = FindSoonAsync();  // so the first button press, or closing the app, doesn't have to wait
    }

    async Task FindSoonAsync()
    {
        await _gate.WaitAsync();
        try { _phone ??= await FindAsync(_id); }
        finally { _gate.Release(); }
    }

    /// <summary>Returns whether the phone accepted the command.</summary>
    public async Task<bool> SendAsync(string command)
    {
        await _gate.WaitAsync();
        try
        {
            if (_id == "") return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                _phone ??= await FindAsync(_id);
                if (_phone == null) return false;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{_phone}/ctrl-int/1/{command}");
                    request.Headers.Add("Active-Remote", _token);
                    using var response = await Http.SendAsync(request);
                    return response.IsSuccessStatusCode;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
                {
                    _phone = null;  // the phone may have moved to another port: look again, once
                }
            }
            return false;
        }
        finally { _gate.Release(); }
    }

    async Task<IPEndPoint?> FindAsync(string id)
    {
        byte[][] questions = new[] { id, id.PadLeft(16, '0') }.Distinct().Select(n => Question($"iTunes_Ctrl_{n}")).ToArray();
        // Ask on every network: with a VPN or virtual adapter, Windows may otherwise pick the wrong one.
        IPAddress[] from = mdns != null ? [IPAddress.Any] : LocalAddresses();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var searches = from.Select(a => AskAsync(a, questions, timeout.Token)).ToList();
        while (searches.Count > 0)
        {
            var done = await Task.WhenAny(searches);
            searches.Remove(done);
            if (await done is not { } phone) continue;
            timeout.Cancel();
            await Task.WhenAll(searches);
            return phone;
        }
        return null;
    }

    static IPAddress[] LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();

    async Task<IPEndPoint?> AskAsync(IPAddress from, byte[][] questions, CancellationToken stop)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(from, 0));
            if (mdns == null)
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, from.GetAddressBytes());
            var target = mdns ?? new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            while (true)
            {
                foreach (var q in questions) await udp.SendAsync(q, target, stop);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                wait.CancelAfter(1000);
                try
                {
                    while (true)
                    {
                        var reply = await udp.ReceiveAsync(wait.Token);
                        if (FindPort(reply.Buffer) is { } port) return new IPEndPoint(reply.RemoteEndPoint.Address, port);
                    }
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }  // no answer yet: ask again
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException) { return null; }
    }

    static byte[] Question(string instance)
    {
        var q = new List<byte> { 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (string label in new[] { instance, "_dacp", "_tcp", "local" })
        {
            q.Add((byte)label.Length);
            q.AddRange(Encoding.ASCII.GetBytes(label));
        }
        q.AddRange([0, 0, 33, 0, 1]);  // end of name, type SRV, class IN
        return [.. q];
    }

    /// <summary>The port from the first SRV record in a DNS reply, or null.</summary>
    internal static int? FindPort(byte[] m)
    {
        try
        {
            int Word(int i) => m[i] << 8 | m[i + 1];
            int SkipName(int i)
            {
                while (m[i] != 0)
                {
                    if ((m[i] & 0xc0) == 0xc0) return i + 2;
                    i += m[i] + 1;
                }
                return i + 1;
            }
            int at = 12;
            for (int i = Word(4); i > 0; i--) at = SkipName(at) + 4;
            for (int i = Word(6); i > 0; i--)
            {
                at = SkipName(at);
                if (Word(at) == 33 && Word(at + 14) is > 0 and var port) return port;
                at += 10 + Word(at + 8);
            }
        }
        catch (IndexOutOfRangeException) { }  // cut short or not DNS at all
        return null;
    }
}
