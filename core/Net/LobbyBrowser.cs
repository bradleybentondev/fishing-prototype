namespace FishingGame.Core.Net;

/// <summary>
/// Finds lobbies to join. Refresh asks the platform, the answer is decoded from lobby metadata, and Listings holds
/// what passes the filter. Metadata that arrives late (a friend's lobby whose data was still loading) updates the list.
/// Public lobbies are not even requested while LobbyDiscovery.PublicRoomsEnabled is false.
/// </summary>
public sealed class LobbyBrowser : IDisposable
{
    public const double TimeoutSeconds = 10;

    private readonly ILobbyPlatform _platform;
    private readonly string _game;
    private readonly HashSet<ulong> _ids = [];
    private List<LobbyListing> _listings = [];
    private double _age;

    public LobbyBrowser(ILobbyPlatform platform, string game, LobbyCompat compat)
    {
        _platform = platform;
        _game = game;
        Compat = compat;
        Filter = new LobbyFilter { Compatible = compat };
        _platform.LobbyListReceived += OnListReceived;
        _platform.LobbyUpdated += OnLobbyUpdated;
    }

    public LobbyCompat Compat { get; }

    /// <summary>Change it freely; the list is re-filtered at once. Public stays hidden while public rooms are closed.</summary>
    public LobbyFilter Filter
    {
        get => field;
        set
        {
            field = value with { Compatible = Compat };
            Rebuild();
        }
    }

    public bool Busy { get; private set; }

    /// <summary>The lobbies that pass the filter, fullest first.</summary>
    public IReadOnlyList<LobbyListing> Listings => _listings;

    /// <summary>The list or Busy changed.</summary>
    public event Action? Changed;

    /// <summary>Forgets the old results and asks the platform again.</summary>
    public void Refresh()
    {
        _ids.Clear();
        _listings = [];
        _age = 0;
        var filter = Filter;
        bool publicWanted = filter.IncludePublic && filter.PublicRoomsEnabled;
        if (!filter.IncludeFriends && !publicWanted)
        {
            Busy = false;
            Changed?.Invoke();
            return;
        }
        Busy = true;
        Changed?.Invoke();
        _platform.RequestLobbyList(new LobbyQuery(_game, filter.IncludeFriends, publicWanted, filter.Region, filter.RequireSpace));
    }

    public void Tick(double dt)
    {
        if (!Busy) return;
        _age += dt;
        if (_age < TimeoutSeconds) return;
        Busy = false;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _platform.LobbyListReceived -= OnListReceived;
        _platform.LobbyUpdated -= OnLobbyUpdated;
    }

    private void OnListReceived(IReadOnlyList<ulong> ids)
    {
        if (!Busy) return; // an answer nobody asked for, or one that came after the timeout
        _ids.Clear();
        foreach (var id in ids) if (id != 0) _ids.Add(id);
        Busy = false;
        Rebuild();
    }

    private void OnLobbyUpdated(ulong lobbyId)
    {
        if (_ids.Contains(lobbyId)) Rebuild();
    }

    private void Rebuild()
    {
        var found = new List<LobbyListing>();
        foreach (var id in _ids)
        {
            var listing = LobbyListing.Decode(id, key => _platform.GetData(id, key));
            if (listing != null) found.Add(listing);
        }
        _listings = Filter.Apply(found)
            .OrderByDescending(l => l.Players)
            .ThenBy(l => l.Name, StringComparer.Ordinal)
            .ThenBy(l => l.LobbyId)
            .Take(LobbyDiscovery.MaxResults)
            .ToList();
        Changed?.Invoke();
    }
}
