using Microsoft.AspNetCore.Components;

namespace Sikkhaloy.App.Services;

public abstract class LocaleAwareComponent : ComponentBase, IDisposable
{
    private AppLocale _locale = default!;
    private bool _localeHooked;

    [Inject]
    protected AppLocale Locale
    {
        get => _locale;
        set
        {
            if (ReferenceEquals(_locale, value))
                return;
            if (_localeHooked && _locale is not null)
            {
                _locale.Changed -= OnLocaleChanged;
                _localeHooked = false;
            }
            _locale = value;
            HookLocale();
        }
    }

    [CascadingParameter(Name = "AppLang")]
    public string? AppLang { get; set; }

    protected override void OnInitialized()
    {
        HookLocale();
    }

    private void HookLocale()
    {
        if (_localeHooked || _locale is null)
            return;
        _locale.Changed += OnLocaleChanged;
        _localeHooked = true;
    }

    private void OnLocaleChanged() => _ = InvokeAsync(StateHasChanged);

    /// <summary>
    /// Runs page work for the AI page driver (visual mode) on the renderer and ALWAYS re-renders afterwards.
    /// Work started from the driver is not a UI event, so Blazor does not re-render by itself when it ends:
    /// without the final StateHasChanged a busy overlay / spinner set back to false in a finally block stays visible.
    /// </summary>
    protected async Task<T> AgentCallAsync<T>(Func<Task<T>> work, Func<Exception, T> onError)
    {
        T result = default!;
        await InvokeAsync(async () =>
        {
            try { result = await work(); }
            catch (Exception ex) { result = onError(ex); }
            finally
            {
                try { StateHasChanged(); } catch (Exception) { /* page already gone */ }
            }
        });
        return result;
    }

    public virtual void Dispose()
    {
        if (_localeHooked && _locale is not null)
        {
            _locale.Changed -= OnLocaleChanged;
            _localeHooked = false;
        }
        GC.SuppressFinalize(this);
    }
}
