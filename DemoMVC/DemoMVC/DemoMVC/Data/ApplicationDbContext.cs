using DemoMVC.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DemoMVC.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser, ApplicationRole, string>(options)
{
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Khoa> Khoas => Set<Khoa>();
    public DbSet<PermissionDefinition> PermissionDefinitions => Set<PermissionDefinition>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Student>()
            .HasOne(student => student.Khoa)
            .WithMany(khoa => khoa.SinhViens)
            .HasForeignKey(student => student.MaKhoa)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Khoa>().HasData(
            new Khoa { MaKhoa = "05", TenKhoa = "Công nghệ thông tin" },
            new Khoa { MaKhoa = "01", TenKhoa = "Dầu khí" },
            new Khoa { MaKhoa = "02", TenKhoa = "Mỏ" },
            new Khoa { MaKhoa = "03", TenKhoa = "Trắc địa - Bản đồ và Quản lý đất đai" },
            new Khoa { MaKhoa = "04", TenKhoa = "Cơ - Điện" });

        modelBuilder.Entity<PermissionDefinition>(entity =>
        {
            entity.HasKey(permission => permission.Key);
            entity.Property(permission => permission.Key).HasMaxLength(256);
            entity.Property(permission => permission.ControllerName).HasMaxLength(128).IsRequired();
            entity.Property(permission => permission.ActionName).HasMaxLength(128).IsRequired();
            entity.HasIndex(permission => new { permission.ControllerName, permission.ActionName })
                .IsUnique();
        });

        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.HasKey(permission => new { permission.RoleId, permission.PermissionKey });
            entity.HasOne(permission => permission.Role)
                .WithMany()
                .HasForeignKey(permission => permission.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(permission => permission.Permission)
                .WithMany()
                .HasForeignKey(permission => permission.PermissionKey)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(permission => permission.PermissionKey);
        });

        modelBuilder.Entity<ApplicationRole>()
            .Property(role => role.Description)
            .HasMaxLength(1000);
        modelBuilder.Entity<ApplicationUser>()
            .Property(user => user.DisplayName)
            .HasMaxLength(256);
    }
}
