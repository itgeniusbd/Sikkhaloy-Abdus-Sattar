using System.Text.Json;
using Microsoft.JSInterop;
using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.App.Services;

public sealed class SessionPersist : IDisposable
{
    private const string JsSave = "sikkhaloySessionSave";
    private const string JsLoad = "sikkhaloySessionLoad";
    private const string JsClear = "sikkhaloySessionClear";
    private const string JsAlive = "sikkhaloySessionAlive";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppSession _session;
    private readonly IJSRuntime _js;
    private readonly ISyncApiClient _api;
    private bool _watching;
    private bool _revoking;

    public SessionPersist(AppSession session, IJSRuntime js, ISyncApiClient api)
    {
        _session = session;
        _js = js;
        _api = api;
    }

    public void StartWatching()
    {
        if (_watching)
            return;
        _watching = true;
        _session.Mutated += OnMutated;
    }

    public async Task TryRestoreAsync()
    {
        string json;
        try
        {
            json = await _js.InvokeAsync<string>(JsLoad);
        }
        catch (JSException)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(json))
            return;

        PersistedSession? stored;
        try
        {
            stored = JsonSerializer.Deserialize<PersistedSession>(json, JsonOptions);
        }
        catch (JsonException)
        {
            await ClearStorageAsync();
            return;
        }

        if (stored?.Session is null || string.IsNullOrWhiteSpace(stored.AccessToken))
        {
            await ClearStorageAsync();
            return;
        }

        var persistent = AuthSessionPolicy.IsPersistentRole(stored.Session.Role);
        if (!persistent)
        {
            if (!await SessionCookieAliveAsync())
            {
                await ClearStorageAsync();
                return;
            }

            if (stored.ExpiresAt != default && stored.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
            {
                await ClearStorageAsync();
                return;
            }

            _session.Restore(ToLogin(stored), stored.AuthorityReturn);
            return;
        }

        _session.Restore(ToLogin(stored), stored.AuthorityReturn);

        var nearExpiry = stored.ExpiresAt == default
                         || stored.ExpiresAt <= DateTimeOffset.UtcNow.AddHours(6);
        if (!nearExpiry && string.IsNullOrWhiteSpace(stored.RefreshToken))
        {
            await SaveAsync();
            return;
        }

        try
        {
            var renewed = await _api.RefreshTokenAsync(stored.AccessToken, stored.RefreshToken);
            if (renewed is { Succeeded: true, Session: not null })
            {
                _session.ApplyServerLogin(renewed);
                await SaveAsync();
                return;
            }

            if (renewed?.Error == "login.expired"
                && (stored.ExpiresAt == default || stored.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)))
            {
                _session.Clear();
                await ClearStorageAsync();
                return;
            }
        }
        catch
        {
            // offline or the API is down: keep the restored Student/Teacher session
        }

        await SaveAsync();
    }

    public async Task SaveAsync()
    {
        if (!_session.IsAuthenticated || string.IsNullOrWhiteSpace(_session.AccessToken))
        {
            await LogoutAndClearAsync();
            return;
        }

        var persistent = AuthSessionPolicy.IsPersistentRole(_session.Current?.Role);
        if (!persistent
            && _session.TokenExpiresAt != default
            && _session.TokenExpiresAt <= DateTimeOffset.UtcNow)
        {
            await ClearStorageAsync();
            return;
        }

        var payload = JsonSerializer.Serialize(new PersistedSession
        {
            AccessToken = _session.AccessToken,
            RefreshToken = _session.RefreshToken,
            ExpiresAt = _session.TokenExpiresAt,
            Session = _session.Current,
            AuthorityReturn = _session.AuthorityReturn
        }, JsonOptions);

        var cookieDays = persistent ? AuthSessionPolicy.DefaultPersistentCookieDays : 0;
        try
        {
            await _js.InvokeVoidAsync(JsSave, payload, cookieDays);
        }
        catch (JSException)
        {
        }
    }

    public async Task ClearAsync() => await LogoutAndClearAsync();

    private async Task LogoutAndClearAsync()
    {
        if (_revoking)
        {
            await ClearStorageAsync();
            return;
        }

        var refresh = _session.RefreshToken;
        var access = _session.AccessToken;
        if (string.IsNullOrWhiteSpace(refresh) && string.IsNullOrWhiteSpace(access))
        {
            // Session.Clear already wiped memory; try the last saved refresh token so logout still revokes.
            refresh = await TryLoadRefreshAsync();
        }

        if (!string.IsNullOrWhiteSpace(refresh) || !string.IsNullOrWhiteSpace(access))
        {
            _revoking = true;
            try
            {
                await _api.LogoutAsync(access, refresh);
            }
            catch
            {
            }
            finally
            {
                _revoking = false;
            }
        }

        await ClearStorageAsync();
    }

    private async Task<string> TryLoadRefreshAsync()
    {
        try
        {
            var json = await _js.InvokeAsync<string>(JsLoad);
            if (string.IsNullOrWhiteSpace(json))
                return "";
            var stored = JsonSerializer.Deserialize<PersistedSession>(json, JsonOptions);
            return stored?.RefreshToken ?? "";
        }
        catch
        {
            return "";
        }
    }

    private async Task ClearStorageAsync()
    {
        try
        {
            await _js.InvokeVoidAsync(JsClear);
        }
        catch (JSException)
        {
        }
    }

    private async Task<bool> SessionCookieAliveAsync()
    {
        try
        {
            return await _js.InvokeAsync<bool>(JsAlive);
        }
        catch (JSException)
        {
            return false;
        }
    }

    private static LoginResponse ToLogin(PersistedSession stored) => new()
    {
        Succeeded = true,
        AccessToken = stored.AccessToken,
        RefreshToken = stored.RefreshToken,
        ExpiresAt = stored.ExpiresAt,
        Session = stored.Session
    };

    private void OnMutated() => _ = SaveAsync();

    public void Dispose()
    {
        if (!_watching)
            return;
        _session.Mutated -= OnMutated;
        _watching = false;
    }

    private sealed class PersistedSession
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public DateTimeOffset ExpiresAt { get; set; }
        public SessionSnapshot? Session { get; set; }
        public LoginResponse? AuthorityReturn { get; set; }
    }
}
