using Sikkhaloy.Shared.Menu;

namespace Sikkhaloy.Shared.Authority;

/// <summary>
/// Per-school link hiding (Authority > School links, /authority/school-links): a hidden dbo.Link_Pages link disappears
/// from that school's sidebar / menus for every user including the main Admin, and its page is closed. No row = visible.
/// </summary>
public static class SchoolLinkFilter
{
    public const string ClosedMessage = "এই পেজ আপনার প্রতিষ্ঠানের জন্য বন্ধ";

    /// <summary>
    /// Removes the hidden links (by LinkID, and by route for links the menu adds implicitly) from <paramref name="tree"/>,
    /// drops empty sub-menus / sections, and records the hidden routes in <see cref="MenuTreeDto.HiddenRoutes"/> so page guards
    /// (also for the Admin, whose guard otherwise allows everything) can close them. Returns the same tree.
    /// </summary>
    public static MenuTreeDto Apply(MenuTreeDto tree, IReadOnlyCollection<int> hiddenLinkIds, IEnumerable<string>? hiddenRoutes = null)
    {
        if (hiddenLinkIds.Count == 0)
            return tree;
        var routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in hiddenRoutes ?? [])
            if (MenuTreeDto.RoutePath(r) is { Length: > 0 } p)
                routes.Add(p);
        var ids = hiddenLinkIds as ISet<int> ?? new HashSet<int>(hiddenLinkIds);
        // routes of the hidden links themselves
        foreach (var link in AllLinks(tree))
            if (ids.Contains(link.LinkID) && MenuTreeDto.RoutePath(link.Route) is { Length: > 0 } p)
                routes.Add(p);
        bool Hide(MenuLinkDto l) => ids.Contains(l.LinkID) || routes.Contains(MenuTreeDto.RoutePath(l.Route));
        foreach (var c in tree.Categories ?? [])
        {
            c.Links?.RemoveAll(Hide);
            foreach (var s in c.Subs ?? [])
                s.Links?.RemoveAll(Hide);
            c.Subs?.RemoveAll(s => (s.Links?.Count ?? 0) == 0);
        }
        tree.Categories?.RemoveAll(c => (c.Links?.Count ?? 0) == 0 && (c.Subs?.Count ?? 0) == 0);
        tree.HiddenRoutes = routes.Order(StringComparer.OrdinalIgnoreCase).ToList();
        return tree;
    }

    public static IEnumerable<MenuLinkDto> AllLinks(MenuTreeDto tree)
    {
        foreach (var c in tree.Categories ?? [])
        {
            foreach (var l in c.Links ?? [])
                yield return l;
            foreach (var s in c.Subs ?? [])
                foreach (var l in s.Links ?? [])
                    yield return l;
        }
    }
}

public sealed class SchoolLinkSchoolDto
{
    public int SchoolID { get; set; }
    public string Name { get; set; } = "";
    public int Hidden { get; set; }
    public bool HifzAssigned { get; set; }
}

public sealed class SchoolLinkSearchDto
{
    public bool Ready { get; set; }
    public List<SchoolLinkSchoolDto> Schools { get; set; } = [];
}

public sealed class SchoolLinkItemDto
{
    public int LinkID { get; set; }
    public string Title { get; set; } = "";
    public string Route { get; set; } = "";
    public bool Hidden { get; set; }
}

public sealed class SchoolLinkGroupDto
{
    /// <summary>Sidebar section (Link_Category).</summary>
    public string Section { get; set; } = "";
    /// <summary>Sub-menu (Link_SubCategory); empty for links directly under the section.</summary>
    public string Sub { get; set; } = "";
    public List<SchoolLinkItemDto> Links { get; set; } = [];
}

public sealed class SchoolLinkAuditDto
{
    public string Title { get; set; } = "";
    public string Action { get; set; } = "";
    public string ChangedBy { get; set; } = "";
    public string ChangedAt { get; set; } = "";
}

public sealed class SchoolLinkPageDto
{
    /// <summary>False until Hybrid/Database/School_Link_Access.sql has been applied.</summary>
    public bool Ready { get; set; }
    public int SchoolID { get; set; }
    public string SchoolName { get; set; } = "";
    public List<SchoolLinkGroupDto> Groups { get; set; } = [];
    public List<SchoolLinkAuditDto> Audit { get; set; } = [];
    /// <summary>True when the Hifz pages are registered and shown for this school.</summary>
    public bool HifzAssigned { get; set; }
    /// <summary>True when /hifz/entry, /hifz/progress and /hifz/daily-report exist in Link_Pages.</summary>
    public bool HifzReady { get; set; }
    public List<int> HifzLinkIds { get; set; } = [];
}

public sealed class SchoolLinkSaveRequest
{
    public int SchoolID { get; set; }
    /// <summary>The full set of links to hide for the school (everything else becomes visible).</summary>
    public List<int> HiddenLinkIds { get; set; } = [];
}
