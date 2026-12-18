using System;
using System.Collections.Generic;
using System.Linq;
using Lemora.Utils;

namespace Lemora.View.Launcher;

public class QuickConnectionItem
{
    public string Protocol { get; set; }= "";
    public string Host { get; set; } = "";
    public string Misc { get; set; } = "";
    /// <summary>last use, to sort the Home history</summary>
    public DateTime LastTime { get; set; } = DateTime.MinValue;
    /// <summary>true if the connection is among the Home favorites (even if it is not a saved server)</summary>
    public bool IsFavorite { get; set; }

    /// <summary>
    /// the other users remembered for this address (same encrypted format as <see cref="Misc"/>, which stays the last one used).
    /// With at least one here the connection asks which user to use ("Chiedi sempre"), as a saved connection with several users
    /// </summary>
    public List<string> OtherUsers { get; set; } = new();

    private const string separator = "[:`*_^_*`:]";
    private static string Pack(string username, string password, string privateKeyPath)
        => DataVault.EncryptOnce($"{username}{separator}{password}{separator}{privateKeyPath}{separator}{DateTime.Now.Millisecond}");

    private static (string, string, string) Unpack(string misc)
    {
        var parts = DataVault.DecryptOrReturnOriginalString(misc).Split(new[] { separator }, StringSplitOptions.None);
        return parts.Length == 4 ? (parts[0], parts[1], parts[2]) : ("", "", "");
    }

    public void SetUserPassword(string username, string password, string privateKeyPath)
    {
        Misc = Pack(username, password, privateKeyPath);
    }

    /// <summary>every remembered user: the last one used first, then the others (only those with a user name)</summary>
    public List<(string username, string password, string privateKeyPath)> GetAllUsers()
    {
        var all = new List<(string, string, string)>();
        var current = GetUserPassword();
        if (!string.IsNullOrEmpty(current.username)) all.Add(current);
        foreach (var m in OtherUsers)
        {
            var u = Unpack(m);
            if (!string.IsNullOrEmpty(u.Item1) && all.All(x => !string.Equals(x.Item1, u.Item1, StringComparison.OrdinalIgnoreCase))) all.Add(u);
        }
        return all;
    }

    /// <summary>
    /// remembers a user that connected successfully: it becomes the last one used; the previous one (another user) moves among the others.
    /// The same user with a new password replaces the old one
    /// </summary>
    public void AddOrPromoteUser(string username, string password, string privateKeyPath)
    {
        var others = GetAllUsers().Where(x => !string.Equals(x.username, username, StringComparison.OrdinalIgnoreCase)).ToList();
        SetUserPassword(username, password, privateKeyPath);
        OtherUsers = others.Select(x => Pack(x.username, x.password, x.privateKeyPath)).ToList();
    }

    /// <summary>forgets one user (rejected by the server); the next one becomes the last used</summary>
    public void RemoveUser(string username)
    {
        var rest = GetAllUsers().Where(x => !string.Equals(x.username, username, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rest.Count == 0) SetUserPassword("", "", "");
        else SetUserPassword(rest[0].username, rest[0].password, rest[0].privateKeyPath);
        OtherUsers = rest.Skip(1).Select(x => Pack(x.username, x.password, x.privateKeyPath)).ToList();
    }

    // decryption is slow (~10 ms): Home asks for it for every row on every rebuild, so the last result is cached
    private string? _cachedMisc;
    private (string, string, string) _cached;

    public (string username, string password, string privateKeyPath) GetUserPassword()
    {
        var misc = Misc;
        if (_cachedMisc == misc) return _cached;
        _cached = Unpack(misc);
        _cachedMisc = misc;
        return _cached;
    }
}