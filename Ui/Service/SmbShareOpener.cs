using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Shawn.Utils;

namespace Lemora.Service
{
    /// <summary>
    /// "Open shared folders": connects Windows to \\host with the saved credentials (like "net use", but the password goes straight to
    /// Windows: no command line, nothing in the Windows Credential Manager) and opens \\host in Explorer. The connections made here are
    /// removed when Lemora closes. Only the address as saved is used (no name -> IP cache: wrong PC in large companies).
    /// </summary>
    public static class SmbShareOpener
    {
        public enum Result { Opened, NotReachable, BadCredentials, OtherUserConnected, Failed }

        private static readonly HashSet<string> Ours = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Host from a saved address: "192.168.1.50", "nas:5001", "https://nas.local:5001/web" -> "nas.local"; null if there is none</summary>
        public static string? HostFrom(string? address)
        {
            var s = address?.Trim() ?? "";
            if (s.Length == 0) return null;
            if (s.StartsWith(@"\\")) s = s.TrimStart('\\').Split('\\')[0];
            if (!s.Contains("://")) s = "http://" + s;   // a known scheme: with an unknown one Uri does not split host and port
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host)) return null;
            return u.HostNameType == UriHostNameType.IPv6 ? u.Host.Trim('[', ']') : u.Host;
        }

        /// <summary>"DOMAIN\user", or the user name as is when it already has a domain (or there is no domain)</summary>
        public static string UserWithDomain(string? user, string? domain)
        {
            user = user?.Trim() ?? "";
            domain = domain?.Trim() ?? "";
            return user.Length == 0 || domain.Length == 0 || user.Contains('\\') || user.Contains('@') ? user : $"{domain}\\{user}";
        }

        /// <summary>true if the SMB port (445) answers within the time limit</summary>
        public static async Task<bool> IsReachableAsync(string host, int timeoutMs = 1500)
        {
            try
            {
                using var c = new TcpClient();
                var t = c.ConnectAsync(host, 445);
                return await Task.WhenAny(t, Task.Delay(timeoutMs)) == t && c.Connected;
            }
            catch { return false; }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, Task<bool> Probe)> Probes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Like <see cref="IsReachableAsync"/> but the answer is reused for a minute (lists ask for many rows; VPN can change it)</summary>
        public static Task<bool> IsReachableCachedAsync(string host)
        {
            var now = DateTime.UtcNow;
            if (Probes.TryGetValue(host, out var p) && now - p.At < TimeSpan.FromMinutes(1)) return p.Probe;
            var t = IsReachableAsync(host);
            Probes[host] = (now, t);
            return t;
        }

        /// <summary>First of the addresses (device with more network cards) where SMB answers; null if none</summary>
        public static async Task<string?> FirstReachableHostAsync(IEnumerable<string> addresses)
        {
            foreach (var addr in addresses)
            {
                var host = HostFrom(addr);
                if (host != null && await IsReachableCachedAsync(host)) return host;
            }
            return null;
        }

        /// <summary>Connects and opens Explorer. disconnectOthers: on "another user is already connected" first removes those connections</summary>
        public static async Task<Result> OpenAsync(string host, string user, string password, bool disconnectOthers = false)
        {
            if (!await IsReachableAsync(host)) return Result.NotReachable;
            var remote = $@"\\{host}\IPC$";
            var rc = await Task.Run(() => Add(remote, user, password));
            if (rc == ERROR_SESSION_CREDENTIAL_CONFLICT && disconnectOthers)
            {
                await Task.Run(() => { foreach (var n in ConnectionsTo(host)) WNetCancelConnection2(n, 0, true); });
                rc = await Task.Run(() => Add(remote, user, password));
            }
            switch (rc)
            {
                case 0:
                    lock (Ours) Ours.Add(remote);
                    Process.Start(new ProcessStartInfo("explorer.exe", $@"\\{host}") { UseShellExecute = true });
                    return Result.Opened;
                case ERROR_SESSION_CREDENTIAL_CONFLICT: return Result.OtherUserConnected;
                case ERROR_LOGON_FAILURE or ERROR_ACCESS_DENIED or ERROR_INVALID_PASSWORD or ERROR_ACCOUNT_RESTRICTION:
                    return Result.BadCredentials;
                default:
                    SimpleLogHelper.Warning($"SMB {host}: WNetAddConnection2 = {rc}");
                    return Result.Failed;
            }
        }

        private static string T(string key) => Lemora.Setup.SetupText.T(key);

        /// <summary>
        /// Button flow: busy notification, connection, "another user already connected" question, result message.
        /// notify(text, error): where messages go (default the main window notifications). Empty user = current Windows user
        /// </summary>
        /// <param name="nativeQuestion">Windows question box instead of Lemora's (from the browser extension Lemora may be in the tray)</param>
        public static async Task OpenUiAsync(string? address, string? user, string? domain, string? password, Action<string, bool>? notify = null, bool nativeQuestion = false)
        {
            notify ??= (t, err) => ToastService.Show(t, err ? ToastKind.Error : ToastKind.Success);
            var host = HostFrom(address);
            if (host == null) { notify(T("smb_no_address"), true); return; }
            var who = UserWithDomain(user, domain);
            var pwd = password ?? "";
            Result r;
            var hideBusy = ToastService.ShowBusy(string.Format(T("smb_busy"), host));
            try { r = await OpenAsync(host, who, pwd); }
            finally { hideBusy(); }
            if (r == Result.OtherUserConnected
                && Lemora.Utils.MessageBoxHelper.Confirm(string.Format(T("smb_conflict"), host, who.Length > 0 ? who : Environment.UserName),
                    T("smb_conflict_yes"), IoC.Translate("Cancel"), T("smb_open"), useNativeBox: nativeQuestion))
                r = await OpenAsync(host, who, pwd, disconnectOthers: true);
            switch (r)
            {
                case Result.Opened: break;
                case Result.NotReachable: notify(string.Format(T("smb_unreachable"), host), true); break;
                case Result.BadCredentials: notify(string.Format(T("smb_bad_creds"), host), true); break;
                case Result.OtherUserConnected: break;   // the user chose not to disconnect
                default: notify(string.Format(T("smb_failed"), host), true); break;
            }
        }

        /// <summary>
        /// RDP connection: same user as the connection (folder credential or local user, chosen like UserResolver does when connecting).
        /// inSession = the copy of an open session: user and password are already the ones it connected with
        /// </summary>
        public static Task OpenForServerAsync(Lemora.Model.Protocol.RDP server, bool inSession = false)
        {
            var r = (Lemora.Model.Protocol.RDP)server.Clone();
            r.DecryptToConnectLevel();
            if (!inSession || string.IsNullOrEmpty(r.Password))
            {
                var c = UserResolver.Default(r, UserResolver.GetCandidates(r));
                if (c != null) UserResolver.Apply(r, c);
            }
            return OpenUiAsync(r.Address, r.UserName, r.Domain, r.Password);
        }

        /// <summary>On exit: removes the connections opened by Lemora</summary>
        public static void DisconnectAll()
        {
            string[] list;
            lock (Ours) { list = new string[Ours.Count]; Ours.CopyTo(list); Ours.Clear(); }
            foreach (var n in list) WNetCancelConnection2(n, 0, true);
        }

        private static int Add(string remote, string user, string password)
        {
            var nr = new NETRESOURCE { dwType = RESOURCETYPE_ANY, lpRemoteName = remote };
            // no user: Windows uses the current user (as when typing \\host by hand)
            return string.IsNullOrEmpty(user) ? WNetAddConnection2(nr, null, null, CONNECT_TEMPORARY) : WNetAddConnection2(nr, password, user, CONNECT_TEMPORARY);
        }

        /// <summary>Names of the current connections to \\host (any share), to remove them on a credential conflict</summary>
        private static List<string> ConnectionsTo(string host)
        {
            var found = new List<string>();
            if (WNetOpenEnum(RESOURCE_CONNECTED, RESOURCETYPE_ANY, 0, IntPtr.Zero, out var h) != 0) return found;
            var buf = Marshal.AllocHGlobal(16384);
            try
            {
                while (true)
                {
                    int count = -1, size = 16384;
                    if (WNetEnumResource(h, ref count, buf, ref size) != 0) break;
                    for (var i = 0; i < count; i++)
                    {
                        var r = Marshal.PtrToStructure<NETRESOURCE>(buf + i * Marshal.SizeOf<NETRESOURCE>());
                        var name = r?.lpRemoteName ?? "";
                        if (name.StartsWith($@"\\{host}\", StringComparison.OrdinalIgnoreCase) || name.Equals($@"\\{host}", StringComparison.OrdinalIgnoreCase))
                            found.Add(string.IsNullOrEmpty(r!.lpLocalName) ? name : r.lpLocalName);
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); WNetCloseEnum(h); }
            return found;
        }

        private const int RESOURCETYPE_ANY = 0, RESOURCE_CONNECTED = 1, CONNECT_TEMPORARY = 4;
        private const int ERROR_ACCESS_DENIED = 5, ERROR_INVALID_PASSWORD = 86, ERROR_SESSION_CREDENTIAL_CONFLICT = 1219,
            ERROR_LOGON_FAILURE = 1326, ERROR_ACCOUNT_RESTRICTION = 1327;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private class NETRESOURCE
        {
            public int dwScope, dwType, dwDisplayType, dwUsage;
            public string? lpLocalName, lpRemoteName, lpComment, lpProvider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetAddConnection2(NETRESOURCE nr, string? password, string? user, int flags);
        [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetCancelConnection2(string name, int flags, bool force);
        [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetOpenEnum(int scope, int type, int usage, IntPtr nr, out IntPtr handle);
        [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetEnumResource(IntPtr handle, ref int count, IntPtr buffer, ref int size);
        [DllImport("mpr.dll")] private static extern int WNetCloseEnum(IntPtr handle);
    }
}
