using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Menu;

namespace Sikkhaloy.App.Services;

/// <summary>Outcome of resolving "open X" against the pages this user may open.</summary>
public sealed class AgentPageResolve
{
    /// <summary>Route to open now (with query string when needed).</summary>
    public string? Route { get; init; }
    public string? Title { get; init; }
    /// <summary>Several close pages (quick-pick buttons).</summary>
    public List<AgentLinkDto> Picks { get; init; } = [];
    /// <summary>Nothing close: nearest pages.</summary>
    public List<AgentLinkDto> Suggestions { get; init; } = [];
    /// <summary>The page exists but this user has no permission for it.</summary>
    public bool Denied { get; init; }
}

/// <summary>
/// The assistant's page catalog for the signed-in user: the static index (every menu page, the office pages outside
/// the menu and the teacher portal) merged with the user's live menu, filtered by the same rules as the page guard
/// (MainLayout.EnforcePageAccess: Admin = every office page; Sub-Admin = own menu pages + public pages; teacher =
/// teacher portal). Titles in English and Bengali; matching is tolerant (AgentPageMatcher).
/// </summary>
public sealed class AgentPageCatalog
{
    private readonly SyncEngine _sync;
    private readonly AppSession _session;
    private readonly AppLocale _locale;
    private string _key = "";
    private List<AgentPageItem> _items = [];
    private List<AgentPageItem> _all = [];
    private MenuTreeDto _menu = new();
    private DateTimeOffset _loadedAt;

    public AgentPageCatalog(SyncEngine sync, AppSession session, AppLocale locale)
    {
        _sync = sync;
        _session = session;
        _locale = locale;
    }

