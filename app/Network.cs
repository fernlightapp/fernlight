// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Fernlight;

/// <summary>What can stop a phone from finding this PC.</summary>
static class Network
{
    public const string FirewallArgument = "--allow-firewall";
    const int Private = 2, Public = 4;  // Windows Firewall's profile numbers; 1 is a company domain

    public enum Fix { None, NetworkSettings, Firewall, Restart }
    public sealed record Result(bool Good, string Title, string Detail, Fix Fix = Fix.None);

    /// <summary>Development only: a file with the addresses to believe in, to test losing the network.</summary>
    internal static readonly string? Pretend = App.Testing ? Environment.GetEnvironmentVariable("FERNLIGHT_NETWORK") : null;

    /// <summary>This PC's addresses on networks that lead somewhere; empty when offline.</summary>
    public static List<IPAddress> Addresses() => Pretend != null ? [.. (File.Exists(Pretend) ? File.ReadAllText(Pretend) : "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(IPAddress.Parse)] : [.. Connected()
        .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
        .SelectMany(p => p.UnicastAddresses).Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork)];

    static IEnumerable<IPInterfaceProperties> Connected() => Adapters().Select(a => a.GetIPProperties());

    static IEnumerable<NetworkInterface> Adapters() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(a => a.OperationalStatus == OperationalStatus.Up && a.NetworkInterfaceType != NetworkInterfaceType.Loopback);

    /// <summary>Runs every check. Takes a few seconds, so call it off the window's thread.</summary>
    public static List<Result> Check(string name)
    {
        var results = new List<Result>();
        var addresses = Addresses();
        if (addresses.Count == 0)
            return [new(false, "This PC isn't on a network", "Connect it to the same router as your iPhone, by cable or Wi-Fi.", Fix.NetworkSettings)];
        var reached = addresses.FirstOrDefault(a => Answers(a, name));
        results.Add(new(true, "Connected to your network", $"This PC's address is {reached ?? addresses[0]}."));

        try
        {
            var (isPublic, allowed, blocked) = ReadFirewall();
            var open = PublicNetworks();
            results.Add(isPublic || open.Count > 0
                ? new(false, open.Count > 0 ? $"Windows treats {string.Join(" and ", open)} as public" : "Windows treats this network as public", "That hides this PC from your iPhone. If this is your home network, open its settings and choose Private.", Fix.NetworkSettings)
                : new(true, "This network is private", "Devices on it may find each other."));
            results.Add(blocked ? new(false, "Windows Firewall blocks Fernlight", "Allow it on private networks. Windows asks for permission first.", Fix.Firewall)
                : allowed ? new(true, "Windows Firewall lets Fernlight through", "Only on private networks.")
                : new(false, "Windows Firewall doesn't know Fernlight yet", "Allow it on private networks. Windows asks for permission first.", Fix.Firewall));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            results.Add(new(false, "Couldn't read Windows Firewall", "If you use another firewall, allow Fernlight there."));
        }

        string? vpn = Adapters().Select(a => $"{a.Name} {a.Description}").FirstOrDefault(IsVpn);
        results.Add(vpn == null ? new(true, "No VPN is in the way", "None is running on this PC.")
            : new(false, "A VPN is running", "Some VPNs hide this PC from your iPhone. Turn it off and try again."));

        results.Add(reached != null ? new(true, "Fernlight answers when it's called", $"It's listed as {name}.")
            : new(false, "Fernlight isn't answering", "Restarting its receiver usually helps.", Fix.Restart));
        return results;
    }

