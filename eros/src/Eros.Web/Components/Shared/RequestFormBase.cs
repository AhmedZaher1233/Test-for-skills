using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Eros.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace Eros.Web.Components.Shared;

public sealed record PendingFile(Guid Key, FileUpload Upload);

/// <summary>
/// Common behaviour of the three request forms: load for edit, attachments, live validation after blur / submit,
/// save as draft, submit, unsaved-changes guard and focusing the first invalid field (spec 6.5).
/// </summary>
public abstract class RequestFormBase : ErosComponent
{
    [Inject] protected RequestService Requests { get; set; } = default!;
    [Inject] protected RequestQueryService Queries { get; set; } = default!;
    [Inject] protected IJSRuntime JS { get; set; } = default!;
    [Inject] protected AppEvents Events { get; set; } = default!;
    [Inject] protected IClock Clock { get; set; } = default!;

    [Parameter] public int? RequestId { get; set; }

    protected abstract RequestType Type { get; }
    protected abstract string P { get; }
    protected abstract (LeaveInput?, OrderInput?, DocumentInput?) Inputs();
    protected abstract void LoadFrom(Request r);

    protected User Me { get; private set; } = default!;
    protected Request? Existing { get; private set; }
    protected bool Loaded { get; private set; }
    protected bool Dirty { get; set; }
    protected bool Busy { get; set; }
    protected bool SubmitAttempted { get; set; }
    protected HashSet<string> Touched { get; } = [];
    protected List<Attachment> ExistingFiles { get; } = [];
    protected List<int> RemovedIds { get; } = [];
    protected List<PendingFile> NewFiles { get; } = [];

    protected int AttachmentCount => ExistingFiles.Count(a => !RemovedIds.Contains(a.Id)) + NewFiles.Count;
    protected bool IsEdit => RequestId.HasValue;

    protected override async Task OnInitializedAsync()
    {
        Me = await CurrentUser.RequireAsync();
        if (RequestId is { } id)
        {
            var d = await Queries.GetAsync(id);
            var r = d.Request;
            if (r.OwnerId != Me.Id) throw AppException.Forbidden();
            if (r.Status is not (RequestStatus.Draft or RequestStatus.Returned) || r.Type != Type) throw AppException.InvalidTransition();
            Existing = r;
            ExistingFiles.AddRange(r.Attachments.Where(a => a.Kind == AttachmentKind.Supporting).OrderBy(a => a.Id));
            LoadFrom(r);
        }
        await OnLoadedAsync();
        Loaded = true;
    }

    protected virtual Task OnLoadedAsync() => Task.CompletedTask;

    protected async Task Changed()
    {
        Dirty = true;
        await LiveValidateAsync();
    }

    protected async Task Blur(string field)
    {
        Touched.Add(field);
        await LiveValidateAsync();
    }

    /// <summary>Errors are shown for touched fields, or for every field once Submit was clicked.</summary>
    protected async Task LiveValidateAsync()
    {
        if (!SubmitAttempted && Touched.Count == 0) return;
        var (leave, order, doc) = Inputs();
        var errors = await Requests.ValidateDraftAsync(Type, RequestId, leave, order, doc, AttachmentCount);
        var keepAttachmentError = Errors.TryGetValue("attachments", out var attErr) && attErr != L["MSG-08"];
        Errors.Clear();
        if (keepAttachmentError) Errors["attachments"] = attErr!;
        foreach (var e in errors.Where(e => SubmitAttempted || Touched.Contains(Root(e.Field))))
            Errors.TryAdd(e.Field, L.Message(e));
    }

    private static string Root(string field) => field.Contains('[') ? field[..field.IndexOf('[')] : field;

    protected async Task SaveAsync(bool submit)
    {
        if (Busy) return;
        Busy = true;
        if (submit) SubmitAttempted = true;
        try
        {
            var (leave, order, doc) = Inputs();
            var r = await Requests.SaveAsync(new SaveCommand(RequestId, Existing?.Version, Type, leave, order, doc,
                NewFiles.Select(f => f.Upload).ToList(), RemovedIds.ToList(), submit));
            Dirty = false;
            Toasts.Success(submit ? L.T("MSG-20", ("no", r.RequestNo)) : L.T("toast.draftSaved", ("no", r.RequestNo)));
            Events.NotifyRequestsChanged();
            Nav.NavigateTo($"/requests/{r.Id}");
        }
        catch (AppException ex) when (ex.Details.Count > 0)
        {
            SetErrors(ex);
            if (!submit) Toasts.Error(L.Message(ex));
            await FocusFirstInvalidAsync();
        }
        catch (AppException ex)
        {
            Toasts.Error(L.Message(ex));
        }
        finally
        {
            Busy = false;
        }
    }

    protected async Task FocusFirstInvalidAsync()
    {
        StateHasChanged();
        await Task.Yield();
        try { await JS.InvokeVoidAsync("eros.focusFirstInvalid"); } catch (JSDisconnectedException) { }
    }

    protected async Task OnFilesSelected(InputFileChangeEventArgs e)
    {
        Errors.Remove("attachments");
        foreach (var f in e.GetMultipleFiles(20))
        {
            if (AttachmentCount >= FileStore.MaxFilesPerRequest)
            {
                Errors["attachments"] = L["MSG-31"];
                break;
            }
            if (f.Size > FileStore.MaxBytes)
            {
                Errors["attachments"] = L["MSG-12"];
                continue;
            }
            using var ms = new MemoryStream();
            await f.OpenReadStream(FileStore.MaxBytes).CopyToAsync(ms);
            var upload = new FileUpload(f.Name, f.ContentType, ms.ToArray());
            try
            {
                FileStore.Validate(upload);
                NewFiles.Add(new PendingFile(Guid.NewGuid(), upload));
            }
            catch (AppException ex)
            {
                Errors["attachments"] = L.Message(ex);
            }
        }
        Dirty = true;
        await LiveValidateAsync();
    }

    protected async Task RemoveExisting(int id)
    {
        RemovedIds.Add(id);
        Dirty = true;
        Errors.Remove("attachments");
        await LiveValidateAsync();
    }

    protected async Task RemoveNew(Guid key)
    {
        NewFiles.RemoveAll(f => f.Key == key);
        Dirty = true;
        Errors.Remove("attachments");
        await LiveValidateAsync();
    }

    protected async Task OnBeforeInternalNavigation(LocationChangingContext ctx)
    {
        if (!Dirty || Busy) return;
        bool leave;
        try { leave = await JS.InvokeAsync<bool>("eros.confirm", L["form.unsaved"]); }
        catch (JSDisconnectedException) { return; }
        if (!leave) ctx.PreventNavigation();
    }

    protected void Cancel() => Nav.NavigateTo(Existing is null ? "/requests" : $"/requests/{Existing.Id}");

    protected string Invalid(string field) => HasErr(field) ? "true" : "false";
}
