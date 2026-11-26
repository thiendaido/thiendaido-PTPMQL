using DemoMVC.Data;
using DemoMVC.Models;
using DemoMVC.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DemoMVC.Controllers;

[Authorize(Roles = AppRoles.Admin)]
public sealed class AdministrationController(
    ApplicationDbContext database,
    RoleManager<ApplicationRole> roleManager,
    UserManager<ApplicationUser> userManager,
    RoleManagementService managementService) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Roles(string? search)
    {
        var rolesQuery = roleManager.Roles.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            rolesQuery = rolesQuery.Where(role =>
                (role.Name != null && role.Name.Contains(term))
                || (role.Description != null && role.Description.Contains(term)));
        }

        var roles = await rolesQuery.OrderBy(role => role.Name).ToListAsync();
        var roleIds = roles.Select(role => role.Id).ToArray();
        var userCounts = await database.UserRoles
            .Where(userRole => roleIds.Contains(userRole.RoleId))
            .GroupBy(userRole => userRole.RoleId)
            .Select(group => new { RoleId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.RoleId, item => item.Count);
        var permissionCounts = await database.RolePermissions
            .Where(permission => roleIds.Contains(permission.RoleId))
            .GroupBy(permission => permission.RoleId)
            .Select(group => new { RoleId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.RoleId, item => item.Count);

        return View(new RoleListViewModel
        {
            Search = search,
            Roles = roles.Select(role => new RoleRowViewModel
            {
                Id = role.Id,
                Name = role.Name ?? string.Empty,
                Description = role.Description,
                UserCount = userCounts.GetValueOrDefault(role.Id),
                PermissionCount = permissionCounts.GetValueOrDefault(role.Id)
            }).ToArray()
        });
    }

    [HttpGet]
    public IActionResult CreateRole() => View(new RoleFormViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateRole(RoleFormViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await managementService.CreateRoleAsync(model.Name, model.Description);
        if (!result.Succeeded)
        {
            AddErrors(result);
            return View(model);
        }

        TempData["SuccessMessage"] = "Tạo vai trò thành công.";
        return RedirectToAction(nameof(Roles));
    }

    [HttpGet]
    public async Task<IActionResult> EditRole(string id)
    {
        var role = await roleManager.FindByIdAsync(id);
        if (role is null)
        {
            return NotFound();
        }

        return View(new RoleFormViewModel
        {
            Id = role.Id,
            Name = role.Name ?? string.Empty,
            Description = role.Description,
            IsSystemRole = string.Equals(role.Name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditRole(RoleFormViewModel model)
    {
        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(model.Id))
        {
            return View(model);
        }

        var result = await managementService.UpdateRoleAsync(model.Id, model.Name, model.Description);
        if (!result.Succeeded)
        {
            AddErrors(result);
            model.IsSystemRole = string.Equals(model.Name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase);
            return View(model);
        }

        TempData["SuccessMessage"] = "Cập nhật vai trò thành công.";
        return RedirectToAction(nameof(Roles));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteRole(string id)
    {
        var result = await managementService.DeleteRoleAsync(id);
        SetResultMessage(result, "Xóa vai trò thành công.");
        return RedirectToAction(nameof(Roles));
    }

    [HttpGet]
    public async Task<IActionResult> Users(string? search, string? roleId)
    {
        var availableRoles = await GetRoleOptionsAsync();
        var usersQuery = userManager.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            usersQuery = usersQuery.Where(user =>
                (user.Email != null && user.Email.Contains(term))
                || (user.DisplayName != null && user.DisplayName.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(roleId))
        {
            usersQuery = usersQuery.Where(user => database.UserRoles
                .Any(userRole => userRole.UserId == user.Id && userRole.RoleId == roleId));
        }

        var users = await usersQuery
            .OrderBy(user => user.Email)
            .Select(user => new
            {
                user.Id,
                user.Email,
                user.DisplayName
            })
            .ToListAsync();
        var userIds = users.Select(user => user.Id).ToArray();
        var roleLinks = await database.UserRoles
            .Join(database.Roles,
                userRole => userRole.RoleId,
                role => role.Id,
                (userRole, role) => new { userRole.UserId, RoleName = role.Name })
            .Where(link => userIds.Contains(link.UserId))
            .ToListAsync();
        var rolesByUser = roleLinks
            .GroupBy(link => link.UserId)
            .ToDictionary(
                group => group.Key,
                group => string.Join(", ", group
                    .Select(link => link.RoleName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)));

        return View(new UserListViewModel
        {
            Search = search,
            RoleId = roleId,
            AvailableRoles = availableRoles,
            Users = users.Select(user => new UserRowViewModel
            {
                Id = user.Id,
                Email = user.Email,
                DisplayName = user.DisplayName,
                Roles = rolesByUser.GetValueOrDefault(user.Id, string.Empty)
            }).ToArray()
        });
    }

    [HttpGet]
    public async Task<IActionResult> EditUserRoles(string id)
    {
        var model = await BuildUserRoleFormAsync(id);
        return model is null ? NotFound() : View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditUserRoles(UserRoleEditViewModel model)
    {
        var actorId = userManager.GetUserId(User);
        if (string.IsNullOrWhiteSpace(actorId))
        {
            return Forbid();
        }

        if (!ModelState.IsValid)
        {
            var invalidModel = await BuildUserRoleFormAsync(model.UserId);
            if (invalidModel is null)
            {
                return NotFound();
            }

            invalidModel.SelectedRoleIds = model.SelectedRoleIds ?? [];
            invalidModel.DisplayName = model.DisplayName;
            return View(invalidModel);
        }

        var result = await managementService.SetUserRolesAsync(
            model.UserId,
            model.SelectedRoleIds,
            actorId,
            model.DisplayName);
        if (!result.Succeeded)
        {
            var refreshed = await BuildUserRoleFormAsync(model.UserId);
            if (refreshed is null)
            {
                return NotFound();
            }

            refreshed.SelectedRoleIds = model.SelectedRoleIds;
            refreshed.DisplayName = model.DisplayName;
            ModelState.Clear();
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return View(refreshed);
        }

        TempData["SuccessMessage"] = "Cập nhật vai trò người dùng thành công.";
        return RedirectToAction(nameof(Users));
    }

    [HttpGet]
    public async Task<IActionResult> Permissions(string? roleId)
    {
        var roles = await GetRoleOptionsAsync();
        if (roles.Count == 0)
        {
            return View(new RolePermissionsViewModel { AvailableRoles = roles });
        }

        var selectedRole = roles.FirstOrDefault(role => role.Id == roleId) ?? roles[0];
        var role = await roleManager.FindByIdAsync(selectedRole.Id);
        if (role is null)
        {
            return NotFound();
        }

        var selectedKeys = await database.RolePermissions
            .Where(permission => permission.RoleId == role.Id)
            .Select(permission => permission.PermissionKey)
            .ToListAsync();
        var definitions = await database.PermissionDefinitions
            .AsNoTracking()
            .OrderBy(permission => permission.ControllerName)
            .ThenBy(permission => permission.ActionName)
            .ToListAsync();

        return View(BuildPermissionViewModel(role, roles, definitions, selectedKeys));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Permissions(RolePermissionsViewModel model)
    {
        var result = await managementService.SetRolePermissionsAsync(
            model.RoleId,
            model.SelectedPermissionKeys);
        SetResultMessage(result, "Lưu ma trận phân quyền thành công.");
        return RedirectToAction(nameof(Permissions), new { roleId = model.RoleId });
    }

    private async Task<UserRoleEditViewModel?> BuildUserRoleFormAsync(string id)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return null;
        }

        var roleNames = await userManager.GetRolesAsync(user);
        var roles = await GetRoleOptionsAsync();
        var selectedIds = roles
            .Where(role => roleNames.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
            .Select(role => role.Id)
            .ToArray();
        return new UserRoleEditViewModel
        {
            UserId = user.Id,
            Email = user.Email,
            DisplayName = user.DisplayName,
            SelectedRoleIds = selectedIds,
            AvailableRoles = roles
        };
    }

    private async Task<IReadOnlyList<RoleOptionViewModel>> GetRoleOptionsAsync() =>
        await roleManager.Roles
            .AsNoTracking()
            .OrderBy(role => role.Name)
            .Select(role => new RoleOptionViewModel
            {
                Id = role.Id,
                Name = role.Name ?? string.Empty
            })
            .ToListAsync();

    private RolePermissionsViewModel BuildPermissionViewModel(
        ApplicationRole role,
        IReadOnlyList<RoleOptionViewModel> roles,
        IReadOnlyList<PermissionDefinition> definitions,
        IReadOnlyCollection<string> selectedKeys)
    {
        var selected = selectedKeys.ToHashSet(StringComparer.Ordinal);
        var groups = definitions
            .GroupBy(permission => permission.ControllerName)
            .Select(group => new PermissionGroupViewModel
            {
                ControllerName = group.Key,
                Permissions = group.Select(permission => new PermissionItemViewModel
                {
                    Key = permission.Key,
                    ActionName = permission.ActionName,
                    IsSelected = selected.Contains(permission.Key)
                }).ToArray()
            })
            .ToArray();

        return new RolePermissionsViewModel
        {
            RoleId = role.Id,
            RoleName = role.Name ?? string.Empty,
            IsSystemRole = string.Equals(role.Name, AppRoles.Admin, StringComparison.OrdinalIgnoreCase),
            AvailableRoles = roles,
            Groups = groups,
            SelectedPermissionKeys = selectedKeys.ToArray()
        };
    }

    private void SetResultMessage(IdentityResult result, string successMessage)
    {
        if (result.Succeeded)
        {
            TempData["SuccessMessage"] = successMessage;
            return;
        }

        TempData["ErrorMessage"] = string.Join(" ", result.Errors.Select(error => error.Description));
    }

    private void AddErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
        {
            ModelState.AddModelError(string.Empty, error.Description);
        }
    }
}
