using System.Data;
using DemoMVC.Data;
using DemoMVC.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DemoMVC.Services;

public sealed class RoleManagementService(
    ApplicationDbContext database,
    RoleManager<ApplicationRole> roleManager,
    UserManager<ApplicationUser> userManager,
    IConfiguration configuration)
{
    public async Task<IdentityResult> CreateRoleAsync(string name, string? description)
    {
        name = NormalizeRoleName(name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return Failure("Tên vai trò không được để trống.");
        }

        if (await roleManager.FindByNameAsync(name) is not null)
        {
            return Failure($"Vai trò '{name}' đã tồn tại.");
        }

        return await roleManager.CreateAsync(new ApplicationRole
        {
            Name = name,
            Description = NormalizeDescription(description)
        });
    }

    public async Task<IdentityResult> UpdateRoleAsync(string id, string name, string? description)
    {
        var role = await roleManager.FindByIdAsync(id);
        if (role is null)
        {
            return Failure("Không tìm thấy vai trò.");
        }

        name = NormalizeRoleName(name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return Failure("Tên vai trò không được để trống.");
        }

        if (string.Equals(role.Name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            return Failure("Không thể đổi tên role Admin hệ thống.");
        }

        var duplicate = await roleManager.FindByNameAsync(name);
        if (duplicate is not null && duplicate.Id != role.Id)
        {
            return Failure($"Vai trò '{name}' đã tồn tại.");
        }

        role.Name = name;
        role.Description = NormalizeDescription(description);
        return await roleManager.UpdateAsync(role);
    }

    public async Task<IdentityResult> DeleteRoleAsync(string id)
    {
        var role = await roleManager.FindByIdAsync(id);
        if (role is null)
        {
            return Failure("Không tìm thấy vai trò.");
        }

        if (string.Equals(role.Name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            return Failure("Không thể xóa role Admin hệ thống.");
        }

        var userCount = await database.UserRoles.CountAsync(userRole => userRole.RoleId == id);
        var permissionCount = await database.RolePermissions.CountAsync(permission => permission.RoleId == id);
        if (userCount > 0 || permissionCount > 0)
        {
            return Failure("Chỉ có thể xóa vai trò khi không còn người dùng hoặc quyền liên kết.");
        }

        return await roleManager.DeleteAsync(role);
    }

    public async Task<IdentityResult> SetUserRolesAsync(
        string targetUserId,
        IReadOnlyCollection<string>? selectedRoleIds,
        string actorUserId,
        string? displayName)
    {
        var user = await userManager.FindByIdAsync(targetUserId);
        if (user is null)
        {
            return Failure("Không tìm thấy người dùng.");
        }

        var selectedIds = (selectedRoleIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var allRoles = await roleManager.Roles.ToListAsync();
        if (selectedIds.Except(allRoles.Select(role => role.Id), StringComparer.Ordinal).Any())
        {
            return Failure("Danh sách vai trò gửi lên không hợp lệ.");
        }

        var selectedNames = allRoles
            .Where(role => selectedIds.Contains(role.Id))
            .Select(role => role.Name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var existingNames = await userManager.GetRolesAsync(user);
        var currentlyAdmin = existingNames.Contains(AppRoles.Admin, StringComparer.OrdinalIgnoreCase);
        var wantsAdmin = selectedNames.Contains(AppRoles.Admin);

        if (targetUserId == actorUserId && currentlyAdmin && !wantsAdmin)
        {
            return Failure("Bạn không thể tự thu hồi role Admin của chính mình.");
        }

        var bootstrapEmail = configuration["AdminBootstrap:Email"]?.Trim();
        if (currentlyAdmin
            && !wantsAdmin
            && !string.IsNullOrWhiteSpace(bootstrapEmail)
            && string.Equals(user.Email, bootstrapEmail, StringComparison.OrdinalIgnoreCase))
        {
            return Failure("Không thể thu hồi role Admin của tài khoản quản trị bootstrap.");
        }

        if (currentlyAdmin && !wantsAdmin)
        {
            var admins = await userManager.GetUsersInRoleAsync(AppRoles.Admin);
            if (admins.Count <= 1)
            {
                return Failure("Không thể thu hồi role Admin cuối cùng trong hệ thống.");
            }
        }

        var rolesToAdd = selectedNames.Except(existingNames, StringComparer.OrdinalIgnoreCase).ToArray();
        var rolesToRemove = existingNames.Except(selectedNames, StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (var roleName in rolesToAdd)
        {
            var result = await userManager.AddToRoleAsync(user, roleName);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();
                return result;
            }
        }

        foreach (var roleName in rolesToRemove)
        {
            var result = await userManager.RemoveFromRoleAsync(user, roleName);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();
                return result;
            }
        }

        user.DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        var userResult = await userManager.UpdateAsync(user);
        if (!userResult.Succeeded)
        {
            await transaction.RollbackAsync();
            return userResult;
        }

        var stampResult = await userManager.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            await transaction.RollbackAsync();
            return stampResult;
        }

        await transaction.CommitAsync();
        return IdentityResult.Success;
    }

    public async Task<IdentityResult> SetRolePermissionsAsync(
        string roleId,
        IReadOnlyCollection<string>? selectedPermissionKeys)
    {
        var role = await roleManager.FindByIdAsync(roleId);
        if (role is null)
        {
            return Failure("Không tìm thấy vai trò.");
        }

        if (string.Equals(role.Name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            return Failure("Quyền của role Admin được bảo vệ và không thể thay đổi.");
        }

        var selected = (selectedPermissionKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var known = await database.PermissionDefinitions
            .Where(permission => selected.Contains(permission.Key))
            .Select(permission => permission.Key)
            .ToListAsync();
        if (known.Count != selected.Length)
        {
            return Failure("Danh sách quyền gửi lên không hợp lệ.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync();
        await database.RolePermissions
            .Where(permission => permission.RoleId == roleId)
            .ExecuteDeleteAsync();
        database.RolePermissions.AddRange(selected.Select(key => new RolePermission
        {
            RoleId = roleId,
            PermissionKey = key
        }));
        await database.SaveChangesAsync();
        await transaction.CommitAsync();
        return IdentityResult.Success;
    }

    private static string NormalizeRoleName(string name) => name.Trim();

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static IdentityResult Failure(string description) =>
        IdentityResult.Failed(new IdentityError { Description = description });
}
