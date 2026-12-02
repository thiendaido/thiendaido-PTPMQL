using DemoMVC.Data;
using DemoMVC.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DemoMVC.Services;

public sealed class PermissionCatalogService(
    IActionDescriptorCollectionProvider actionDescriptors,
    ApplicationDbContext database)
{
    public Task<bool> HasPermissionAsync(
        string userId,
        string permissionKey,
        CancellationToken cancellationToken = default) =>
        database.RolePermissions.AnyAsync(permission =>
            permission.PermissionKey == permissionKey
            && database.UserRoles.Any(userRole =>
                userRole.UserId == userId && userRole.RoleId == permission.RoleId),
            cancellationToken);

    public IReadOnlyList<PermissionDefinition> GetCurrentDefinitions() =>
        actionDescriptors.ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .Where(descriptor =>
                !descriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            .Select(descriptor => new PermissionDefinition
            {
                ControllerName = descriptor.ControllerName,
                ActionName = descriptor.ActionName,
                Key = $"{descriptor.ControllerName}.{descriptor.ActionName}"
            })
            .DistinctBy(permission => permission.Key, StringComparer.Ordinal)
            .OrderBy(permission => permission.ControllerName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(permission => permission.ActionName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public async Task SynchronizeAsync(CancellationToken cancellationToken)
    {
        var current = GetCurrentDefinitions();
        var existing = await database.PermissionDefinitions.ToListAsync(cancellationToken);
        var existingByKey = existing.ToDictionary(
            permission => permission.Key,
            StringComparer.Ordinal);
        var currentKeys = current
            .Select(permission => permission.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var definition in current)
        {
            if (existingByKey.TryGetValue(definition.Key, out var stored))
            {
                stored.ControllerName = definition.ControllerName;
                stored.ActionName = definition.ActionName;
            }
            else
            {
                database.PermissionDefinitions.Add(definition);
            }
        }

        database.PermissionDefinitions.RemoveRange(
            existing.Where(permission => !currentKeys.Contains(permission.Key)));
        await database.SaveChangesAsync(cancellationToken);
    }
}
