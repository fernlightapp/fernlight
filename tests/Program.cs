// SPDX-License-Identifier: GPL-3.0-or-later
// Tests the phone remote against a pretend phone on this PC (loopback only).
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Fernlight;

int failed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failed++;
}

using var phone = new FakePhone();
if (args is ["--phone", var log])  // stay running so the app can be tested against it; writes what it hears to a file
{
    File.WriteAllText(log, $"port {phone.Mdns.Port}\n");
    for (int seen = 0, i = 0; i < 1200; i++, await Task.Delay(50))
        for (; seen < phone.Requests.Count; seen++) File.AppendAllText(log, phone.Requests[seen].Split('\r')[0] + "\n");
    return 0;
}
var remote = new PhoneRemote(phone.Mdns);
Check(!await remote.SendAsync("pause"), "does nothing before a phone connects");

remote.Use("AB12\r\nX: y", "123");
remote.Use("AB12", "12 3");
Check(!await remote.SendAsync("pause") && phone.Requests.Count == 0, "ignores a malformed id or token");

remote.Use("AB12", "987654");
Check(await remote.SendAsync("pause"), "finds the phone and pauses");
Check(phone.Requests[^1].StartsWith("GET /ctrl-int/1/pause HTTP/1.1") && phone.Requests[^1].Contains("Active-Remote: 987654"), "sends the right command and token");
Check(phone.Lookups.Any(n => n.Contains("iTunes_Ctrl_AB12")) && phone.Lookups.Any(n => n.Contains("iTunes_Ctrl_000000000000AB12")), "looks for both spellings of the id");

int lookups = phone.Lookups.Count;
Check(await remote.SendAsync("nextitem") && phone.Lookups.Count == lookups, "remembers where the phone is");

phone.MovePort();
Check(await remote.SendAsync("play"), "finds the phone again after it moves");

phone.Status = "403 Forbidden";
Check(!await remote.SendAsync("play"), "reports a refusal");

phone.Silent = true;
phone.MovePort();
var watch = Stopwatch.StartNew();
Check(!await remote.SendAsync("play") && watch.Elapsed < TimeSpan.FromSeconds(8), $"gives up when the phone is gone ({watch.Elapsed.TotalSeconds:0.0} s)");

var random = new Random(1);
bool safe = true;
for (int i = 0; i < 20000; i++)
{
    var junk = new byte[random.Next(0, 80)];
    random.NextBytes(junk);
    if (junk.Length > 8) junk[4] = junk[6] = 0;
    try { PhoneRemote.FindPort(junk); } catch { safe = false; }
}
Check(safe, "survives 20,000 damaged replies");
Console.WriteLine($"{failed} failed");
return failed;

sealed class FakePhone : IDisposable
{
    readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    TcpListener _http = null!;
    public readonly List<string> Requests = [], Lookups = [];
    public volatile string Status = "200 OK";
    public volatile bool Silent;
    public IPEndPoint Mdns => (IPEndPoint)_udp.Client.LocalEndPoint!;

    public FakePhone()
    {
        MovePort();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var q = await _udp.ReceiveAsync();
                lock (Lookups) Lookups.Add(Encoding.ASCII.GetString(q.Buffer));
                if (Silent) continue;
                int port = ((IPEndPoint)_http.LocalEndpoint).Port;
                byte[] a = [.. q.Buffer, 0xc0, 12, 0, 33, 0, 1, 0, 0, 0, 120, 0, 8, 0, 0, 0, 0, (byte)(port >> 8), (byte)port, 0xc0, 12];
                a[2] = 0x84;
                a[7] = 1;
                await _udp.SendAsync(a, q.RemoteEndPoint);
            }
        });
    }

    public void MovePort()
    {
        _http?.Stop();
        var http = _http = new TcpListener(IPAddress.Loopback, 0);
        http.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var c = await http.AcceptTcpClientAsync();
                var b = new byte[2048];
                int n = await c.GetStream().ReadAsync(b);
                Requests.Add(Encoding.ASCII.GetString(b, 0, n));
                await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {Status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            }
        });
    }

    public void Dispose() { _udp.Dispose(); _http.Stop(); }
}
