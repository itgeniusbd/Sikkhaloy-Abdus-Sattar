using System.Text.Json;
using Sikkhaloy.Shared.Authority;
using Sikkhaloy.Shared.Menu;

var failed = 0;
var passed = 0;
void Check(string name, bool ok)
{
    if (ok) passed++; else { failed++; Console.WriteLine("FAIL " + name); }
}

MenuTreeDto Tree() => new()
{
    Categories =
    [
        new MenuCategoryDto
        {
            CategoryID = 1, Name = "Student",
            Links = [new MenuLinkDto { LinkID = 10, Title = "Students", Route = "students" }],
            Subs =
            [
                new MenuSubDto { SubCategoryID = 5, Name = "Admission", Links = [new MenuLinkDto { LinkID = 11, Title = "New admission", Route = "admission" }] },
            ],
        },
        new MenuCategoryDto
        {
            CategoryID = 2, Name = "Accounts",
            Links =
            [
                new MenuLinkDto { LinkID = 20, Title = "Collect fee", Route = "fees/collect" },
                new MenuLinkDto { LinkID = 21, Title = "Due list", Route = "fees/dues" },
            ],
        },
    ],
};

// nothing hidden = unchanged
var t = SchoolLinkFilter.Apply(Tree(), []);
Check("no hidden keeps all", SchoolLinkFilter.AllLinks(t).Count() == 4 && t.HiddenRoutes.Count == 0);
Check("no hidden route closed", !t.IsHiddenRoute("students"));

// hide one link
t = SchoolLinkFilter.Apply(Tree(), [20]);
Check("hidden link removed", !t.ContainsRoute("fees/collect"));
Check("sibling kept", t.ContainsRoute("fees/dues"));
Check("hidden route closed", t.IsHiddenRoute("fees/collect"));
Check("hidden route closed with query", t.IsHiddenRoute("/fees/collect?student=15007"));
Check("hidden route case-insensitive", t.IsHiddenRoute("Fees/Collect"));
Check("visible route open", !t.IsHiddenRoute("fees/dues"));
Check("empty route open", !t.IsHiddenRoute("") && !t.IsHiddenRoute(null));

// hiding the only link of a sub drops the sub, a whole section drops the section
t = SchoolLinkFilter.Apply(Tree(), [11]);
Check("empty sub dropped", t.Categories[0].Subs.Count == 0 && t.Categories[0].Links.Count == 1);
t = SchoolLinkFilter.Apply(Tree(), [20, 21]);
Check("empty section dropped", t.Categories.Count == 1 && t.Categories[0].Name == "Student");
t = SchoolLinkFilter.Apply(Tree(), [10, 11, 20, 21]);
Check("all hidden = empty menu", t.Categories.Count == 0 && t.HiddenRoutes.Count == 4);

// non-admin tree that does not contain the link: hidden by route from the full admin tree
var user = new MenuTreeDto { Categories = [new MenuCategoryDto { CategoryID = 2, Name = "Accounts", Links = [new MenuLinkDto { LinkID = 99, Title = "Collect fee", Route = "fees/collect" }] }] };
t = SchoolLinkFilter.Apply(user, [20], ["fees/collect"]);
Check("route-based hide for other users", t.Categories.Count == 0 && t.IsHiddenRoute("fees/collect"));

// unknown id: nothing removed, nothing closed
t = SchoolLinkFilter.Apply(Tree(), [12345]);
Check("unknown id harmless", SchoolLinkFilter.AllLinks(t).Count() == 4 && t.HiddenRoutes.Count == 0);

// desktop cache: HiddenRoutes survives the menu JSON round trip
t = SchoolLinkFilter.Apply(Tree(), [21]);
var back = JsonSerializer.Deserialize<MenuTreeDto>(JsonSerializer.Serialize(t))!;
Check("hidden routes sync to desktop", back.IsHiddenRoute("fees/dues") && !back.ContainsRoute("fees/dues"));
var old = JsonSerializer.Deserialize<MenuTreeDto>("{\"Categories\":[]}")!;
Check("old cached menu = nothing hidden", !old.IsHiddenRoute("fees/dues"));

Check("closed message", SchoolLinkFilter.ClosedMessage == "এই পেজ আপনার প্রতিষ্ঠানের জন্য বন্ধ");

Console.WriteLine($"SchoolLinkCheck: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
