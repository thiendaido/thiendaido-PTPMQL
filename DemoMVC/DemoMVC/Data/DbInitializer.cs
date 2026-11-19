using DemoMVC.Models;
using Microsoft.AspNetCore.Identity;

namespace DemoMVC.Data;

public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration configuration)
    {
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

        foreach (var roleName in AppRoles.All)
        {
            if (await roleManager.RoleExistsAsync(roleName))
            {
                continue;
            }

            var result = await roleManager.CreateAsync(new IdentityRole(roleName));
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
