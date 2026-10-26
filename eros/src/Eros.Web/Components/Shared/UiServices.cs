using Eros.Web.Infrastructure;
using Microsoft.AspNetCore.Components;

namespace Eros.Web.Components.Shared;

public sealed record Toast(Guid Id, string Text, bool IsError);

/// <summary>Toast messages (top-end corner, 5 s, dismissible — spec 6.5).</summary>
public sealed class ToastService
{
    private readonly List<Toast> _toasts = [];
    public IReadOnlyList<Toast> Items => _toasts;
    public event Action? Changed;

    public void Success(string text) => Add(new Toast(Guid.NewGuid(), text, false));
    public void Error(string text) => Add(new Toast(Guid.NewGuid(), text, true));

    private void Add(Toast t)
    {
        _toasts.Add(t);
        Changed?.Invoke();
        _ = Task.Delay(5000).ContinueWith(_ => Dismiss(t.Id));
    }

    public void Dismiss(Guid id)
    {
        if (_toasts.RemoveAll(t => t.Id == id) > 0) Changed?.Invoke();
    }
}

/// <summary>Circuit-wide "something changed" signal so that badges refresh after actions.</summary>
public sealed class AppEvents
{
    public event Action? RequestsChanged;
    public void NotifyRequestsChanged() => RequestsChanged?.Invoke();
}

/// <summary>Passed down the tree so components re-render when the language changes.</summary>
public sealed record LangState(string Lang);

/// <summary>Base for all UI components: localization, navigation, toasts, current user.</summary>
public abstract class ErosComponent : ComponentBase
{
    [Inject] protected Loc L { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected ToastService Toasts { get; set; } = default!;
    [Inject] protected Services.CurrentUser CurrentUser { get; set; } = default!;
    [CascadingParameter] protected LangState? Lang { get; set; }

    /// <summary>Field errors from the last failed save, keyed by field name.</summary>
    protected Dictionary<string, string> Errors { get; } = new();

    protected string? Err(string field) => Errors.TryGetValue(field, out var m) ? m : null;
    protected bool HasErr(string field) => Errors.ContainsKey(field);

    protected void SetErrors(AppException ex)
    {
        Errors.Clear();
        foreach (var d in ex.Details)
            Errors.TryAdd(d.Field, L.Message(d));
    }

    /// <summary>Runs an action, turning <see cref="AppException"/> into field errors / a toast. Returns true on success.</summary>
    protected async Task<bool> Try(Func<Task> action, bool toastOnValidation = false)
    {
        try
        {
            await action();
            return true;
        }
        catch (AppException ex)
        {
            if (ex.Details.Count > 0)
            {
                SetErrors(ex);
                if (toastOnValidation) Toasts.Error(L.Message(ex));
            }
            else
            {
                Toasts.Error(L.Message(ex));
            }
            return false;
        }
    }
}
