using DemoMVC.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace DemoMVC.Authorization;

public sealed class DynamicPermissionFilter(ApplicationDbContext database) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            return;
        }

        if (context.HttpContext.User.Identity?.IsAuthenticated != true)
        {
            context.Result = new ChallengeResult();
            return;
        }

        if (context.HttpContext.User.IsInRole(AppRoles.Admin))
        {
            return;
        }

        var userId = context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var controller = Convert.ToString(context.RouteData.Values["controller"]);
        var action = Convert.ToString(context.RouteData.Values["action"]);
        if (string.IsNullOrWhiteSpace(userId)
            || string.IsNullOrWhiteSpace(controller)
            || string.IsNullOrWhiteSpace(action))
        {
            context.Result = new ForbidResult();
            return;
        }

        var permissionKey = $"{controller}.{action}";
        var allowed = await database.RolePermissions
            .AnyAsync(permission =>
                permission.PermissionKey == permissionKey
                && database.UserRoles.Any(userRole =>
                    userRole.UserId == userId && userRole.RoleId == permission.RoleId));

        if (!allowed)
        {
            context.Result = new ForbidResult();
        }
    }
}
