using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace RFactor1VR;

// The password travels separately in the child process environment. Never serialize it in the request or favourites.
internal sealed record Multiplayer(string Address, int Port, string Room, int Players, int Practice, int Qualify,
    int Weather, int Scale, RaceSettings Rules, bool JoinWithCar = false, bool TrackDay = false, CoopRound? Round = null,
    string PlayerName = "Player", string? CarFilter = null, NetworkCar? Assigned = null, bool Diagnostics = false,
    bool AutoLoadCircuit = false)
{
    internal const int NameLimit = 16;
    internal const string NameHint = "Use 1–16 letters (A–Z, a–z) or digits (0–9).";
    internal static bool ValidName(string? name) =>
        name is { Length: > 0 and <= NameLimit } && name.All(char.IsAsciiLetterOrDigit);
    internal const string Secret = "RF1VR_ROOM_PASSWORD";
    internal const int DefaultPort = 34397;
    internal bool Host => Address.Length == 0;
    internal string Endpoint => $"{Address}:{Port}";
    internal bool Assembly => !TrackDay && Practice == 0 && Qualify == 0;
    internal static bool ValidFilter(string? filter) => filter is { Length: > 1 and <= 120 } &&
        Regex.IsMatch(filter, @"\A(?:\|[a-zA-Z0-9_.-]{1,48})+\z");
    internal static string? PrimaryClass(string classes) => RfFilter.WordList(classes).FirstOrDefault(
        word => !word.Equals("NO_AI",StringComparison.OrdinalIgnoreCase) && ValidFilter("|"+word));
    internal static HashSet<int> UdpPorts() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(p => p.Port).ToHashSet();

    internal static (string Host, int Port) ParseAddress(string input)
    {
        var parts = input.Trim().Split(':');
        var port = DefaultPort;
        if (parts.Length > 2 || parts.Length == 2 && (!int.TryParse(parts[1], out port) || port is < 1 or > 65535) ||
            !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            ip.ToString() != parts[0] || ip.GetAddressBytes()[0] is 0 or >= 224)
            throw new IOException("Enter an IPv4 address, optionally followed by the game port, for example 192.168.1.20:34397.");
        return (ip.ToString(), port);
    }

    internal void Validate(string password)
    {
        if (!ValidName(PlayerName)) throw new IOException("Invalid player name. " + NameHint);
        if (password.Length > 15 || password.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-!".Contains(c)))
            throw new IOException("Use up to 15 letters, digits, dots, hyphens, underscores or exclamation marks for the room password.");
        if (CarFilter != null && !ValidFilter(CarFilter)) throw new IOException("Choose valid car classes (up to 120 characters combined).");
        if (!Host) { ParseAddress(Endpoint); return; }
        if (!Regex.IsMatch(Room, @"\A[A-Za-z0-9][A-Za-z0-9 ._()-]{0,25}\z"))
            throw new IOException("Use 1–26 letters, digits, spaces, dots, brackets, hyphens or underscores for the room name. Begin with a letter or digit.");
        if (Port is < 1125 or > 65526 || Players is < 2 or > 104 || Practice is < 0 or > 165 ||
            Qualify is < 0 or > 165 || Weather < (Host ? 0 : -1) || Weather > 4 || Scale is < 0 or > 60 || Rules is not { Valid: true, Opponents: >= 0 and <= 32, Laps: > 0, StartTime: >= 0 })
            throw new IOException("Check the multiplayer session settings.");
        if (Players + Rules.Opponents > 104) throw new IOException("Choose at most 104 drivers including AI.");
        if (TrackDay && (Practice != 165 || Qualify != 0)) throw new IOException("Track Day requires practice only.");
    }

    // Both clients follow the simulation clock, including late joins and time
    // acceleration. Native servers and direct IP have no launcher weather (-1).
    internal DepthSettings RaceSky(DepthSettings local) => local with {
        VisualTime = -1,
        Weather = Weather switch { 0 => 1, 1 or 2 => 3, 3 => 7, 4 => 4, _ => 0 },
        LayeredSky = Weather > 0, Scattering = 55, CloudShadows = Weather > 0 ? 20 : 0,
        CloudCoverage = 100, CloudDensity = 100, CloudAltitude = 100, CloudWind = 100
    };

    internal Dictionary<string,string> PlayerKeys()
    {
        if (!Host) return [];
        var keys = Rules.Changes(new()).ToDictionary(p => p.Key.Replace("QUICK ", "MULTI "), p => p.Value);
        if (CarFilter != null) keys["MULTI Allowed Vehicles"] = CarFilter;
        keys["MULTI Weather"] = Weather.ToString();
        keys["MULTI RaceTimeScale"] = Scale.ToString();
        keys["QualifyingStartingTime"] = keys["WarmupStartingTime"] = keys["Practice1StartingTime"] = Rules.StartTime!.Value.ToString();
        keys["Run Practice1"] = Practice > 0 ? "1" : "0";
        foreach (var n in new[] {2,3,4}) keys["Run Practice" + n] = "0";
        keys["Run Qualify"] = Qualify > 0 ? "1" : "0";
        keys["Run Warmup"] = Assembly ? "1" : "0";
        return keys;
    }

    internal void StageClassic(SessionJournal journal)
    {
        var relative = Path.Combine("UserData", journal.Profile, "Multiplayer.ini");
        var path = SessionJournal.CheckRelative(journal.Game, relative);
        if (!File.Exists(path)) throw new IOException("Start rFactor once with this profile to create Multiplayer.ini.");
        var file = GameTextFile.Load(path);
        void Set(string key, int value)
        {
            var original = file.Get(key) ?? throw new IOException($"Multiplayer.ini is missing {key}.");
            var text = value.ToString();
            if (original == text) return;
            if (!file.Set(key, text)) throw new IOException($"Could not set {key} in Multiplayer.ini.");
            journal.Keys.Add(new JournalKey(relative, key, original, text));
        }
        Set("Multiplayer Enum Type", 0);
        Set("Spectator Mode", 0);
        // Otherwise late joins can remain TEMP cars until the local driver returns to the garage.
        if (file.Get("Delay Vehicle Graphics") != null) Set("Delay Vehicle Graphics", 0);
        Set("Request Autodownloads", 0);
        Set("Auto Join Chat Server", 0);
        Set("Buddy List Announce", 0);
        Set("RaceCast Auto Login", 0);
        journal.Save();
        SafeFiles.WriteAtomically(path, file.ToBytes());
    }

    internal void ClassicArguments(ProcessStartInfo start, string password)
    {
        Validate(password);
        start.Environment.Remove(Secret);
        var args = start.ArgumentList;
        // NetComm asks the query socket for the game address before it sends its join request.
        if (Port <= 100) throw new IOException("Choose a game port above 100 for original rFactor.");
        args.Add("+name");
        args.Add(PlayerName);
        args.Add("+connect");
        args.Add($"{(Host ? "127.0.0.1" : Address)}:{Port - 100}");
        if (password.Length > 0) { args.Add("+password"); args.Add(password); }
    }

    // The original NetComm parser requires literal quotes even on a single-word password.
    internal static void QuoteClassicPassword(ProcessStartInfo start)
    {
        var args = start.ArgumentList;
        var index = args.IndexOf("+password");
        start.Arguments = string.Join(" ", args.Select((s,i) =>
            i == index + 1 || i == 1 || s.Contains(' ') ? $"\"{s}\"" : s));
        args.Clear();
    }

    // The engine embeds its actual protocol and simulation hash. Keep the native handshake authoritative.
    internal static string OpenIdentity(string engine, bool requireClasses = false)
    {
        using var file = File.OpenRead(engine);
        var buffer = new byte[65536];
        var used = 0;
        int n;
        string? identity = null;
        bool supportsClasses = false;
        while ((n = file.Read(buffer, used, buffer.Length - used)) > 0)
        {
            var block = buffer.AsSpan(0, used + n);
            supportsClasses |= block.IndexOf("RF1VRClasses"u8) >= 0;
            int i = block.IndexOf("rf1vr-mp/1/"u8);
            if (i >= 0 && block.Length - i >= 80)
            {
                var match = Regex.Match(Encoding.ASCII.GetString(block.Slice(i,80)), @"^rf1vr-mp/1/(\d{1,3}/[a-f0-9]{64})");
                if (match.Success) identity = "Vulkan/" + match.Groups[1].Value;
            }
            if (identity != null && (!requireClasses || supportsClasses)) return identity;
            used = Math.Min(79, block.Length);
            block[^used..].CopyTo(buffer);
        }
        if (identity != null) throw new IOException("This engine cannot enforce car classes. Choose the updated bundled engine on Quick drive.");
        throw new IOException("Multiplayer needs the updated rFactor 1 VR build of rfpc.exe. Choose it on Quick drive.");
    }
}

// Only local catalog values may reach the game. Never use a remote path as a launch argument.
internal sealed record NetworkCar(string Series, string Car, string Track);