    private bool IsTeacher => _session.IsTeacher && !_session.IsAuthority && !_session.IsStudent;
    private bool IsAdmin => string.Equals(_session.Current?.Role, "Admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pages this user may open (loaded once per user, menu refreshed every 5 minutes).</summary>
    public async Task<IReadOnlyList<AgentPageItem>> ItemsAsync()
    {
        await EnsureAsync();
        return _items;
    }

    public async Task<int> CountAsync() => (await ItemsAsync()).Count;

    private async Task EnsureAsync()
    {
        var s = _session.Current;
        var key = s is null ? "" : $"{s.SchoolID}:{s.RegistrationID}:{s.Role}:{IsTeacher}";
        if (key == _key && _items.Count > 0 && DateTimeOffset.UtcNow - _loadedAt < TimeSpan.FromMinutes(5))
            return;
        _key = key;
        _loadedAt = DateTimeOffset.UtcNow;
        _items = [];
        _all = [];
        _menu = new MenuTreeDto();
        if (s is null)
            return;

        if (IsTeacher)
        {
            foreach (var e in AgentPageIndex.Teacher)
                _items.Add(AgentPageMatcher.Item(e.Route, e.Title, e.TitleBn, "", "", e.Aliases));
            _all = _items;
            return;
        }

        try
        {
            _menu = await _sync.GetMenuAsync(s.UserName) ?? new MenuTreeDto();
            _menu.Categories ??= [];
        }
        catch (Exception)
        {
            _menu = new MenuTreeDto(); // offline / not synced: Admin still gets the index, others the public pages
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var menuTitles = MenuLinks().GroupBy(x => Norm(x.Link.Route), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Link.Title).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var e in AgentPageIndex.Office)
        {
            var route = Norm(e.Route);
            if (!seen.Add(route))
                continue;
            menuTitles.TryGetValue(route, out var extra);
            var item = Build(route, e.Title, e.Group, e.Aliases, extra);
            _all.Add(item);
            if (Allowed(route, e.Access))
                _items.Add(item);
        }
        // menu links the index does not know yet (new pages added to Link_Pages later)
        foreach (var (category, sub, link) in MenuLinks())
        {
            var route = Norm(link.Route);
            if (route.Length <= 1 || route.Contains('{') || !seen.Add(route))
                continue;
            var group = string.IsNullOrWhiteSpace(sub) ? category : category + " › " + sub;
            var item = Build(route, link.Title, group, null, null);
            _all.Add(item);
            _items.Add(item);
        }
    }

    private AgentPageItem Build(string route, string title, string group, string? aliases, List<string>? menuTitles)
    {
        var titleBn = Bn(title);
        var groupBn = string.Join(" › ", group.Split('›', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Bn));
        return AgentPageMatcher.Item(route, title, titleBn == title ? "" : titleBn, group, groupBn, aliases, menuTitles);
    }

    private static string Bn(string title)
    {
        var t = System.Text.RegularExpressions.Regex.Replace((title ?? "").Trim(), @"\s+", " ").Replace('\u2013', '-').Replace('\u2014', '-');
        return t.Length == 0 ? t : AppStrings.GetOr("bn", "menu." + t, t);
    }

    private bool Allowed(string route, AgentPageAccess access) => access switch
    {
        AgentPageAccess.Teacher => false,
        AgentPageAccess.Public => true,
        AgentPageAccess.AdminOnly => IsAdmin,
        _ => IsAdmin || _menu.CanOpenRoute(route)
    };

    private IEnumerable<(string Category, string Sub, MenuLinkDto Link)> MenuLinks()
    {
        foreach (var c in _menu.Categories ?? [])
        {
            foreach (var l in c.Links ?? [])
                if (!string.IsNullOrWhiteSpace(l.Route)) yield return (c.Name, "", l);
            foreach (var sub in c.Subs ?? [])
                foreach (var l in sub.Links ?? [])
                    if (!string.IsNullOrWhiteSpace(l.Route)) yield return (c.Name, sub.Name, l);
        }
    }

    private static string Norm(string? route)
    {
        var r = (route ?? "").Trim();
        var cut = r.IndexOfAny(['?', '#']);
        if (cut >= 0) r = r[..cut];
        return "/" + r.Trim('/');
    }

    /// <summary>Display title in the current language.</summary>
    public string TitleOf(AgentPageItem item) =>
        _locale.IsBengali && item.TitleBn.Length > 0 ? item.TitleBn : item.Title;

    private AgentLinkDto Link(AgentPageItem item) => new() { Title = TitleOf(item), Route = item.Route };

    /// <summary>Is this exact route one the user may open (used for routes the assistant sends)?</summary>
    public async Task<AgentPageItem?> FindRouteAsync(string? route)
    {
        await EnsureAsync();
        var r = Norm(route);
        return _items.FirstOrDefault(x => string.Equals(x.Route, r, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Money receipt by number: allowed with any page that creates / lists money receipts.</summary>
    public async Task<string?> ReceiptRouteAsync(string receiptNo)
    {
        await EnsureAsync();
        var no = new string((receiptNo ?? "").Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-').Take(20).ToArray());
        if (no.Length == 0 || IsTeacher)
            return null;
        var route = AgentPageIndex.MoneyReceiptRoute + Uri.EscapeDataString(no);
        return IsAdmin || _menu.CanOpenRoute(route) ? route : null;
    }

    /// <summary>Resolves a page name (tokens already cleaned) against the user's pages.</summary>
    public async Task<AgentPageResolve> ResolveAsync(IReadOnlyList<string> query)
    {
        await EnsureAsync();
        var m = AgentPageMatcher.Match(query, _items);
        if (m.Best is { } best)
            return new AgentPageResolve { Route = best.Route, Title = TitleOf(best) };
        if (m.Close.Count > 0)
            return new AgentPageResolve { Picks = m.Close.Select(c => Link(c.Page)).ToList() };
        // a page the user has no permission for?
        if (_all.Count > _items.Count)
        {
            var other = AgentPageMatcher.Match(query, _all);
            var hit = other.Best ?? other.Close.FirstOrDefault()?.Page;
            if (hit is not null && !_items.Contains(hit))
                return new AgentPageResolve { Denied = true, Title = TitleOf(hit), Suggestions = m.Suggestions.Select(c => Link(c.Page)).ToList() };
        }
        return new AgentPageResolve { Suggestions = m.Suggestions.Select(c => Link(c.Page)).ToList() };
    }

    /// <summary>Title of the page at this route (for the page context sent to the assistant).</summary>
    public async Task<string> TitleForRouteAsync(string route)
    {
        await EnsureAsync();
        var r = Norm(route);
        var item = _all.FirstOrDefault(x => string.Equals(x.Route, r, StringComparison.OrdinalIgnoreCase));
        return item is null ? "" : (item.TitleBn.Length > 0 ? $"{item.Title} / {item.TitleBn}" : item.Title);
    }
}
