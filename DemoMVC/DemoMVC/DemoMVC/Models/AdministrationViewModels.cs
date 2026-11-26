using System.ComponentModel.DataAnnotations;

namespace DemoMVC.Models;

public sealed class RoleRowViewModel
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public int UserCount { get; init; }
    public int PermissionCount { get; init; }
}

public sealed class RoleListViewModel
{
    public string? Search { get; init; }
    public IReadOnlyList<RoleRowViewModel> Roles { get; init; } = [];
}

public sealed class RoleFormViewModel
{
    public string? Id { get; set; }

    [Required]
    [StringLength(256)]
    public string Name { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Description { get; set; }
    public bool IsSystemRole { get; set; }
}

public sealed class RoleOptionViewModel
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
}

public sealed class UserRowViewModel
{
    public string Id { get; init; } = string.Empty;
    public string? Email { get; init; }
    public string? DisplayName { get; init; }
    public string Roles { get; init; } = string.Empty;
}

public sealed class UserListViewModel
{
    public string? Search { get; init; }
    public string? RoleId { get; init; }
    public IReadOnlyList<RoleOptionViewModel> AvailableRoles { get; init; } = [];
    public IReadOnlyList<UserRowViewModel> Users { get; init; } = [];
}

public sealed class UserRoleEditViewModel
{
    public string UserId { get; set; } = string.Empty;
    public string? Email { get; set; }

    [StringLength(256)]
    public string? DisplayName { get; set; }
    public string[] SelectedRoleIds { get; set; } = [];
    public IReadOnlyList<RoleOptionViewModel> AvailableRoles { get; set; } = [];
}

public sealed class PermissionItemViewModel
{
    public string Key { get; init; } = string.Empty;
    public string ActionName { get; init; } = string.Empty;
    public bool IsSelected { get; init; }
}

public sealed class PermissionGroupViewModel
{
    public string ControllerName { get; init; } = string.Empty;
    public IReadOnlyList<PermissionItemViewModel> Permissions { get; init; } = [];
}

public sealed class RolePermissionsViewModel
{
    public string RoleId { get; set; } = string.Empty;
    public string RoleName { get; set; } = string.Empty;
    public bool IsSystemRole { get; set; }
    public IReadOnlyList<RoleOptionViewModel> AvailableRoles { get; set; } = [];
    public IReadOnlyList<PermissionGroupViewModel> Groups { get; set; } = [];
    public string[] SelectedPermissionKeys { get; set; } = [];
}
