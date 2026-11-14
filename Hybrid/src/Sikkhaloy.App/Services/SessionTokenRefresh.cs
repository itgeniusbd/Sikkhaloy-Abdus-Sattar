using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.App.Services;

/// <summary>While the Student or Teacher app is open, renew the access token before it runs out.</summary>
public sealed class SessionTokenRefresh : IDisposable
{
    private readonly AppSession _session;
    private readonly ISyncApiClient _api;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public SessionTokenRefresh(AppSession session, ISyncApiClient api)
    {
        _session = session;
        _api = api;
    }

    public void Start()
    {
        if (_loop is not null)
            return;
        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    public async Task TryRefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_session.Current is null || !AuthSessionPolicy.IsPersistentRole(_session.Current.Role))
            return;
        if (string.IsNullOrWhiteSpace(_session.AccessToken))
            return;

        var due = _session.TokenExpiresAt == default
                  || _session.TokenExpiresAt <= DateTimeOffset.UtcNow.AddHours(6);
        if (!due)
            return;

        LoginResponse? renewed;
        try
        {
            renewed = await _api.RefreshTokenAsync(_session.AccessToken, _session.RefreshToken, cancellationToken);
        }
        catch
        {
            return;
        }

        if (renewed is { Succeeded: true, Session: not null })
        {
            _session.ApplyServerLogin(renewed);
            return;
        }

        if (renewed?.Error == "login.expired"
            && (_session.TokenExpiresAt == default || _session.TokenExpiresAt <= DateTimeOffset.UtcNow))
        {
            _session.Clear();
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(15), cancellationToken);
                await TryRefreshAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }
}