    static bool IsVpn(string adapter) => new[] { "vpn", "wireguard", "wintun", "tap-windows", "nordlynx", "tailscale", "zerotier", "anyconnect", "fortinet", "mullvad", "surfshark", "ppp" }
        .Any(word => adapter.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>The start of Windows' own interface. Its adapter id can't be read through dynamic.</summary>
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B")]
    [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsDual)]
    interface INetworkConnection
    {
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IDispatch)] object GetNetwork();
        void IsConnectedToInternet();
        void IsConnected();
        void GetConnectivity();
        void GetConnectionId();
        Guid GetAdapterId();
    }

    /// <summary>
    /// The networks this PC uses that Windows treats as public. With two connections, only one of them may be.
    /// VPNs don't count: they usually are public, and phones don't come in that way.
    /// </summary>
    static List<string> PublicNetworks()
    {
        if (App.Testing && Environment.GetEnvironmentVariable("FERNLIGHT_PUBLIC") is { Length: > 0 } pretend) return [.. pretend.Split('|')];
        var found = new List<string>();
        try
        {
            var home = Adapters().Where(a => !IsVpn($"{a.Name} {a.Description}") && a.GetIPProperties().GatewayAddresses.Count > 0)
                .Select(a => Guid.TryParse(a.Id, out var id) ? id : Guid.Empty).ToHashSet();
            dynamic manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: true)!)!;
            foreach (object item in manager.GetNetworkConnections())
            {
                var connection = (INetworkConnection)item;
                if (!home.Contains(connection.GetAdapterId())) continue;
                dynamic network = connection.GetNetwork();
                if ((int)network.GetCategory() == 0) found.Add($"\"{(string)network.GetName()}\"");
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or ArgumentException) { }
        return [.. found.Distinct()];
    }

    static (bool Public, bool Allowed, bool Blocked) ReadFirewall()
    {
        dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;
        int current = policy.CurrentProfileTypes;
        bool isPublic = (current & ~Public) == 0;
        int profile = isPublic ? Private : current & ~Public;
        bool tcp = false, udp = false, blocked = false;
        foreach (dynamic rule in policy.Rules)
        {
            if (rule.ApplicationName is not string path || !string.Equals(Environment.ExpandEnvironmentVariables(path), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
            if (!rule.Enabled || rule.Direction != 1 || (rule.Profiles & profile) == 0) continue;
            if (rule.Action == 0) blocked = true;
            else
            {
                int protocol = rule.Protocol;
                tcp |= protocol is 6 or 256;
                udp |= protocol is 17 or 256;
            }
        }
        bool on = Enumerable.Range(0, 3).Select(i => 1 << i).Any(p => (profile & p) != 0 && (bool)policy.FirewallEnabled[p]);
        return (isPublic, !on || (tcp && udp), on && blocked);
    }

    /// <summary>Asks the network for AirPlay receivers, as a phone does, and looks for our own reply.</summary>
    static bool Answers(IPAddress address, string name)
    {
        byte[] wanted = Encoding.UTF8.GetBytes(name);
        byte[] question = [0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 8, .. "_airplay"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0, 12, 0, 1];
        try
        {
            using var socket = new UdpClient(new IPEndPoint(address, 0));
            socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
            socket.Client.ReceiveTimeout = 700;
            for (int i = 0; i < 3; i++)
            {
                socket.Send(question, question.Length, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                var until = DateTime.UtcNow.AddMilliseconds(700);
                try
                {
                    while (DateTime.UtcNow < until)
                    {
                        IPEndPoint? from = null;
                        if (socket.Receive(ref from).AsSpan().IndexOf(wanted) >= 0 && from!.Address.Equals(address)) return true;
                    }
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut) { }
            }
        }
        catch (SocketException) { }
        return false;
    }

    // ---- repairs ----

    public static void OpenNetworkSettings() => Process.Start(new ProcessStartInfo("ms-settings:network") { UseShellExecute = true })?.Dispose();

    /// <summary>Starts Fernlight once more as administrator, only to change the firewall. False if the user said no.</summary>
    public static async Task<bool> AllowFirewallAsync()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, FirewallArgument) { UseShellExecute = true, Verb = "runas" });
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }  // the user said no to Windows' question
    }

    /// <summary>The administrator's part: replaces every incoming rule for this program with one for private networks.</summary>
    public static int WriteFirewallRule()
    {
        string program = "program=" + Environment.ProcessPath;
        Netsh("delete", "rule", "name=all", "dir=in", program);  // fails when there are none, which is fine
        return Netsh("add", "rule", "name=Fernlight", "dir=in", "action=allow", program, "enable=yes", "profile=private,domain");
    }

    static int Netsh(params string[] arguments)
    {
        var start = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "netsh.exe")) { CreateNoWindow = true };
        foreach (string a in (string[])["advfirewall", "firewall", .. arguments]) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.WaitForExit();
        return p.ExitCode;
    }
}
