using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Authority;

namespace Sikkhaloy.App.Services;

/// <summary>
/// Which authority pages the signed-in login may open (Page Access, /authority/page-access). The main Authority
/// account may open everything; a Sub-Authority only its granted pages. Used by the authority menu, the header
/// inbox icon and the controlled pages themselves. The server checks the same rule on every request
/// (AuthorityPageGuard), this only keeps the UI honest. Re-read at most every 30 s (on navigation) so a grant or
/// revoke shows up without logging in again.
/// </summary>
public sealed class AuthorityAccess
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);

    private readonly AppSession _session;
    private readonly ISyncApiClient _api;
    private AuthorityMyPagesDto? _pages;
    private string _key = "";
    private DateTime _loadedUtc;

    public AuthorityAccess(AppSession session, ISyncApiClient api)
    {
        _session = session;
        _api = api;
        _session.Changed += OnSessionChanged;
    }

    public event Action? Changed;

    /// <summary>True when the last refresh could not reach the server (offline / API down).</summary>
    public bool LoadFailed { get; private set; }

    public bool IsMain => AuthorityPageCatalog.IsMainAuthority(_session.Current?.Role);

    private string Key => (_session.Current?.UserName ?? "") + "|" + (_session.Current?.Role ?? "");

    /// <summary>true = may open, false = not granted, null = not known yet.</summary>
    public bool? Allows(string slug)
    {
        if (!_session.IsAuthority)
            return false;
        if (IsMain || !AuthorityPageCatalog.IsControlled(slug))
            return true;
        if (_pages is null || _key != Key)
            return null;
        return _pages.Slugs.Contains(slug, StringComparer.OrdinalIgnoreCase);
    }

    public async Task RefreshAsync(bool force = false)
    {
        if (!_session.IsAuthority || IsMain)
            return;
        if (!force && _pages is not null && _key == Key && DateTime.UtcNow - _loadedUtc < MaxAge)
            return;
        if (string.IsNullOrWhiteSpace(_session.AccessToken))
        {
            LoadFailed = true;
            return;
        }
        var key = Key;
        try
        {
            var pages = await _api.GetAuthorityMyPagesAsync(_session.AccessToken);
            var changed = _pages is null || _key != key || !_pages.Slugs.Order().SequenceEqual(pages.Slugs.Order());
            _pages = pages;
            _key = key;
            _loadedUtc = DateTime.UtcNow;
            LoadFailed = false;
            if (changed)
                Changed?.Invoke();
        }
        catch
        {
            LoadFailed = true;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// For a controlled page's OnInitializedAsync: false only when the server said the page is not granted.
    /// When the server cannot be reached the page opens and its own API calls report the problem.
    /// </summary>
    public async Task<bool> CanOpenAsync(string slug)
    {
        await RefreshAsync(force: true);
        return Allows(slug) != false;
    }

    private void OnSessionChanged()
    {
        if (_pages is null || _key == Key)
            return;
        _pages = null;
        _key = "";
        Changed?.Invoke();
    }
}
