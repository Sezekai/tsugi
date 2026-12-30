using System.Globalization;
using System.Text.Json;
using Tsugi.Core;

namespace Tsugi.Data.Boorus;

/// <summary>One page of results. <see cref="Next"/> is where the next page starts (null at the end); <see cref="Hidden"/> counts
/// posts the site listed but kept from this account (Danbooru hides some from free accounts).</summary>
public sealed record SearchPage(List<Post> Posts, string? Next, int? Total = null, int Hidden = 0);

/// <summary>
/// What every site module does. Each one is its site's API turned into Tsugi's <see cref="Post"/>s. New sites are added by writing
/// another of these and listing it in <see cref="SiteClients"/>.
/// </summary>
public abstract class SiteClient
{
    protected readonly AccountStore Accounts;
    protected SiteClient(AccountStore accounts) { Accounts = accounts; }

    public abstract Site Site { get; }
    protected Account Me => Accounts[Site];
    protected virtual string Agent => Net.UserAgent();

    /// <summary>One page of a search, newest first. <paramref name="cursor"/> is null for the first page.</summary>
    public abstract Task<SearchPage> SearchAsync(string query, string? cursor, CancellationToken ct);
    /// <summary>How many posts a search finds, when the site can say cheaply.</summary>
    public virtual Task<int?> CountAsync(string query, CancellationToken ct) => Task.FromResult<int?>(null);
    public abstract Task<List<TagHit>> SuggestAsync(string text, CancellationToken ct);
    /// <summary>Fills in what a search page leaves out (Zerochan's original file, Gelbooru's tag types). Returns the same post.</summary>
    public virtual Task<Post> DetailsAsync(Post p, CancellationToken ct) => Task.FromResult(p);
    /// <summary>Anything the site's own Save As name needs that a search doesn't give (Danbooru: tag post counts).</summary>
    public virtual Task<Post> ForSavingAsync(Post p, CancellationToken ct) => Task.FromResult(p);
    public virtual Task<List<Comment>> CommentsAsync(long id, CancellationToken ct) => Task.FromResult(new List<Comment>());
    public virtual Task<List<Note>> NotesAsync(long id, CancellationToken ct) => Task.FromResult(new List<Note>());
    public virtual Task<List<PoolInfo>> PoolsAsync(long id, CancellationToken ct) => Task.FromResult(new List<PoolInfo>());
    /// <summary>The post's parent and children (one set), not including the post itself.</summary>
    public virtual async Task<List<Post>> FamilyAsync(Post p, CancellationToken ct)
    {
        long root = p.ParentId ?? (p.HasChildren ? p.Id : 0);
        if (root == 0) return new();
        var page = await SearchAsync($"parent:{root}", null, ct).ConfigureAwait(false);
        return page.Posts.Where(x => x.Id != p.Id).ToList();
    }
    public virtual Task<ArtistInfo?> ArtistAsync(string tag, CancellationToken ct) => Task.FromResult<ArtistInfo?>(null);
    public virtual Task<List<RemoteSearch>> SavedSearchesAsync(CancellationToken ct) => Task.FromResult(new List<RemoteSearch>());
    /// <summary>The query that lists your favourites on this site, or null when the site has none Tsugi can read.</summary>
    public virtual string? FavouritesQuery => null;
    /// <summary>Whether Tsugi can add favourites on this site for you now (signed in the way the site needs).</summary>
    public virtual bool CanFavourite => false;
    /// <summary>Adds a favourite on the site. Throws a <see cref="SiteException"/> in plain words when it can't.</summary>
    public virtual Task FavouriteAsync(long id, CancellationToken ct) => throw new SiteException(Site, $"Tsugi can't favourite on {Sites.Name(Site)}.");
    /// <summary>Takes the post out of your favourites on the site.</summary>
    public virtual Task UnfavouriteAsync(long id, CancellationToken ct) => throw new SiteException(Site, $"Tsugi can't remove favourites on {Sites.Name(Site)}.");
    /// <summary>Sites whose API can't favourite (Gelbooru, Zerochan) are signed in to with your password once: the site's sign-in
    /// cookie is kept (encrypted), the password isn't. Null when it worked, otherwise what went wrong.</summary>
    public virtual Task<string?> SignInWebAsync(string user, string password, CancellationToken ct) => Task.FromResult<string?>(null);
    public virtual bool NeedsWebSignIn => false;
    /// <summary>Checks the sign-in: null when it works, otherwise what's wrong in plain words.</summary>
    public abstract Task<string?> TestAsync(CancellationToken ct);

    protected Task<JsonDocument> GetJson(string url, CancellationToken ct) => Net.GetJsonAsync(Site, url, ct, Agent);
    protected Task<string> GetText(string url, CancellationToken ct) => Net.GetTextAsync(Site, url, ct, Agent);

    protected static DateTime Utc(string iso)
    {
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)) return d.UtcDateTime;
        return DateTime.MinValue;
    }

    protected static string[] Split(string s) => Net.Words(s);
}

/// <summary>Every site module, made once and shared.</summary>
public sealed class SiteClients
{
    private readonly Dictionary<Site, SiteClient> _all;
    public SiteClients(AccountStore accounts)
    {
        _all = new()
        {
            [Site.Danbooru] = new DanbooruClient(accounts),
            [Site.Gelbooru] = new GelbooruClient(accounts),
            [Site.Zerochan] = new ZerochanClient(accounts),
            [Site.Yandere] = new YandereClient(accounts),
        };
    }
    public SiteClient this[Site s] => _all[s];
    public IEnumerable<SiteClient> All => _all.Values;
}
