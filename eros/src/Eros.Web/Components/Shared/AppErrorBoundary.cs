using Eros.Web.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace Eros.Web.Components.Shared;

/// <summary>
/// Catches exceptions from pages: an ended session goes to sign-in (MSG-26), 403/404 show the matching page,
/// anything else shows a generic error panel.
/// </summary>
public sealed class AppErrorBoundary : ErrorBoundary
{
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private Loc L { get; set; } = default!;

    protected override Task OnErrorAsync(Exception exception)
    {
        if (exception is SessionExpiredException se)
            Nav.NavigateTo($"/account/expired?idle={(se.Idle ? "true" : "false")}", forceLoad: true);
        return Task.CompletedTask;
    }

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        switch (CurrentException)
        {
            case null:
                b.AddContent(0, ChildContent);
                break;
            case SessionExpiredException:
                break;
            case AppException { Status: 403 }:
                b.OpenComponent<ForbiddenView>(1);
                b.CloseComponent();
                break;
            case AppException { Status: 404 }:
                b.OpenComponent<NotFoundView>(2);
                b.CloseComponent();
                break;
            default:
                b.OpenElement(3, "section");
                b.AddAttribute(4, "class", "state-page");
                b.AddAttribute(5, "data-testid", "error-panel");
                b.OpenElement(6, "h1");
                b.AddContent(7, L["err.unhandled"]);
                b.CloseElement();
                b.OpenElement(8, "p");
                b.AddContent(9, CurrentException is AppException ae ? L.Message(ae) : L["err.server"]);
                b.CloseElement();
                b.OpenElement(10, "button");
                b.AddAttribute(11, "class", "btn btn-primary");
                b.AddAttribute(12, "data-testid", "error-retry");
                b.AddAttribute(13, "onclick", EventCallback.Factory.Create(this, Recover));
                b.AddContent(14, L["action.retry"]);
                b.CloseElement();
                b.CloseElement();
                break;
        }
    }
}
