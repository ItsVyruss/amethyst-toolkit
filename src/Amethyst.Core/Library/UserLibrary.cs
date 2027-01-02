using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Library;

/// <summary>A named list of items. It holds ids only: the settings themselves stay defined in one place.</summary>
public sealed class LibraryCollection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Items { get; set; } = [];
}

public sealed record RecentItem(string Id, DateTime Used);

/// <summary>Favorites, collections, recently used items and searches. Kept in library.json in the data folder; nothing in it changes the PC.</summary>
public sealed class UserLibrary
{
    public const int MaxRecent = 20, MaxSearches = 8, MaxPages = 8, MaxName = 60;

    public int Schema { get; set; } = 1;
    public List<string> Favorites { get; set; } = [];
    public List<LibraryCollection> Collections { get; set; } = [];
    public List<RecentItem> Recent { get; set; } = [];
    public List<string> Searches { get; set; } = [];
    /// <summary>Keys of the pages opened last, newest first.</summary>
    public List<string> Pages { get; set; } = [];
    /// <summary>When each profile was last applied from the Profiles page, by profile id.</summary>
    public Dictionary<string, DateTime> ProfilesApplied { get; set; } = [];

    private static UserLibrary? _current;
    private static string? _loadedFrom;
    private static string FilePath => Path.Combine(AppPaths.DataRoot, "library.json");

    public static UserLibrary Current
    {
        get
        {
            if (_current != null && _loadedFrom == FilePath) return _current;
            _loadedFrom = FilePath;
            UserLibrary l;
            try { l = Json.LoadStored<UserLibrary>(FilePath) ?? new(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Favorites and collections couldn't be read, so changes to them aren't saved this time", ex);
                l = new() { _standIn = true };
            }
            // A hand-edited or damaged file must not take the app down.
            l.Favorites ??= []; l.Collections ??= []; l.Recent ??= []; l.Searches ??= []; l.Pages ??= []; l.ProfilesApplied ??= [];
            l.Favorites.RemoveAll(string.IsNullOrEmpty);
            l.Collections.RemoveAll(c => c is not { Id.Length: > 0, Name.Length: > 0, Items: not null });
            l.Recent.RemoveAll(r => r is not { Id.Length: > 0 });
            return _current = l;
        }
    }

    /// <summary>Raised after a change, so an open list can update its stars and counts.</summary>
    public static event Action? Changed;

    /// <summary>The file is there but couldn't be read, so this empty one must not replace it.</summary>
    private bool _standIn;

    private void Save(bool notify = true)
    {
        try { if (!_standIn) Json.Save(FilePath, this); }
        catch (Exception ex) { Log.Warn("Library couldn't be saved: " + ex.Message); }
        if (notify) Changed?.Invoke();
    }

    public bool IsFavorite(string id) => Favorites.Contains(id);

    public void SetFavorite(string id, bool on)
    {
        if (on == IsFavorite(id)) return;
        if (on) Favorites.Add(id); else Favorites.Remove(id);
        Save();
    }

    /// <summary>Puts an item at the top of Recently used.</summary>
    public void Touch(string id)
    {
        Recent.RemoveAll(r => r.Id == id);
        Recent.Insert(0, new(id, DateTime.Now));
        if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        Save(notify: false);
    }

    /// <summary>Puts a page at the top of the ones opened last.</summary>
    public void TouchPage(string key)
    {
        if (Pages.Count > 0 && Pages[0] == key) return;
        Pages.Remove(key);
        Pages.Insert(0, key);
        if (Pages.Count > MaxPages) Pages.RemoveRange(MaxPages, Pages.Count - MaxPages);
        Save(notify: false);
    }

    public void ClearRecent() { Recent.Clear(); Searches.Clear(); Pages.Clear(); Save(); }

    public void AddSearch(string query)
    {
        query = query.Trim();
        if (query.Length < 2) return;
        Searches.RemoveAll(s => string.Equals(s, query, StringComparison.OrdinalIgnoreCase));
        Searches.Insert(0, query);
        if (Searches.Count > MaxSearches) Searches.RemoveRange(MaxSearches, Searches.Count - MaxSearches);
        Save(notify: false);
    }

    /// <summary>Creates an empty collection. A name that is taken gets a number.</summary>
    public LibraryCollection AddCollection(string name)
    {
        var c = new LibraryCollection { Id = Guid.NewGuid().ToString("N")[..12], Name = Unique(name, null) };
        Collections.Add(c);
        Save();
        return c;
    }

    public void RenameCollection(string id, string name)
    {
        if (Collections.FirstOrDefault(c => c.Id == id) is not { } c || string.IsNullOrWhiteSpace(name)) return;
        c.Name = Unique(name, id);
        Save();
    }

    public void DeleteCollection(string id) { if (Collections.RemoveAll(c => c.Id == id) > 0) Save(); }

    public void SetInCollection(string collectionId, string itemId, bool on)
    {
        if (Collections.FirstOrDefault(c => c.Id == collectionId) is not { } c || on == c.Items.Contains(itemId)) return;
        if (on) c.Items.Add(itemId); else c.Items.Remove(itemId);
        Save();
    }

    public void ProfileApplied(string profileId) { ProfilesApplied[profileId] = DateTime.Now; Save(notify: false); }

    private string Unique(string name, string? exceptId)
    {
        name = new string(name.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (name.Length == 0) name = "Collection";
        if (name.Length > MaxName) name = name[..MaxName].TrimEnd();
        var taken = Collections.Where(c => c.Id != exceptId).Select(c => c.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var result = name;
        for (var n = 2; taken.Contains(result); n++) result = $"{name} ({n})";
        return result;
    }
}
