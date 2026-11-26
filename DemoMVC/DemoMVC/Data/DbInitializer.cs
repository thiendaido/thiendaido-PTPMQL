using DemoMVC.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DemoMVC.Services;

namespace DemoMVC.Data;

public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration configuration)
    {
        var roleManager = services.GetRequiredService<RoleManager<ApplicationRole>>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

        foreach (var roleName in AppRoles.All)
        {
            if (await roleManager.RoleExistsAsync(roleName))
            {
                continue;
            }

            var result = await roleManager.CreateAsync(new ApplicationRole(roleName));
            EnsureSucceeded(result, $"Không thể khởi tạo role '{roleName}'.");
        }

        var adminEmail = configuration["AdminBootstrap:Email"]?.Trim();
        if (string.IsNullOrWhiteSpace(adminEmail))
        {
            throw new InvalidOperationException("Thiếu cấu hình AdminBootstrap:Email.");
        }

        var admin = await userManager.FindByEmailAsync(adminEmail);
        if (admin is null)
        {
            var adminPassword = configuration["AdminBootstrap:Password"];
            if (string.IsNullOrWhiteSpace(adminPassword))
            {
                throw new InvalidOperationException(
                    "Cần cấu hình AdminBootstrap:Password bằng User Secrets hoặc biến môi trường trước lần chạy đầu tiên.");
            }

            admin = new ApplicationUser
            {
                UserName = adminEmail,
                Email = adminEmail,
                EmailConfirmed = true
            };

            var createResult = await userManager.CreateAsync(admin, adminPassword);
            EnsureSucceeded(createResult, "Không thể tạo tài khoản quản trị mặc định.");
        }
        else if (!admin.EmailConfirmed)
        {
            admin.EmailConfirmed = true;
            var updateResult = await userManager.UpdateAsync(admin);
            EnsureSucceeded(updateResult, "Không thể xác nhận email tài khoản quản trị.");
        }

        if (!await userManager.IsInRoleAsync(admin, AppRoles.Admin))
        {
            var roleResult = await userManager.AddToRoleAsync(admin, AppRoles.Admin);
            EnsureSucceeded(roleResult, "Không thể gán role Admin cho tài khoản quản trị.");
        }

        await services.GetRequiredService<PermissionCatalogService>()
            .SynchronizeAsync(CancellationToken.None);

        var adminRole = await roleManager.FindByNameAsync(AppRoles.Admin)
            ?? throw new InvalidOperationException("Không tìm thấy role Admin.");
        var database = services.GetRequiredService<ApplicationDbContext>();
        var permissionKeys = await database
            .PermissionDefinitions
            .Select(permission => permission.Key)
            .ToListAsync();
        var existingAdminPermissions = await database
            .RolePermissions
            .Where(permission => permission.RoleId == adminRole.Id)
            .Select(permission => permission.PermissionKey)
            .ToListAsync();
        var missingPermissions = permissionKeys
            .Except(existingAdminPermissions, StringComparer.Ordinal)
            .Select(key => new RolePermission { RoleId = adminRole.Id, PermissionKey = key });

        database.RolePermissions.AddRange(missingPermissions);
        await database.SaveChangesAsync();
    }

    private static void EnsureSucceeded(IdentityResult result, string message)
    {
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(error => error.Description));
            throw new InvalidOperationException($"{message} {errors}");
        }
    }
}
