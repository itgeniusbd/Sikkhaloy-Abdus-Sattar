using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.App.Services;

/// <summary>Unread badge and the notification list for the signed-in guardian or teacher.</summary>
public sealed class PushInbox : IDisposable
{
    private readonly AppSession _session;
    private readonly IPushApiClient _api;
    private readonly HashSet<long> _locallyRead = [];
    private int _refreshSeq;

    public PushInbox(AppSession session, IPushApiClient api)
    {
        _session = session;
        _api = api;
        _session.Changed += OnSessionChanged;
    }

    public event Action? Changed;
    public IReadOnlyList<PushInboxItemDto> Items { get; private set; } = [];
    public int UnreadCount { get; private set; }
    public string? Error { get; private set; }
    public string BadgeText => UnreadCount > 99 ? "99+" : UnreadCount.ToString();

    public async Task RefreshAsync()
    {
        var seq = Interlocked.Increment(ref _refreshSeq);
        if ((!_session.IsStudent && !_session.IsTeacher && !_session.IsDonor) || string.IsNullOrWhiteSpace(_session.AccessToken))
        {
            Items = [];
            UnreadCount = 0;
            Error = null;
            Changed?.Invoke();
            return;
        }

        PushInboxPageDto page;
        try
        {
            page = await _api.GetInboxAsync(_session.AccessToken);
        }
        catch
        {
            page = new PushInboxPageDto { Error = "push.badReply" };
        }
        if (seq != _refreshSeq)
            return;
        var items = page.Items ?? [];
        var forced = 0;
        foreach (var item in items)
        {
            if (item.Unread && _locallyRead.Contains(item.Id))
            {
                item.Unread = false;
                forced++;
            }
        }
        Items = items;
        UnreadCount = Math.Max(0, page.Unread - forced);
        Error = page.Error;
        Changed?.Invoke();
    }

    public async Task MarkReadAsync(long id)
    {
        var row = Items.FirstOrDefault(x => x.Id == id);
        if (row is not { Unread: true } || string.IsNullOrWhiteSpace(_session.AccessToken))
            return;
        _locallyRead.Add(id);
        row.Unread = false;
        UnreadCount = Math.Max(0, UnreadCount - 1);
        Changed?.Invoke();
        var result = await _api.MarkInboxReadAsync(_session.AccessToken, id);
        if (result.Succeeded)
            return;
        _locallyRead.Remove(id);
        row.Unread = true;
        UnreadCount++;
        Changed?.Invoke();
    }

    public async Task MarkAllReadAsync()
    {
        if (UnreadCount == 0 || string.IsNullOrWhiteSpace(_session.AccessToken))
            return;
        var unreadIds = Items.Where(x => x.Unread).Select(x => x.Id).ToList();
        foreach (var id in unreadIds)
            _locallyRead.Add(id);
        foreach (var row in Items)
            row.Unread = false;
        var previous = UnreadCount;
        UnreadCount = Math.Max(0, previous - unreadIds.Count);
        Changed?.Invoke();
        var result = await _api.MarkInboxAllReadAsync(_session.AccessToken);
        if (result.Succeeded)
            return;
        foreach (var id in unreadIds)
            _locallyRead.Remove(id);
        foreach (var row in Items)
        {
            if (unreadIds.Contains(row.Id))
                row.Unread = true;
        }
        UnreadCount = previous;
        Changed?.Invoke();
    }

    private void OnSessionChanged() => _ = RefreshAsync();

    public void Dispose()
    {
        _session.Changed -= OnSessionChanged;
    }
}
