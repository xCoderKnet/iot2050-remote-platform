using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace IotPlatform.Web.Components.Shared;

/// <summary>Oturumdaki kullanıcıya ve mesaj göstermeye erişen sayfa tabanı.</summary>
public abstract class UserPage : ComponentBase
{
    [CascadingParameter] private Task<AuthenticationState>? AuthState { get; set; }

    protected ClaimsPrincipal User { get; private set; } = new();
    protected string? Message { get; set; }
    protected string? Error { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (AuthState is not null) User = (await AuthState).User;
        await LoadAsync();
    }

    protected virtual Task LoadAsync() => Task.CompletedTask;

    protected async Task RunAsync(Func<Task> action, string? success = null)
    {
        Message = Error = null;
        try
        {
            await action();
            Message = success;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }
}
